using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Brisket;

/// <summary>Text transformations for the editor. Each takes text and returns the changed text, or throws with a readable message.</summary>
public static class TextTools
{
    // Case

    public static string Upper(string s) => s.ToUpper(CultureInfo.CurrentCulture);
    public static string Lower(string s) => s.ToLower(CultureInfo.CurrentCulture);
    public static string Title(string s) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower(CultureInfo.CurrentCulture));

    public static string Sentence(string s)
    {
        var lower = s.ToLower(CultureInfo.CurrentCulture).ToCharArray();
        var capitalise = true;
        for (var i = 0; i < lower.Length; i++)
        {
            if (capitalise && char.IsLetter(lower[i])) { lower[i] = char.ToUpper(lower[i], CultureInfo.CurrentCulture); capitalise = false; }
            else if (lower[i] is '.' or '!' or '?' or '\n') capitalise = true;
        }
        return new string(lower);
    }

    private static string[] Words(string s) =>
        Regex.Split(Regex.Replace(s.Trim(), "([a-z0-9])([A-Z])", "$1 $2"), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();

    public static string Camel(string s)
    {
        var w = Words(s);
        return string.Concat(w.Select((x, i) => i == 0 ? x.ToLowerInvariant() : char.ToUpperInvariant(x[0]) + x[1..].ToLowerInvariant()));
    }

    public static string Snake(string s) => string.Join("_", Words(s).Select(w => w.ToLowerInvariant()));
    public static string Kebab(string s) => string.Join("-", Words(s).Select(w => w.ToLowerInvariant()));

    // Lines

    private static string[] Lines(string s) => s.ReplaceLineEndings("\n").Split('\n');
    private static string Join(string[] lines) => string.Join(Environment.NewLine, lines);

    public static string TrimLines(string s) => Join(Lines(s).Select(l => l.Trim()).ToArray());
    public static string RemoveEmptyLines(string s) => Join(Lines(s).Where(l => l.Trim().Length > 0).ToArray());
    public static string JoinLines(string s) => string.Join(" ", Lines(s).Select(l => l.Trim()).Where(l => l.Length > 0));
    public static string SortAscending(string s) => Join(Lines(s).OrderBy(l => l, StringComparer.CurrentCultureIgnoreCase).ToArray());
    public static string SortDescending(string s) => Join(Lines(s).OrderByDescending(l => l, StringComparer.CurrentCultureIgnoreCase).ToArray());
    public static string Unique(string s) => Join(Lines(s).Distinct().ToArray());
    public static string ReverseLines(string s) => Join(Lines(s).Reverse().ToArray());
    public static string CollapseSpaces(string s) => Regex.Replace(s, @"[ \t]{2,}", " ");
    public static string TabsToSpaces(string s) => s.Replace("\t", "    ");

    // Convert

    public static string UrlEncode(string s) => Uri.EscapeDataString(s);
    public static string UrlDecode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
    public static string Base64Encode(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    public static string Base64Decode(string s)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(s.Trim())); }
        catch (FormatException) { throw new InvalidOperationException("That isn't valid Base64."); }
    }

    public static string HtmlEscape(string s) => WebUtility.HtmlEncode(s);
    public static string HtmlUnescape(string s) => WebUtility.HtmlDecode(s);

    public static string JsonFormat(string s) => ReformatJson(s, indented: true);
    public static string JsonMinify(string s) => ReformatJson(s, indented: false);

    private static string ReformatJson(string s, bool indented)
    {
        try
        {
            using var doc = JsonDocument.Parse(s, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = indented,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"That isn't valid JSON ({ex.Message.Split('.')[0].ToLowerInvariant()}).");
        }
    }

    /// <summary>Turns text into a quoted string literal, escaping quotes, backslashes and line breaks.</summary>
    public static string Escape(string s) => JsonSerializer.Serialize(s, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static string Unescape(string s)
    {
        var t = s.Trim();
        if (!(t.StartsWith('"') && t.EndsWith('"'))) t = "\"" + t + "\"";
        try { return JsonSerializer.Deserialize<string>(t) ?? s; }
        catch (JsonException) { throw new InvalidOperationException("That doesn't look like an escaped string."); }
    }

    // Counting

    public static string Stats(string s)
    {
        var lines = s.Length == 0 ? 0 : Lines(s).Length;
        var words = Regex.Matches(s, @"\S+").Count;
        return $"{lines:N0} line{(lines == 1 ? "" : "s")}, {words:N0} word{(words == 1 ? "" : "s")}, {s.Length:N0} character{(s.Length == 1 ? "" : "s")}";
    }
}
