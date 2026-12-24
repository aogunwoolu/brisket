using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Brisket;

public sealed record ClipQuery(string Search = "", ClipKind? Kind = null, string? AppPath = null, DateTime? Since = null, string? Device = null, int Limit = 600);

/// <summary>
/// Clipboard history in a local SQLite database. Text (and text found in images) is indexed with a
/// trigram full-text index, so searching finds any part of a word instantly.
/// </summary>
public sealed class ClipStore : IDisposable
{
    private readonly SqliteConnection _db;

    /// <summary>Raised after anything in the history changes.</summary>
    public event Action? Changed;

    public static string Folder =>
#if DEBUG
        // Development aid: BRISKET_DATA points Brisket at a separate folder (used for demo screenshots).
        Environment.GetEnvironmentVariable("BRISKET_DATA") is { Length: > 0 } demo ? Path.Combine(demo, "local") :
#endif
        StorePackage.DataFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brisket"));
    public static string ImageFolder => Path.Combine(Folder, "images");

    /// <param name="readOnly">Open without the ability to change anything (used by the MCP server).</param>
    public ClipStore(bool readOnly = false)
    {
        var path = Path.Combine(Folder, "brisket.db");
        if (readOnly)
        {
            _db = Open(path, SqliteOpenMode.ReadOnly);
            return;
        }

        Directory.CreateDirectory(ImageFolder);
        try { _db = Open(path, SqliteOpenMode.ReadWriteCreate); }
        catch (SqliteException ex) when (Vault.On && ex.SqliteErrorCode == 26)
        {
            // The key no longer fits (see Vault), so the old history can't be read by anyone. Start a new one.
            SqliteConnection.ClearAllPools();
            foreach (var old in Directory.GetFiles(Folder, "brisket.db*").Concat(Directory.GetFiles(ImageFolder))) File.Delete(old);
            _db = Open(path, SqliteOpenMode.ReadWriteCreate);
        }
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS items (
                id INTEGER PRIMARY KEY,
                kind INTEGER NOT NULL,
                text TEXT NOT NULL DEFAULT '',
                rtf TEXT, html TEXT, files TEXT,
                image TEXT, thumb TEXT, img_w INTEGER, img_h INTEGER,
                app_name TEXT, app_path TEXT, device TEXT,
                created INTEGER NOT NULL, used INTEGER NOT NULL,
                ocr TEXT, hash TEXT NOT NULL UNIQUE
            );
            CREATE INDEX IF NOT EXISTS items_used ON items(used DESC);
            CREATE VIRTUAL TABLE IF NOT EXISTS items_fts USING fts5(
                text, ocr, app_name, content='items', content_rowid='id', tokenize='trigram');
            CREATE TRIGGER IF NOT EXISTS items_ai AFTER INSERT ON items BEGIN
                INSERT INTO items_fts(rowid, text, ocr, app_name) VALUES (new.id, new.text, new.ocr, new.app_name);
            END;
            CREATE TRIGGER IF NOT EXISTS items_ad AFTER DELETE ON items BEGIN
                INSERT INTO items_fts(items_fts, rowid, text, ocr, app_name) VALUES ('delete', old.id, old.text, old.ocr, old.app_name);
            END;
            CREATE TRIGGER IF NOT EXISTS items_au AFTER UPDATE OF text, ocr, app_name ON items BEGIN
                INSERT INTO items_fts(items_fts, rowid, text, ocr, app_name) VALUES ('delete', old.id, old.text, old.ocr, old.app_name);
                INSERT INTO items_fts(rowid, text, ocr, app_name) VALUES (new.id, new.text, new.ocr, new.app_name);
            END;
            """);
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var s = new SqliteConnectionStringBuilder { DataSource = path, Mode = mode };
        if (Vault.DatabasePassword is { } password) s.Password = password;
        var db = new SqliteConnection(s.ToString());
        try
        {
            db.Open();
            using var check = db.CreateCommand(); // a wrong key only shows on the first read
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            check.ExecuteScalar();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    /// <summary>Adds an item, or if the same content was copied before, moves that one to the front.</summary>
    public ClipItem Add(ClipItem item)
    {
        using (var bump = Cmd("UPDATE items SET used=$used, app_name=$an, app_path=$ap, device=$dev WHERE hash=$hash RETURNING id"))
        {
            bump.Parameters.AddWithValue("$used", Ms(item.Used));
            bump.Parameters.AddWithValue("$an", item.AppName);
            bump.Parameters.AddWithValue("$ap", (object?)item.AppPath ?? DBNull.Value);
            bump.Parameters.AddWithValue("$dev", item.Device);
            bump.Parameters.AddWithValue("$hash", item.Hash);
            if (bump.ExecuteScalar() is long existing)
            {
                Changed?.Invoke();
                return Get(existing) ?? item;
            }
        }

        using var cmd = Cmd("""
            INSERT INTO items (kind, text, rtf, html, files, image, thumb, img_w, img_h, app_name, app_path, device, created, used, ocr, hash)
            VALUES ($kind, $text, $rtf, $html, $files, $image, $thumb, $w, $h, $an, $ap, $dev, $created, $used, $ocr, $hash)
            RETURNING id
            """);
        cmd.Parameters.AddWithValue("$kind", (int)item.Kind);
        cmd.Parameters.AddWithValue("$text", item.Text);
        cmd.Parameters.AddWithValue("$rtf", (object?)item.Rtf ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$html", (object?)item.Html ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$files", item.Files.Length > 0 ? string.Join("\n", item.Files) : DBNull.Value);
        cmd.Parameters.AddWithValue("$image", (object?)item.ImagePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thumb", (object?)item.ThumbPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$w", item.ImageWidth);
        cmd.Parameters.AddWithValue("$h", item.ImageHeight);
        cmd.Parameters.AddWithValue("$an", item.AppName);
        cmd.Parameters.AddWithValue("$ap", (object?)item.AppPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dev", item.Device);
        cmd.Parameters.AddWithValue("$created", Ms(item.Created));
        cmd.Parameters.AddWithValue("$used", Ms(item.Used));
        cmd.Parameters.AddWithValue("$ocr", (object?)item.Ocr ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hash", item.Hash);
        item.Id = (long)cmd.ExecuteScalar()!;
        Changed?.Invoke();
        return item;
    }

    public ClipItem? Get(long id)
    {
        using var cmd = Cmd("SELECT * FROM items WHERE id=$id");
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public List<ClipItem> Query(ClipQuery q)
    {
        var where = new List<string>();
        using var cmd = _db.CreateCommand();
        var search = q.Search.Trim();
        if (search.Length >= 3)
        {
            // Trigram index: match the phrase anywhere in the text, recognised image text or app name.
            where.Add("id IN (SELECT rowid FROM items_fts WHERE items_fts MATCH $match)");
            cmd.Parameters.AddWithValue("$match", "\"" + search.Replace("\"", "\"\"") + "\"");
        }
        else if (search.Length > 0)
        {
            where.Add("(text LIKE $like ESCAPE '\\' OR app_name LIKE $like ESCAPE '\\')");
            cmd.Parameters.AddWithValue("$like", "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
        }
        if (q.Kind is { } kind) { where.Add("kind=$kind"); cmd.Parameters.AddWithValue("$kind", (int)kind); }
        if (q.AppPath is { } app) { where.Add("app_path=$app"); cmd.Parameters.AddWithValue("$app", app); }
        if (q.Device is { } dev) { where.Add("device=$dev"); cmd.Parameters.AddWithValue("$dev", dev); }
        if (q.Since is { } since) { where.Add("used>=$since"); cmd.Parameters.AddWithValue("$since", Ms(since)); }

        cmd.CommandText = "SELECT * FROM items" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                          " ORDER BY used DESC LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", q.Limit);

        var list = new List<ClipItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    /// <summary>Apps that appear in the history, most used first, for the app filter.</summary>
    public List<(string Name, string Path)> Apps()
    {
        using var cmd = Cmd("SELECT app_name, app_path, COUNT(*) c FROM items WHERE app_path IS NOT NULL GROUP BY app_path ORDER BY c DESC LIMIT 30");
        var list = new List<(string, string)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
        return list;
    }

    public void Touch(long id)
    {
        using var cmd = Cmd("UPDATE items SET used=$used WHERE id=$id");
        cmd.Parameters.AddWithValue("$used", Ms(DateTime.Now));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void UpdateText(long id, string text, ClipKind kind)
    {
        using var cmd = Cmd("UPDATE items SET text=$text, kind=$kind, rtf=NULL, html=NULL, hash=$hash WHERE id=$id");
        cmd.Parameters.AddWithValue("$text", text);
        cmd.Parameters.AddWithValue("$kind", (int)kind);
        cmd.Parameters.AddWithValue("$hash", "edit:" + id + ":" + Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetOcr(long id, string text)
    {
        using var cmd = Cmd("UPDATE items SET ocr=$ocr WHERE id=$id");
        cmd.Parameters.AddWithValue("$ocr", text);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        var item = Get(id);
        using var cmd = Cmd("DELETE FROM items WHERE id=$id");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        if (item is not null) DeleteFiles(item);
        Changed?.Invoke();
    }

    /// <summary>Removes history older than the cutoff (pinboards are kept separately and are not affected).</summary>
    public int Prune(DateTime cutoff)
    {
        var old = new List<ClipItem>();
        using (var sel = Cmd("SELECT * FROM items WHERE used < $cut"))
        {
            sel.Parameters.AddWithValue("$cut", Ms(cutoff));
            using var r = sel.ExecuteReader();
            while (r.Read()) old.Add(Read(r));
        }
        using (var del = Cmd("DELETE FROM items WHERE used < $cut"))
        {
            del.Parameters.AddWithValue("$cut", Ms(cutoff));
            del.ExecuteNonQuery();
        }
        old.ForEach(DeleteFiles);
        if (old.Count > 0) Changed?.Invoke();
        return old.Count;
    }

    public void Clear()
    {
        Prune(DateTime.MaxValue);
        Vault.CleanExports(TimeSpan.Zero);
    }

    /// <summary>Images that haven't been through OCR yet, newest first.</summary>
    public List<ClipItem> ImagesWithoutOcr(int limit)
    {
        using var cmd = Cmd("SELECT * FROM items WHERE kind=$kind AND ocr IS NULL ORDER BY used DESC LIMIT $limit");
        cmd.Parameters.AddWithValue("$kind", (int)ClipKind.Image);
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<ClipItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public long Count()
    {
        using var cmd = Cmd("SELECT COUNT(*) FROM items");
        return (long)cmd.ExecuteScalar()!;
    }

    private static void DeleteFiles(ClipItem item)
    {
        foreach (var p in new[] { item.ImagePath, item.ThumbPath })
            if (p is not null && p.StartsWith(ImageFolder, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(p); } catch { }
    }

    private static ClipItem Read(SqliteDataReader r)
    {
        string? S(string col) => r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));
        int I(string col) => r.IsDBNull(r.GetOrdinal(col)) ? 0 : r.GetInt32(r.GetOrdinal(col));
        return new ClipItem
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            Kind = (ClipKind)I("kind"),
            Text = S("text") ?? "",
            Rtf = S("rtf"),
            Html = S("html"),
            Files = S("files")?.Split('\n') ?? Array.Empty<string>(),
            ImagePath = S("image"),
            ThumbPath = S("thumb"),
            ImageWidth = I("img_w"),
            ImageHeight = I("img_h"),
            AppName = S("app_name") ?? "",
            AppPath = S("app_path"),
            Device = S("device") ?? "This PC",
            Created = FromMs(r.GetInt64(r.GetOrdinal("created"))),
            Used = FromMs(r.GetInt64(r.GetOrdinal("used"))),
            Ocr = S("ocr"),
            Hash = S("hash") ?? "",
        };
    }

    private SqliteCommand Cmd(string sql)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        return c;
    }

    private void Exec(string sql) { using var c = Cmd(sql); c.ExecuteNonQuery(); }

    private static long Ms(DateTime t) => t == DateTime.MaxValue ? long.MaxValue : new DateTimeOffset(t).ToUnixTimeMilliseconds();
    private static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public void Dispose() => _db.Dispose();
}
