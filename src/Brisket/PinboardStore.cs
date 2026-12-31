using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Brisket;

/// <summary>
/// Pinboards live in one JSON file plus an images folder. If OneDrive is set up and syncing is on they're kept in
/// OneDrive\Brisket so they sync to your other PCs and are backed up; otherwise they stay local.
///
/// Syncing: when two PCs change pinboards at about the same time, OneDrive keeps both versions and
/// names the second "pinboards-PCNAME.json". Brisket merges any such copies back in and deletes them.
/// Deleted boards and items are remembered, so a stale copy can't bring them back.
/// </summary>
public sealed class PinboardStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class FileShape
    {
        public int Version { get; set; } = 2;
        public List<Pinboard> Boards { get; set; } = new();
        public List<string> Removed { get; set; } = new();
    }

    private FileSystemWatcher? _watcher;
    private DateTime _lastWrite;
    private List<string> _removed = new();

    /// <summary>The file is there but couldn't be read (half-synced, locked or damaged), so what's in memory isn't all of it.</summary>
    private bool _unread;

    public static readonly string[] Colors = { "#8A8A8A", "#C0563F", "#C9933A", "#5E8F5A", "#4C7BA8", "#8A64A8" };

    public string Folder { get; private set; }
    private string FilePath => Path.Combine(Folder, "pinboards.json");
    private string ImageFolder => Path.Combine(Folder, "images");

    public List<Pinboard> Boards { get; private set; } = new();
    public event Action? Changed;

    /// <summary>When pinboards last arrived from another PC (null if not since Brisket started).</summary>
    public DateTime? LastSyncedIn { get; private set; }

    /// <summary>The OneDrive folder on this PC, or null if it isn't set up.</summary>
    public static string? OneDriveFolder()
    {
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
#if DEBUG
        if (Environment.GetEnvironmentVariable("BRISKET_DATA") is { Length: > 0 }) oneDrive = null;
#endif
        return !string.IsNullOrEmpty(oneDrive) && Directory.Exists(oneDrive) ? oneDrive : null;
    }

    private static string FolderFor(bool sync) =>
        sync && OneDriveFolder() is { } oneDrive ? Path.Combine(oneDrive, "Brisket") : Path.Combine(ClipStore.Folder, "pinboards");

    public PinboardStore(bool sync, bool watch = true)
    {
        Folder = FolderFor(sync);
        Directory.CreateDirectory(ImageFolder);
        Load(mergeConflicts: watch);
        if (watch) Watch();
    }

    /// <summary>
    /// Moves to the OneDrive folder or back, taking every pinboard along and merging with any already there.
    /// The files in the folder it leaves stay where they are.
    /// </summary>
    public void SetSync(bool sync)
    {
        var to = FolderFor(sync);
        if (string.Equals(to, Folder, StringComparison.OrdinalIgnoreCase)) return;
        _watcher?.Dispose();
        _watcher = null;

        var from = Folder;
        var mine = new FileShape { Boards = Boards, Removed = _removed };
        Folder = to;
        Directory.CreateDirectory(ImageFolder);
        foreach (var item in mine.Boards.SelectMany(b => b.Items))
        {
            if (item.ImagePath is not { } path || !path.StartsWith(from, StringComparison.OrdinalIgnoreCase)) continue;
            var copy = Path.Combine(to, Path.GetRelativePath(from, path));
            if (File.Exists(path) && !File.Exists(copy)) Vault.Write(copy, Vault.Read(path), plain: InOneDrive);
            item.ImagePath = copy;
        }
        Boards = new();
        _removed = new();
        Load(mergeConflicts: true);
        Merge(mine);
        LastSyncedIn = null;
        Save();
        Watch();
    }

    private void Watch()
    {
        // Pick up changes (and conflict copies) that arrive from another PC through OneDrive.
        try
        {
            _watcher = new FileSystemWatcher(Folder, "pinboards*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            };
            FileSystemEventHandler onChange = (_, _) =>
            {
                if ((DateTime.Now - _lastWrite).TotalSeconds < 2) return; // our own save
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    Load(mergeConflicts: true);
                    LastSyncedIn = DateTime.Now;
                    Changed?.Invoke();
                });
            };
            _watcher.Changed += onChange;
            _watcher.Created += onChange;
            _watcher.Renamed += (s, e) => onChange(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            // Watching is a nice-to-have; changes still load next time Brisket starts.
        }
    }

    public bool InOneDrive => OneDriveFolder() is { } oneDrive && Folder.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase);

    // Loading and merging

    private void Load(bool mergeConflicts)
    {
        if (Read(FilePath) is { } main)
        {
            // If this file couldn't be read before, pins made meanwhile are only in memory: keep both.
            var meanwhile = _unread ? new FileShape { Boards = Boards, Removed = _removed } : null;
            Boards = main.Boards;
            _removed = main.Removed;
            _unread = false;
            if (meanwhile is not null) Merge(meanwhile);
        }
        else _unread = File.Exists(FilePath);

        if (!mergeConflicts) { FixPaths(); return; }

        var merged = false;
        foreach (var conflict in Directory.EnumerateFiles(Folder, "pinboards-*.json").ToList())
        {
            if (Read(conflict) is not { } other) continue;
            Merge(other);
            try { File.Delete(conflict); } catch { }
            merged = true;
        }
        FixPaths();
        if (merged) Save();
    }

    private static FileShape? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var text = Vault.ReadText(path);
            // Version 1 was just a list of boards.
            if (text.TrimStart().StartsWith('['))
                return new FileShape { Boards = JsonSerializer.Deserialize<List<Pinboard>>(text, Json) ?? new() };
            return JsonSerializer.Deserialize<FileShape>(text, Json);
        }
        catch
        {
            return null; // partly-synced file: try again on the next change
        }
    }

    /// <summary>Adds anything from another copy that this one doesn't have, respecting deletions on both sides.</summary>
    private void Merge(FileShape other)
    {
        var removed = new HashSet<string>(_removed.Concat(other.Removed));
        foreach (var theirs in other.Boards)
        {
            if (removed.Contains(theirs.Id)) continue;
            var mine = Boards.FirstOrDefault(b => b.Id == theirs.Id);
            if (mine is null) { Boards.Add(theirs); continue; }
            foreach (var item in theirs.Items.Where(i => i.PinId is not null && mine.Items.All(m => m.PinId != i.PinId)))
                mine.Items.Add(item);
        }
        Boards.RemoveAll(b => removed.Contains(b.Id));
        foreach (var board in Boards) board.Items.RemoveAll(i => i.PinId is not null && removed.Contains(i.PinId));
        _removed = removed.ToList();
    }

    private void FixPaths()
    {
        foreach (var board in Boards)
            foreach (var item in board.Items)
                if (item.ImagePath is { } rel && !Path.IsPathRooted(rel))
                {
                    item.ImagePath = Path.Combine(Folder, rel);
                    item.ThumbPath = null;
                }
    }

    // Saving

    public void Save()
    {
        // Never write over pinboards that haven't been read: try once more, and if that fails keep them beside the new file.
        if (_unread)
        {
            Load(mergeConflicts: false);
            if (_unread)
            {
                try { File.Copy(FilePath, Path.Combine(Folder, $"unread-pinboards-{DateTime.Now:yyyyMMdd-HHmmss}.json")); } catch { return; }
                _unread = false;
            }
        }
        _lastWrite = DateTime.Now;
        // Image paths are stored relative to the folder so they work on every PC.
        var shape = new FileShape
        {
            Boards = Boards.Select(b => new Pinboard
            {
                Id = b.Id, Name = b.Name, Color = b.Color,
                Items = b.Items.Select(i => Clone(i, i.ImagePath is { } p && p.StartsWith(Folder, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(Folder, p) : i.ImagePath)).ToList(),
            }).ToList(),
            Removed = _removed.TakeLast(2000).ToList(),
        };
        var tmp = FilePath + ".tmp";
        // Plain in OneDrive, because this PC's key wouldn't open it on your others.
        Vault.Write(tmp, JsonSerializer.SerializeToUtf8Bytes(shape, Json), plain: InOneDrive);
        File.Move(tmp, FilePath, overwrite: true);
        Changed?.Invoke();
    }

    // Changes

    public Pinboard Create(string name, string color)
    {
        var board = new Pinboard { Name = name.Trim(), Color = color };
        Boards.Add(board);
        Save();
        return board;
    }

    public void Delete(Pinboard board)
    {
        Boards.Remove(board);
        _removed.Add(board.Id);
        foreach (var item in board.Items) DeleteImage(item);
        Save();
    }

    /// <summary>Copies an item into a pinboard, including its image, so it outlives the history.</summary>
    public void Add(Pinboard board, ClipItem source)
    {
        if (board.Items.Any(i => i.Hash == source.Hash && source.Hash != "")) return;
        string? image = null;
        if (source.ImagePath is { } path && File.Exists(path))
        {
            image = Path.Combine(ImageFolder, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
            Vault.Write(image, Vault.Read(path), plain: InOneDrive);
        }
        var item = Clone(source, image);
        item.Id = 0;
        item.PinId = Guid.NewGuid().ToString("N");
        item.ThumbPath = null;
        board.Items.Insert(0, item);
        Save();
    }

    public void Remove(Pinboard board, ClipItem item)
    {
        board.Items.RemoveAll(i => i.PinId == item.PinId);
        if (item.PinId is not null) _removed.Add(item.PinId);
        DeleteImage(item);
        Save();
    }

    public Pinboard? BoardOf(ClipItem item) => Boards.FirstOrDefault(b => b.Items.Any(i => i.PinId == item.PinId));

    private void DeleteImage(ClipItem item)
    {
        if (item.ImagePath is { } p && p.StartsWith(ImageFolder, StringComparison.OrdinalIgnoreCase))
            try { File.Delete(p); } catch { }
    }

    private static ClipItem Clone(ClipItem i, string? imagePath) => new()
    {
        PinId = i.PinId, Kind = i.Kind, Text = i.Text, Rtf = i.Rtf, Html = i.Html, Files = i.Files,
        ImagePath = imagePath, ImageWidth = i.ImageWidth, ImageHeight = i.ImageHeight,
        AppName = i.AppName, AppPath = i.AppPath, Device = i.Device, Created = i.Created, Used = i.Used,
        Ocr = i.Ocr, Hash = i.Hash, Secret = i.Secret,
    };
}
