namespace NekcaCrm.Core.Security;

/// <summary>
/// Social Security numbers. Screens show them masked (last four only) unless a staff member with the right role
/// asks to reveal one, and every reveal is audited. Test data always uses numbers starting 000, which the SSA never
/// issues, so a test SSN can never be a real person's.
/// </summary>
public static class Ssn
{
    /// <summary>The nine digits, or null when <paramref name="text"/> isn't nine digits (dashes and spaces allowed).</summary>
    public static string? Digits(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var rest = text.Where(c => !char.IsAsciiDigit(c) && c != '-' && c != ' ');
        return digits.Length == 9 && !rest.Any() ? digits : null;
    }

    /// <summary>"***-**-6789" for a valid number; "" for empty or invalid input (never echoes what was typed).</summary>
    public static string Mask(string? text) => Digits(text) is { } d ? $"***-**-{d[5..]}" : "";

    /// <summary>"123-45-6789" for a valid number, otherwise null.</summary>
    public static string? Format(string? text) => Digits(text) is { } d ? $"{d[..3]}-{d[3..5]}-{d[5..]}" : null;

    /// <summary>True for the 000 area numbers used by test data (never issued by the SSA).</summary>
    public static bool IsTestNumber(string? text) => Digits(text) is { } d && d.StartsWith("000", StringComparison.Ordinal);
}
