namespace NekcaCrm.Core.Rules;

/// <summary>US phone numbers, stored as ten digits.</summary>
public static class Phone
{
    /// <summary>Ten digits from "(802) 555-0142", "802.555.0142" or "1-802-555-0142"; null if it isn't a US number.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Any(c => char.IsLetter(c))) return null;
        var d = new string(text.Where(char.IsAsciiDigit).ToArray());
        if (d.Length == 11 && d[0] == '1') d = d[1..];
        return d.Length == 10 ? d : null;
    }

    /// <summary>"(802) 555-0142" for a valid number, otherwise the text as given.</summary>
    public static string Format(string? text) =>
        Normalize(text) is { } d ? $"({d[..3]}) {d[3..6]}-{d[6..]}" : text ?? "";

    /// <summary>"+18025550142" (E.164) for a valid US number, otherwise null.</summary>
    public static string? E164(string? text) => Normalize(text) is { } d ? "+1" + d : null;

    /// <summary>
    /// A link that starts a Teams phone call to the number ("4:" marks a phone number rather than a Teams user); null if
    /// it isn't a valid number. The app hands msteams: links to Windows, which opens Teams.
    /// </summary>
    public static string? TeamsCallLink(string? text) => E164(text) is { } e ? $"msteams:/l/call/0/0?users=4:{e}" : null;
}
