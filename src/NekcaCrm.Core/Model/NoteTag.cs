using System.Globalization;
using System.Text.RegularExpressions;

namespace NekcaCrm.Core.Model;

/// <summary>
/// Follow-up notes kept in the phone log's "Follow Up Note" column, newest first, one per line:
/// <c>[Sevren Brewer - 12/04/26 3:15 PM {Called back, left a message}]</c>. Text in the column that isn't in this form
/// (written in Lists, or before the app did this) is kept as the oldest note. Time is wall-clock time where NEKCA is.
/// </summary>
public static partial class NoteTag
{
    [GeneratedRegex(@"\[(?<who>[^\[\]{}\r\n]{1,100}?) - (?<date>\d{1,2}/\d{1,2}/\d{2,4})(?: (?<time>\d{1,2}:\d{2} ?[AaPp][Mm]))? \{(?<text>.*?)\}\]", RegexOptions.Singleline)]
    private static partial Regex Tag();

    public sealed record Entry(DateTime At, string Who, string Text);

    public static string Format(DateTime at, string who, string text) =>
        $"[{Clean(who)} - {at.ToString("MM/dd/yy h:mm tt", CultureInfo.InvariantCulture)} {{{CleanText(text)}}}]";

    /// <summary>The tagged notes (newest first, as written) and whatever else is in the column (null: nothing).</summary>
    public static (IReadOnlyList<Entry> Notes, string? Other) Parse(string? text)
    {
        var s = text ?? "";
        var notes = new List<Entry>();
        foreach (Match m in Tag().Matches(s))
        {
            var when = m.Groups["date"].Value + (m.Groups["time"].Success ? " " + m.Groups["time"].Value.ToUpperInvariant().Replace("AM", " AM").Replace("PM", " PM").Replace("  ", " ") : "");
            var at = DateTime.TryParse(when, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
            notes.Add(new Entry(at, m.Groups["who"].Value.Trim(), m.Groups["text"].Value.Trim()));
        }
        var other = Tag().Replace(s, "\n").Trim();
        other = MultiSpace().Replace(other.ReplaceLineEndings("\n"), "\n").Trim();
        return (notes, other.Length == 0 ? null : other);
    }

    /// <summary><paramref name="existing"/> with a new note at the top.</summary>
    public static string Prepend(string? existing, DateTime at, string who, string text, string separator = "\n")
    {
        var rest = (existing ?? "").Trim();
        var tag = Format(at, who, text);
        return rest.Length == 0 ? tag : tag + separator + rest;
    }

    private static string Clean(string s) => new string((s ?? "").Where(c => c is not ('[' or ']' or '{' or '}' or '\r' or '\n')).ToArray()).Replace(" - ", " – ").Trim();
    // one line per note, and nothing that would end the tag early
    private static string CleanText(string s) => (s ?? "").ReplaceLineEndings(" ").Replace("}]", "} ]").Trim();

    [GeneratedRegex(@"\n\s*\n+")]
    private static partial Regex MultiSpace();
}
