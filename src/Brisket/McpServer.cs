using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Brisket;

/// <summary>
/// A Model Context Protocol server over stdin/stdout, started with "Brisket.exe --mcp" by an AI assistant
/// (Claude, Cursor, Codex and others). It can only read: search and list history and pinboards.
/// </summary>
public static class McpServer
{
    private const string LatestProtocol = "2025-06-18";

    public static void Run()
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonObject? request;
            try { request = JsonNode.Parse(line) as JsonObject; }
            catch { Send(output, Error(null, -32700, "Couldn't parse that message as JSON.")); continue; }
            if (request is null) continue;

            var id = request["id"]?.DeepClone();
            var method = request["method"]?.GetValue<string>() ?? "";
            if (id is null) continue; // a notification, such as notifications/initialized: nothing to reply to

            try
            {
                Send(output, method switch
                {
                    "initialize" => Result(id, Initialize(request["params"] as JsonObject)),
                    "ping" => Result(id, new JsonObject()),
                    "tools/list" => Result(id, new JsonObject { ["tools"] = Tools() }),
                    "tools/call" => Result(id, Call(request["params"] as JsonObject)),
                    _ => Error(id, -32601, $"Brisket doesn't support '{method}'."),
                });
            }
            catch (Exception ex)
            {
                Send(output, Error(id, -32603, ex.Message));
            }
        }
    }

    private static JsonObject Initialize(JsonObject? p) => new()
    {
        ["protocolVersion"] = p?["protocolVersion"]?.GetValue<string>() ?? LatestProtocol,
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = "brisket",
            ["version"] = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0",
        },
        ["instructions"] = "Brisket is the user's clipboard history on Windows. Use search_clipboard to find things they copied, recent_clipboard for the latest items, and the pinboard tools for saved snippets.",
    };

    private static JsonArray Tools() => new()
    {
        Tool("search_clipboard", "Search the user's clipboard history. Matches text anywhere in copied items, text found in copied images, and the name of the app it came from.",
            new JsonObject
            {
                ["query"] = Prop("string", "Text to look for."),
                ["kind"] = Kinds(),
                ["limit"] = Prop("integer", "Most results to return (default 20, max 100)."),
            }, "query"),
        Tool("recent_clipboard", "The most recent things the user copied, newest first.",
            new JsonObject
            {
                ["kind"] = Kinds(),
                ["limit"] = Prop("integer", "How many (default 10, max 100)."),
            }),
        Tool("get_clip", "The full content of one clipboard history item, by the id from a search.",
            new JsonObject { ["id"] = Prop("integer", "Item id.") }, "id"),
        Tool("list_pinboards", "The user's pinboards (saved collections of snippets, links, colours and templates).", new JsonObject()),
        Tool("get_pinboard", "Everything saved in one pinboard.",
            new JsonObject { ["name"] = Prop("string", "Pinboard name (not case sensitive).") }, "name"),
    };

    private static JsonObject Call(JsonObject? p)
    {
        if (!Settings.Load().AllowMcp)
            return Text("Brisket's owner has turned off access for AI assistants. They can turn it back on in Brisket's settings.", isError: true);

        var name = p?["name"]?.GetValue<string>() ?? "";
        var args = p?["arguments"] as JsonObject ?? new JsonObject();
        int Limit(int fallback) => Math.Clamp(args["limit"]?.GetValue<int>() ?? fallback, 1, 100);
        ClipKind? Kind() => args["kind"]?.GetValue<string>() is { } k && Enum.TryParse<ClipKind>(k, true, out var kind) ? kind : null;

        switch (name)
        {
            case "search_clipboard":
            {
                var query = args["query"]?.GetValue<string>() ?? "";
                using var store = new ClipStore(readOnly: true);
                return Json(store.Query(new ClipQuery(query, Kind(), Limit: Limit(20), NoSecrets: true)).Select(i => Summary(i)));
            }
            case "recent_clipboard":
            {
                using var store = new ClipStore(readOnly: true);
                return Json(store.Query(new ClipQuery(Kind: Kind(), Limit: Limit(10), NoSecrets: true)).Select(i => Summary(i)));
            }
            case "get_clip":
            {
                var id = args["id"]?.GetValue<long>() ?? 0;
                using var store = new ClipStore(readOnly: true);
                return store.Get(id) is { Secret: false } item ? Json(Summary(item, full: true)) : Text($"There's no item with id {id}.", isError: true);
            }
            case "list_pinboards":
                return Json(new PinboardStore(Settings.Load().SyncPinboards, watch: false).Boards.Select(b => new { b.Name, items = b.Items.Count }));
            case "get_pinboard":
            {
                var wanted = args["name"]?.GetValue<string>() ?? "";
                var board = new PinboardStore(Settings.Load().SyncPinboards, watch: false).Boards.FirstOrDefault(b => string.Equals(b.Name, wanted, StringComparison.OrdinalIgnoreCase));
                return board is null
                    ? Text($"There's no pinboard called \"{wanted}\".", isError: true)
                    : Json(new { board.Name, items = board.Items.Where(i => !i.Secret && !Classifier.IsSecret(i.Text)).Select(i => Summary(i, full: true)) });
            }
            default:
                return Text($"Unknown tool '{name}'.", isError: true);
        }
    }

    /// <summary>Where the assistant can open a picture. An encrypted one is only unlocked when it asks for that item.</summary>
    private static string? ImageFile(ClipItem i, bool full) =>
        i.ImagePath is not { } path || !File.Exists(path) ? null : !Vault.On ? path : full ? Vault.Export(path) : null;

    private static object Summary(ClipItem i, bool full = false)
    {
        var text = i.Kind switch
        {
            ClipKind.Image => string.IsNullOrEmpty(i.Ocr) ? null : i.Ocr,
            _ => i.Text,
        };
        if (!full && text is { Length: > 2000 }) text = text[..2000] + "…";
        return new
        {
            id = i.Id > 0 ? i.Id : (long?)null,
            kind = i.Kind.ToString().ToLowerInvariant(),
            text,
            files = i.Kind == ClipKind.File ? i.Files : null,
            image = i.Kind == ClipKind.Image ? new { path = ImageFile(i, full), width = i.ImageWidth, height = i.ImageHeight } : null,
            app = i.AppName,
            device = i.Device,
            copied = i.Used.ToString("yyyy-MM-dd HH:mm"),
        };
    }

    // JSON-RPC and MCP shapes

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static JsonObject Json(object value) => Text(JsonSerializer.Serialize(value, JsonOpts));

    private static JsonObject Text(string text, bool isError = false) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        },
        ["annotations"] = new JsonObject { ["readOnlyHint"] = true },
    };

    private static JsonObject Prop(string type, string description) => new() { ["type"] = type, ["description"] = description };

    private static JsonObject Kinds() => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray("text", "link", "image", "file", "code", "color"),
        ["description"] = "Only this kind of item.",
    };

    private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static void Send(StreamWriter output, JsonObject message) => output.WriteLine(message.ToJsonString());
}
