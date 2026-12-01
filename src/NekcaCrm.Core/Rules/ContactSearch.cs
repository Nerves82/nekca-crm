using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Rules;

/// <summary>
/// Finds contacts by name, organization, phone, email, town, or the last four digits of the SSN. Every word typed must
/// match something, so "smith barton" finds the Smiths in Barton.
/// </summary>
public static class ContactSearch
{
    public static bool Matches(Contact c, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var phone = Phone.Normalize(query);
        if (phone is not null) return c.Phone == phone;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(w => WordMatches(c, w));
    }

    private static bool WordMatches(Contact c, string w)
    {
        if (w.All(char.IsAsciiDigit))
        {
            if (w.Length == 4 && c.Ssn is { Length: 9 } s && s.EndsWith(w, StringComparison.Ordinal)) return true;
            return (c.Phone?.Contains(w, StringComparison.Ordinal) ?? false) || c.Address.Zip.StartsWith(w, StringComparison.Ordinal);
        }
        return Has(c.FirstName, w) || Has(c.LastName, w) || Has(c.Organization, w) || Has(c.Email, w) || Has(c.Address.Town, w)
            || Has(c.Address.Street, w);
    }

    private static bool Has(string? field, string w) => field?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false;

    /// <summary>Matching contacts the staff member may see, sorted by name.</summary>
    public static IReadOnlyList<Contact> Find(IEnumerable<Contact> all, StaffMember staff, string? query) =>
        all.Where(c => Access.CanSee(staff, c) && Matches(c, query))
            .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
}
