using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Brisket.Tests;

internal static class Sandbox
{
    public static readonly string Dir = Path.Combine(Path.GetTempPath(), "brisket-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Everything Brisket saves goes here, never to the real history, settings or OneDrive.</summary>
    [ModuleInitializer]
    internal static void Start() => Environment.SetEnvironmentVariable("BRISKET_DATA", Dir);

    public static void Clean() { SqliteConnection.ClearAllPools(); if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
}

public class SecretTests
{
    [Theory]
    [InlineData("sk-proj-abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("4242 4242 4242 4242")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n-----END OPENSSH PRIVATE KEY-----")]
    public void Spots(string text) => Assert.True(Classifier.IsSecret(text));

    [Theory]
    [InlineData("Dinner is at seven. Bring the good bread.")]
    [InlineData("4242 4242 4242 4243")] // fails the check digit
    [InlineData("+44 7700 900123")]
    [InlineData("https://example.com/sk-abcdefghijklmnopqrstuvwxyz")]
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")] // a file hash
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    public void Leaves_ordinary_copies_alone(string text) => Assert.False(Classifier.IsSecret(text));

    [Fact]
    public void Masks_all_but_the_ends()
    {
        var m = ClipItem.Mask("sk-proj-abcdefghijklmnop9fQ2");
        Assert.StartsWith("sk-p", m);
        Assert.EndsWith("9fQ2", m);
        Assert.DoesNotContain("abcdef", m);
    }
}

public class StoreTests
{
    private static ClipItem Item(string text, DateTime? used = null) => new() { Text = text, Hash = text, AppName = "Test", Secret = Classifier.IsSecret(text), Created = DateTime.Now, Used = used ?? DateTime.Now };

    [Fact]
    public void Forgets_old_secrets_and_nothing_else()
    {
        Sandbox.Clean();
        using var s = new ClipStore();
        s.Add(Item("4242 4242 4242 4242", DateTime.Now.AddHours(-2)));
        s.Add(Item("5555 5555 5555 4444"));
        s.Add(Item("hello there", DateTime.Now.AddHours(-2)));
        Assert.Equal(1, s.ForgetSecrets(DateTime.Now.AddHours(-1)));
        Assert.Equal(["5555 5555 5555 4444", "hello there"], s.Query(new ClipQuery()).Select(i => i.Text));
        Assert.Equal(["hello there"], s.Query(new ClipQuery(NoSecrets: true)).Select(i => i.Text)); // what assistants see
    }

    [Fact]
    public void Copying_the_same_picture_again_leaves_no_files_behind()
    {
        Sandbox.Clean();
        using var s = new ClipStore();
        ClipItem Picture()
        {
            var i = Item("");
            i.Kind = ClipKind.Image; i.Hash = "image:1";
            i.ImagePath = Path.Combine(ClipStore.ImageFolder, Guid.NewGuid().ToString("N") + ".png");
            i.ThumbPath = i.ImagePath.Replace(".png", ".t.png");
            File.WriteAllText(i.ImagePath, "x"); File.WriteAllText(i.ThumbPath, "x");
            return i;
        }
        s.Add(Picture()); s.Add(Picture()); var kept = s.Add(Picture());
        Assert.Equal(2, Directory.GetFiles(ClipStore.ImageFolder).Length);
        Assert.True(File.Exists(kept.ImagePath));

        var orphan = Path.Combine(ClipStore.ImageFolder, "old.png");
        File.WriteAllText(orphan, "x"); File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddDays(-1));
        Assert.Equal(1, s.DeleteOrphanedImages());
        Assert.True(File.Exists(kept.ImagePath));
    }

    [Fact]
    public void Opens_a_history_from_before_secrets()
    {
        Sandbox.Clean();
        using (var s = new ClipStore()) s.Add(Item("kept"));
        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection($"Data Source={Path.Combine(ClipStore.Folder, "brisket.db")}")) { db.Open(); using var c = db.CreateCommand(); c.CommandText = "ALTER TABLE items DROP COLUMN secret"; c.ExecuteNonQuery(); }
        SqliteConnection.ClearAllPools();
        using (var readOnly = new ClipStore(readOnly: true)) Assert.Equal("kept", Assert.Single(readOnly.Query(new ClipQuery(NoSecrets: true))).Text);
        using var again = new ClipStore();
        Assert.Equal("kept", Assert.Single(again.Query(new ClipQuery())).Text);
    }

    [Fact]
    public void Starts_again_when_the_database_is_damaged()
    {
        Sandbox.Clean();
        Directory.CreateDirectory(ClipStore.Folder);
        File.WriteAllText(Path.Combine(ClipStore.Folder, "brisket.db"), new string('x', 5000));
        using var s = new ClipStore();
        s.Add(Item("works"));
        Assert.Equal(1, s.Count());
        Assert.Contains(Directory.GetFiles(ClipStore.Folder), f => f.EndsWith(".damaged"));
    }
}

public class PinboardTests
{
    [Fact]
    public void Never_saves_over_pinboards_it_could_not_read()
    {
        Sandbox.Clean();
        var first = new PinboardStore(sync: false, watch: false);
        first.Create("Recipes", "#5E8F5A");
        var file = Path.Combine(first.Folder, "pinboards.json");
        var good = File.ReadAllText(file);

        // Half of the file has synced when Brisket starts, and something is pinned before the rest arrives.
        File.WriteAllText(file, good[..(good.Length / 2)]);
        var second = new PinboardStore(sync: false, watch: false);
        Assert.Empty(second.Boards);
        File.WriteAllText(file, good);
        second.Create("Replies", "#4C7BA8");
        Assert.Equal(["Recipes", "Replies"], new PinboardStore(sync: false, watch: false).Boards.Select(b => b.Name).Order());
    }

    [Fact]
    public void Keeps_a_copy_when_the_file_stays_unreadable()
    {
        Sandbox.Clean();
        var folder = new PinboardStore(sync: false, watch: false).Folder;
        File.WriteAllText(Path.Combine(folder, "pinboards.json"), "{ \"Boards\": [ {");
        new PinboardStore(sync: false, watch: false).Create("New", "#8A8A8A");
        Assert.Equal("{ \"Boards\": [ {", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "unread-*.json"))));
    }
}