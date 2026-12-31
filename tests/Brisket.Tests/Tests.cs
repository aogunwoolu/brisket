using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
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

public class KimchiLinkTests
{
    private static PinboardStore Fresh(out Pinboard board)
    {
        Sandbox.Clean();
        var s = new PinboardStore(sync: false, watch: false);
        board = s.Create("Replies", "#8A8A8A");
        return s;
    }

    private static string Add(string board, string text, bool secret = false) => JsonSerializer.Serialize(new { @do = "add", board, text, secret });

    [Fact]
    public void Lists_pinboards_by_name_only()
    {
        var s = Fresh(out var b);
        s.Add(b, new ClipItem { Text = "private words", Hash = "1" });
        Assert.Equal($$"""{"boards":[{"id":"{{b.Id}}","name":"Replies"}],"synced":false}""", KimchiLink.Answer("""{"do":"boards"}""", s));
    }

    [Fact]
    public void Saves_text_once_and_it_is_there_after_a_restart()
    {
        var s = Fresh(out var b);
        Assert.Equal("""{"saved":"Replies"}""", KimchiLink.Answer(Add(b.Id, "Thanks, \"see you\" at 3 \U0001F44D\r\nSam"), s));
        Assert.Equal("""{"already":"Replies"}""", KimchiLink.Answer(Add(b.Id, "Thanks, \"see you\" at 3 \U0001F44D\r\nSam"), s));
        var item = Assert.Single(Assert.Single(new PinboardStore(sync: false, watch: false).Boards).Items);
        Assert.Equal(("Thanks, \"see you\" at 3 \U0001F44D\r\nSam", ClipKind.Text, "Kimchi", false), (item.Text, item.Kind, item.AppName, item.Secret));
        Assert.Null(item.AppPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"do\":\"add\"")]
    [InlineData("{\"do\":\"delete\",\"board\":\"x\"}")]
    [InlineData("{\"do\":\"add\",\"text\":5}")]
    [InlineData("{\"do\":\"add\",\"board\":\"x\",\"text\":\"\\ud800\"}")]
    public void Turns_down_nonsense(string request)
    {
        var s = Fresh(out _);
        Assert.StartsWith("""{"error":""", KimchiLink.Answer(request, s));
        Assert.Empty(s.Boards[0].Items);
    }

    [Fact]
    public void Turns_down_what_it_should_not_keep()
    {
        var s = Fresh(out var b);
        Assert.Equal("""{"error":"size"}""", KimchiLink.Answer(Add(b.Id, new string('a', KimchiLink.MaxText + 1)), s));
        Assert.Equal("""{"error":"empty"}""", KimchiLink.Answer(Add(b.Id, " \r\n "), s));
        Assert.Equal("""{"error":"gone"}""", KimchiLink.Answer(Add("nope", "hello"), s));
        Assert.Equal("""{"synced":false,"secret":true}""", KimchiLink.Answer(Add(b.Id, "4242 4242 4242 4242"), s));
        Assert.Empty(b.Items);
        Assert.Equal("""{"saved":"Replies"}""", KimchiLink.Answer(Add(b.Id, "4242 4242 4242 4242", secret: true), s));
        Assert.True(Assert.Single(b.Items).Secret); // so it's masked, and AI assistants don't see it
    }

    [Fact]
    public void A_program_to_run_is_only_text()
    {
        var s = Fresh(out var b);
        KimchiLink.Answer(Add(b.Id, @"C:\Windows\System32\calc.exe"), s);
        KimchiLink.Answer(Add(b.Id, "file:///C:/Windows/System32/calc.exe"), s);
        Assert.All(b.Items, i => { Assert.Equal(ClipKind.Text, i.Kind); Assert.Empty(i.Files); });
    }

    // Over the pipe itself

    private static async Task<string> Ask(string name, string line, int wait = 5000)
    {
        using var pipe = new NamedPipeClientStream(".", KimchiLink.PipeName(name), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(wait);
        try { await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(line + "\n")); } catch (IOException) { } // turned down part-way
        using var r = new StreamReader(pipe);
        return await r.ReadLineAsync() ?? "";
    }

    [Fact]
    public async Task Answers_over_the_pipe_whatever_the_last_caller_did()
    {
        var name = "Brisket.Kimchi.UnitTest" + Guid.NewGuid().ToString("N");
        using var link = new KimchiLink(name, r => "got " + r.Length);
        Assert.Equal("got 5", await Ask(name, "hello"));
        Assert.Equal("got 300000", await Ask(name, new string('a', 300_000)));
        // Connects and leaves, connects and says nothing, says far too much.
        using (var rude = new NamedPipeClientStream(".", KimchiLink.PipeName(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly)) rude.Connect(5000);
        using var silent = new NamedPipeClientStream(".", KimchiLink.PipeName(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        silent.Connect(5000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("got 2", await Ask(name, "hi", 10_000));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 6000);
        try { Assert.DoesNotContain("got", await Ask(name, new string('a', 3_000_000))); } catch (IOException) { }
        Assert.Equal("got 2", await Ask(name, "ok"));
    }

    [Fact]
    public async Task Answers_the_next_caller_while_the_last_one_is_still_letting_go()
    {
        var name = "Brisket.Kimchi.UnitTest" + Guid.NewGuid().ToString("N");
        using var link = new KimchiLink(name, r => "got " + r.Length);
        for (var i = 0; i < 40; i++)
        {
            using var slow = new NamedPipeClientStream(".", KimchiLink.PipeName(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            slow.Connect(1500);
            slow.Write("hello\n"u8);
            Assert.Equal("got 5", new StreamReader(slow).ReadLine());
            _ = Task.Delay(i * 5).ContinueWith(_ => slow.Dispose());
            Assert.Equal("got 2", await Ask(name, "hi", 1500)); // what Kimchi waits
            await Task.Delay(i % 3 * 10);
        }
    }

    [Fact]
    public async Task Only_this_account_on_this_pc_may_connect()
    {
        var name = "Brisket.Kimchi.UnitTest" + Guid.NewGuid().ToString("N");
        using var link = new KimchiLink(name, r => r);
        using var pipe = new NamedPipeClientStream(".", KimchiLink.PipeName(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().Select(r => (r.AccessControlType, r.IdentityReference.Value)).ToList();
        Assert.Equal([(AccessControlType.Deny, "S-1-5-2"), (AccessControlType.Allow, WindowsIdentity.GetCurrent().User!.Value)], rules);
    }
}