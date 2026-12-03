using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NekcaCrm.Core.Model;

/// <summary>
/// An appointment made from a call. <paramref name="Start"/> is wall-clock time where NEKCA is (no time zone stored),
/// <paramref name="With"/> the staff names, <paramref name="Where"/> a service location or anything typed.
/// </summary>
public sealed record Appointment(DateTime Start, int Minutes, string Where = "", IReadOnlyList<string>? With = null)
{
    public IReadOnlyList<string> People => With ?? [];
    public DateTime End => Start.AddMinutes(Minutes);
}

/// <summary>
/// The phone log List has no date column for appointments, so one is kept as a single line in "Additional Follow Up":
/// <c>[APPT 2026-12-05 10:00 60m | North | with Lee Sample, Pat Example]</c>. Everything else in the field is left as it was.
/// </summary>
public static partial class AppointmentTag
{
    [GeneratedRegex(@"^\s*\[APPT (?<date>\d{4}-\d{2}-\d{2}) (?<time>\d{1,2}:\d{2}) (?<min>\d{1,4})m(?<rest>[^\]]*)\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Line();

    public static string Format(Appointment a)
    {
        var sb = new StringBuilder("[APPT ")
            .Append(a.Start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(' ')
            .Append(Math.Clamp(a.Minutes, 5, 9999).ToString(CultureInfo.InvariantCulture)).Append('m');
        sb.Append(" | ").Append(Clean(a.Where));
        if (a.People.Count > 0) sb.Append(" | with ").Append(string.Join(", ", a.People.Select(Clean)));
        return sb.Append(']').ToString();
    }

    /// <summary>True for the appointment line (so note parsing can skip it).</summary>
    public static bool IsTag(string line) => Line().IsMatch(line);

    /// <summary>The appointment in a field's text, or null. The first tag wins if someone typed two.</summary>
    public static Appointment? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var m = Line().Match(raw);
            if (!m.Success) continue;
            if (!DateTime.TryParseExact($"{m.Groups["date"].Value} {m.Groups["time"].Value}", ["yyyy-MM-dd H:mm", "yyyy-MM-dd HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) continue;
            var parts = m.Groups["rest"].Value.Split('|').Select(p => p.Trim()).ToList();
            var where = parts.Count > 1 ? parts[1] : "";
            var with = parts.Skip(2).FirstOrDefault(p => p.StartsWith("with ", StringComparison.OrdinalIgnoreCase)) is { } w
                ? w[5..].Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToList() : [];
            return new Appointment(start, int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture), where, with);
        }
        return null;
    }

    /// <summary>The field's text with the appointment line put first (replacing any old one), or removed when null.</summary>
    public static string Set(string? text, Appointment? appointment)
    {
        var rest = Without(text);
        if (appointment is null) return rest;
        return rest.Length == 0 ? Format(appointment) : Format(appointment) + "\n" + rest;
    }

    /// <summary>The field's text without the appointment line.</summary>
    public static string Without(string? text) =>
        string.Join("\n", (text ?? "").ReplaceLineEndings("\n").Split('\n').Where(l => !IsTag(l))).Trim('\n');

    // the tag's own separators can't appear inside a value
    private static string Clean(string s) => s.Replace('|', '/').Replace('[', '(').Replace(']', ')').Replace(',', ' ').ReplaceLineEndings(" ").Trim();
}
