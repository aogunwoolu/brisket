using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Brisket;

/// <summary>
/// Pinboards live in one JSON file plus an images folder. If OneDrive is set up they're kept in
/// OneDrive\Brisket so they sync to your other PCs and are backed up; otherwise they stay local.
/// </summary>
public sealed class PinboardStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly FileSystemWatcher? _watcher;
    private DateTime _lastWrite;

    public static readonly string[] Colors = { "#8A8A8A", "#C0563F", "#C9933A", "#5E8F5A", "#4C7BA8", "#8A64A8" };

    public string Folder { get; }
    private string FilePath => Path.Combine(Folder, "pinboards.json");
    private string ImageFolder => Path.Combine(Folder, "images");

    public List<Pinboard> Boards { get; private set; } = new();
    public event Action? Changed;

    public PinboardStore(bool watch = true)
    {
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        Folder = !string.IsNullOrEmpty(oneDrive) && Directory.Exists(oneDrive)
            ? Path.Combine(oneDrive, "Brisket")
            : Path.Combine(ClipStore.Folder, "pinboards");
        Directory.CreateDirectory(ImageFolder);
        Load();
        if (!watch) return;

        // Pick up changes that arrive from another PC through OneDrive.
        try
        {
            _watcher = new FileSystemWatcher(Folder, "pinboards.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size };
            _watcher.Changed += (_, _) =>
            {
                if ((DateTime.Now - _lastWrite).TotalSeconds < 2) return; // our own save
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Load(); Changed?.Invoke(); });
            };
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            // Watching is a nice-to-have.
        }
    }

    public bool InOneDrive => Folder.Contains("OneDrive", StringComparison.OrdinalIgnoreCase);

    private void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Boards = JsonSerializer.Deserialize<List<Pinboard>>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch
        {
            // Partly-synced file: keep what we had and try again on the next change.
        }
        foreach (var board in Boards)
            foreach (var item in board.Items)
                if (item.ImagePath is { } rel && !Path.IsPathRooted(rel))
                {
                    item.ImagePath = Path.Combine(Folder, rel);
                    item.ThumbPath = null;
                }
    }

    public void Save()
    {
        _lastWrite = DateTime.Now;
        // Store image paths relative to the folder so they work on every PC.
        var copy = Boards.Select(b => new Pinboard
        {
            Id = b.Id, Name = b.Name, Color = b.Color,
            Items = b.Items.Select(i => Clone(i, i.ImagePath is { } p && p.StartsWith(Folder, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(Folder, p) : i.ImagePath)).ToList(),
        }).ToList();
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(copy, Json));
        File.Move(tmp, FilePath, overwrite: true);
        Changed?.Invoke();
    }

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
            File.Copy(path, image);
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
        Ocr = i.Ocr, Hash = i.Hash,
    };
}
