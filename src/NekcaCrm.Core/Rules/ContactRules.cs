using System.Net.Mail;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Security;

namespace NekcaCrm.Core.Rules;

public static class ContactRules
{
    /// <summary>What must be fixed before the contact can be saved; empty when it's fine.</summary>
    public static IReadOnlyList<string> Problems(Contact c, DateOnly today)
    {
        var p = new List<string>();
        if (c.DisplayName.Length == 0) p.Add("Enter a name or an organization.");
        if (c.Kind == ContactKind.Client && (c.FirstName.Trim().Length == 0 || c.LastName.Trim().Length == 0))
            p.Add("A client needs a first and last name.");
        if (!string.IsNullOrWhiteSpace(c.Phone) && Phone.Normalize(c.Phone) is null) p.Add("Phone must be a 10-digit US number.");
        if (!string.IsNullOrWhiteSpace(c.Email) && !IsEmail(c.Email)) p.Add("Email doesn't look right.");
        if (!string.IsNullOrWhiteSpace(c.Ssn) && Ssn.Digits(c.Ssn) is null) p.Add("SSN must be 9 digits.");
        if (c.DateOfBirth is { } dob && (dob > today || dob < today.AddYears(-120))) p.Add("Date of birth isn't possible.");
        if (c.GroupIds.Count == 0) p.Add("Choose at least one program group that can see this contact.");
        return p;
    }

    /// <summary>The contact as it should be stored: trimmed names, ten-digit phone, nine-digit SSN.</summary>
    public static Contact Clean(Contact c) => c with
    {
        FirstName = c.FirstName.Trim(),
        LastName = c.LastName.Trim(),
        Organization = string.IsNullOrWhiteSpace(c.Organization) ? null : c.Organization.Trim(),
        Phone = Phone.Normalize(c.Phone) ?? (string.IsNullOrWhiteSpace(c.Phone) ? null : c.Phone.Trim()),
        Email = string.IsNullOrWhiteSpace(c.Email) ? null : c.Email.Trim(),
        Ssn = Ssn.Digits(c.Ssn) ?? (string.IsNullOrWhiteSpace(c.Ssn) ? null : c.Ssn.Trim()),
    };

    private static bool IsEmail(string text) =>
        MailAddress.TryCreate(text.Trim(), out var a) && a.Address == text.Trim() && a.Host.Contains('.');
}
