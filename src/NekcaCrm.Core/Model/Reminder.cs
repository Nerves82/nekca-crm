using System.Globalization;
using System.Text.RegularExpressions;

namespace NekcaCrm.Core.Model;

/// <summary>
/// A reminder someone set for themselves on a call: keeps the call in front of them until it's closed or they mark the
/// reminder done. <paramref name="Due"/> is wall-clock time where NEKCA is; <paramref name="For"/> is the person's name.
/// </summary>
public sealed record Reminder(DateTime Due, string For, string Note = "")
{
    public bool IsFor(StaffMember me) => string.Equals(For.Trim(), me.Name.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The phone log List has no column for reminders, so each is one line in "Additional Follow Up", like appointments:
/// <c>[REMIND 2026-12-05 09:00 | Lee Sample | Check the deposit came in]</c>. One per person per call; everything
/// else in the field is left as it was.
/// </summary>
public static partial class ReminderTag
{
    [GeneratedRegex(@"^\s*\[REMIND (?<date>\d{4}-\d{2}-\d{2}) (?<time>\d{1,2}:\d{2})\s*\|(?<who>[^|\]]*)(\|(?<note>[^\]]*))?\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Line();

    public static string Format(Reminder r)
    {
        var line = $"[REMIND {r.Due.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} | {Clean(r.For)}";
        return (Clean(r.Note) is { Length: > 0 } note ? $"{line} | {note}" : line) + "]";
    }

    /// <summary>True for a reminder line (so note parsing can skip it).</summary>
    public static bool IsTag(string line) => Line().IsMatch(line);

    /// <summary>Every reminder in a field's text (the first one per person if someone typed two).</summary>
    public static IReadOnlyList<Reminder> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var found = new List<Reminder>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var m = Line().Match(raw);
            if (!m.Success) continue;
            if (!DateTime.TryParseExact($"{m.Groups["date"].Value} {m.Groups["time"].Value}", ["yyyy-MM-dd H:mm", "yyyy-MM-dd HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)) continue;
            var who = m.Groups["who"].Value.Trim();
            if (who.Length == 0 || found.Any(r => string.Equals(r.For, who, StringComparison.OrdinalIgnoreCase))) continue;
            found.Add(new Reminder(due, who, m.Groups["note"].Value.Trim()));
        }
        return found;
    }

    /// <summary>
    /// The field's text with <paramref name="who"/>'s reminder replaced (or removed when null). The line goes after any
    /// other tag lines at the top, so notes stay below.
    /// </summary>
    public static string Set(string? text, string who, Reminder? reminder)
    {
        var lines = (text ?? "").ReplaceLineEndings("\n").Split('\n')
            .Where(l => !(IsTag(l) && Parse(l) is [var r] && string.Equals(r.For, Clean(who), StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (reminder is not null)
        {
            var at = lines.TakeWhile(l => IsTag(l) || AppointmentTag.IsTag(l)).Count();
            lines.Insert(at, Format(reminder with { For = who }));
        }
        return string.Join("\n", lines).Trim('\n');
    }

    /// <summary>The field's text without any reminder lines.</summary>
    public static string Without(string? text) =>
        string.Join("\n", (text ?? "").ReplaceLineEndings("\n").Split('\n').Where(l => !IsTag(l))).Trim('\n');

    /// <summary>The field's text with every reminder line back at the top (after the appointment line).</summary>
    public static string Put(string? text, IReadOnlyList<Reminder> reminders) =>
        reminders.Aggregate(Without(text), (t, r) => Set(t, r.For, r));

    // the tag's own separators can't appear inside a value
    private static string Clean(string s) => s.Replace('|', '/').Replace('[', '(').Replace(']', ')').ReplaceLineEndings(" ").Trim();
}
