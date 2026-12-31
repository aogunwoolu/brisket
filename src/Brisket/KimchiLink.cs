using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Brisket;

/// <summary>
/// Lets Kimchi, the selected-text bar from the same family, save text to a pinboard. Kimchi asks over a named pipe rather
/// than writing the pinboard file itself, because Brisket keeps pinboards in memory and would write over it.
///
/// One line of JSON each way, then the connection closes. Only this Windows account on this PC can connect. Any program
/// it runs could, though, so what arrives is only ever kept as text: checked for size, never opened or run.
///   {"do":"boards"}                                       gives {"boards":[{"id":"..","name":".."}],"synced":true}
///   {"do":"add","board":"id","text":"..","secret":false}  gives {"saved":"Replies"}, {"already":"Replies"} or {"secret":true}
/// </summary>
public sealed class KimchiLink : IDisposable
{
    public const string Name = "Brisket.Kimchi";
    public const int MaxText = 100_000;
    private const int MaxRequest = 1_000_000; // room for MaxText with every character escaped
    private const int MaxBoards = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private sealed record Request(string? Do, string? Board, string? Text, bool Secret);
    private sealed record BoardName(string Id, string Name);
    private sealed record Reply(BoardName[]? Boards = null, bool? Synced = null, string? Saved = null, string? Already = null, bool? Secret = null, string? Error = null);

    private readonly CancellationTokenSource _stop = new();

    /// <param name="answer">Turns a request into a reply. Called on a background thread.</param>
    public KimchiLink(string name, Func<string, string> answer) => _ = Task.Run(() => Listen(PipeName(name), answer));

    /// <summary>Pipe names are shared by everyone signed in to the PC, so each person gets their own.</summary>
    public static string PipeName(string name)
    {
        using var me = WindowsIdentity.GetCurrent();
        return name + "." + me.User!.Value;
    }

    private async Task Listen(string pipeName, Func<string, string> answer)
    {
        var wait = 20;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = Open(pipeName);
                wait = 20;
                await pipe.WaitForConnectionAsync(_stop.Token);
                // Somebody who connects and says nothing would keep everyone else out.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(3000);
                var request = await ReadLine(pipe, limit.Token);
                var reply = request is null ? Write(new Reply(Error: "size")) : answer(request);
                limit.CancelAfter(3000);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"), limit.Token);
            }
            catch (Exception ex)
            {
                if (_stop.IsCancellationRequested) return;
                if (ex is OperationCanceledException or IOException && ex is not UnauthorizedAccessException && !IsTaken(ex)) continue; // the other end gave up
                // The name stays taken until the last caller has let go too, which is usually a moment. If it lasts, something else has it.
                if (wait is > 2000 and < 5000) App.Log(ex);
                try { await Task.Delay(wait, _stop.Token); } catch { return; }
                wait = Math.Min(wait * 2, 10_000);
            }
        }
    }

    /// <summary>ERROR_PIPE_BUSY or ERROR_ACCESS_DENIED: something else already has the name.</summary>
    private static bool IsTaken(Exception ex) => (ex.HResult & 0xFFFF) is 231 or 5;

    private static NamedPipeServerStream Open(string pipeName)
    {
        using var me = WindowsIdentity.GetCurrent();
        var rules = new PipeSecurity();
        rules.SetOwner(me.Owner!);
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        // Windows also offers pipes to other PCs, through file sharing.
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rules.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, rules);
    }

    /// <summary>Reads up to the end of the line, or gives null if it's too long.</summary>
    private static async Task<string?> ReadLine(Stream from, CancellationToken stop)
    {
        using var all = new MemoryStream();
        var part = new byte[16 * 1024];
        while (true)
        {
            var n = await from.ReadAsync(part, stop);
            var end = Array.IndexOf(part, (byte)'\n', 0, n);
            all.Write(part, 0, end >= 0 ? end : n);
            if (all.Length > MaxRequest) return null;
            if (end >= 0 || n == 0) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }
    }

    /// <summary>Works out the reply to one request, saving to a pinboard if that's what it asks. Call on the UI thread.</summary>
    public static string Answer(string request, PinboardStore pinboards)
    {
        try { return Write(Carry(JsonSerializer.Deserialize<Request>(request, Json), pinboards)); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Write(new Reply(Error: "unclear")); }
        catch (Exception ex) { App.Log(ex); return Write(new Reply(Error: "failed")); }
    }

    private static string Write(Reply reply) => JsonSerializer.Serialize(reply, Json);

    private static Reply Carry(Request? r, PinboardStore pinboards)
    {
        if (r?.Do == "boards")
            return new Reply(Boards: pinboards.Boards.Take(MaxBoards).Select(b => new BoardName(b.Id, b.Name)).ToArray(), Synced: pinboards.InOneDrive);
        if (r?.Do != "add") return new Reply(Error: "unclear");

        if (string.IsNullOrWhiteSpace(r.Text)) return new Reply(Error: "empty");
        if (r.Text.Length > MaxText) return new Reply(Error: "size");
        if (pinboards.Boards.FirstOrDefault(b => b.Id == r.Board) is not { } board) return new Reply(Error: "gone");
        var text = r.Text.Replace('\0', ' ');
        var secret = Classifier.IsSecret(text);
        // Pinboards can sync, so a key or card number is only kept once the person has said so.
        if (secret && !r.Secret) return new Reply(Secret: true, Synced: pinboards.InOneDrive);

        var hash = ClipboardWatcher.Hash("text", text);
        if (board.Items.Any(i => i.Hash == hash)) return new Reply(Already: board.Name);
        pinboards.Add(board, new ClipItem
        {
            Kind = Classifier.ForText(text, null), Text = text, Hash = hash, Secret = secret || r.Secret,
            AppName = "Kimchi", Created = DateTime.Now, Used = DateTime.Now,
        });
        return new Reply(Saved: board.Name);
    }

    public void Dispose() => _stop.Cancel();
}
