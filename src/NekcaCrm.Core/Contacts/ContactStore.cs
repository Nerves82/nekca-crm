using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.Contacts;

/// <summary>
/// The shared contacts table (crm.Client in the agency's Azure SQL database, the same rows Fuel Intake's clients are).
/// It holds name, organization, kind, phone, email, address and the programs (staff groups) a contact is with; it never
/// holds or returns SSNs or dates of birth: those stay with the program that needs them (Fuel Intake). Every failure is
/// a <see cref="CrmException"/> with a plain message.
/// </summary>
public interface IContactStore
{
    /// <summary>
    /// Contacts matching the words typed (each word must match a name, organization, email, town, street or phone
    /// digits; a whole phone number matches that number), sorted by name. No words: the most recently changed.
    /// </summary>
    Task<IReadOnlyList<Contact>> SearchAsync(string? query, int max = 200, CancellationToken ct = default);
    /// <summary>The contacts with these ids that still exist (deleted ones are left out).</summary>
    Task<IReadOnlyList<Contact>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
    /// <summary>Contacts whose phone has these digits in it (3 or more), best first.</summary>
    Task<IReadOnlyList<Contact>> FindByPhoneAsync(string digits, int max = 8, CancellationToken ct = default);
    /// <summary>Contacts that may be the same as <paramref name="draft"/>: same phone number, or same last name (or organization).</summary>
    Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(Contact draft, CancellationToken ct = default);
    /// <summary>Adds or updates (by id) and returns the stored copy. SSN and date of birth are never saved here.</summary>
    Task<Contact> SaveAsync(Contact contact, string byName, CancellationToken ct = default);
    /// <summary>The client's program applications (Fuel Intake's cases), most recently changed first. Read only.</summary>
    Task<IReadOnlyList<ProgramApplication>> GetApplicationsAsync(Guid contactId, CancellationToken ct = default);
}

/// <summary>
/// A program's application for a client, as the program's own app keeps it (Fuel Intake: crm.ProgramCase). The CRM
/// only shows it; the program's app owns it.
/// </summary>
/// <param name="Program">"CrisisFuel" for Fuel Intake.</param>
/// <param name="Status">The application's status as the program's app shows it ("Approved", "Denied", ...); null when none set.</param>
/// <param name="Started">False while it's been opened but nothing saved yet.</param>
public sealed record ProgramApplication(Guid Id, string Program, string? Status, string? CaseNumber, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool Started)
{
    public string ProgramName => Program == FuelIntakeLink.Program ? "Crisis Fuel" : Program;
}

/// <summary>How the CRM opens a client's application in Fuel Intake (Fuel Intake registers this link on each computer).</summary>
public static class FuelIntakeLink
{
    public const string Scheme = "nekca-fuel-intake";
    public const string Program = "CrisisFuel";
    /// <summary>Opens the client's Crisis Fuel application in Fuel Intake, or starts one filled in from the contact.</summary>
    public static string For(Guid contactId) => $"{Scheme}://client/{contactId:D}";
}

/// <summary>How the duplicate check decides that two contacts may be the same person.</summary>
public static class ContactMatching
{
    /// <summary>Same phone number and the same last name (or, with no last name, the same organization).</summary>
    public static bool LikelySame(Contact a, Contact b) =>
        a.Id != b.Id && SamePhone(a, b) && SameName(a, b);

    /// <summary>Same phone or same name: worth asking "is this them?".</summary>
    public static bool Possible(Contact draft, Contact other) =>
        draft.Id != other.Id && (SamePhone(draft, other) || SameName(draft, other));

    /// <summary>The possible matches: likely ones first, then same phone, then same first name too, then by name.</summary>
    public static IReadOnlyList<Contact> Rank(Contact draft, IEnumerable<Contact> candidates, int max = 8) =>
        candidates.Where(c => Possible(draft, c))
            .OrderBy(c => LikelySame(draft, c) ? 0 : SamePhone(draft, c) ? 1 : 2)
            .ThenBy(c => SameFirst(draft, c) ? 0 : 1)
            .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).Take(max).ToList();

    /// <summary>The typed first name starts theirs ("Sam" for Samantha); nothing typed counts as no.</summary>
    private static bool SameFirst(Contact draft, Contact c) =>
        draft.FirstName.Trim() is { Length: > 0 } f && c.FirstName.Trim().StartsWith(f, StringComparison.OrdinalIgnoreCase);

    public static bool SamePhone(Contact a, Contact b) => Phone.Normalize(a.Phone) is { } p && p == Phone.Normalize(b.Phone);

    public static bool SameName(Contact a, Contact b)
    {
        var (la, lb) = (a.LastName.Trim(), b.LastName.Trim());
        if (la.Length > 0 || lb.Length > 0) return string.Equals(la, lb, StringComparison.OrdinalIgnoreCase);
        var (oa, ob) = ((a.Organization ?? "").Trim(), (b.Organization ?? "").Trim());
        return oa.Length > 0 && string.Equals(oa, ob, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The caller being typed into "Log a call", as a draft for the duplicate check (Steve, Dec 2026: a new call should
    /// offer the contacts that already exist). Null until there's a whole phone number or a last name of 2+ letters.
    /// </summary>
    public static Contact? CallerDraft(string? phoneTyped, string? nameTyped)
    {
        var (first, last) = CallRules.SplitName(nameTyped ?? "");
        var phone = Phone.Normalize(phoneTyped);
        if (last.Trim().Length < 2 && phone is null) return null;
        return new Contact { FirstName = first.Trim(), LastName = last.Trim(), Phone = phone };
    }

    /// <summary>What the shared table keeps of a contact: no SSN, no date of birth.</summary>
    public static Contact Shareable(Contact c) => ContactRules.Clean(c) with { Ssn = null, DateOfBirth = null };
}

/// <summary>Contacts in memory (the preview and tests): nothing is saved.</summary>
public sealed class InMemoryContactStore(TimeProvider? clock = null) : IContactStore
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Contact> rows = [];
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>Tests: make every call fail, as if the database couldn't be reached.</summary>
    public string? FailWith { get; set; }
    /// <summary>How long each call takes (the preview mimics Azure SQL; tests use none).</summary>
    public TimeSpan Delay { get; set; }
    /// <summary>Who saved each contact last (tests).</summary>
    public Dictionary<Guid, string> SavedBy { get; } = [];

    private async Task Ready(CancellationToken ct)
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (FailWith is { } f) throw new CrmException(f);
    }

    public async Task<IReadOnlyList<Contact>> SearchAsync(string? query, int max = 200, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(query)) return rows.Values.OrderByDescending(c => c.UpdatedAt).Take(max).ToList();
            return rows.Values.Where(c => ContactSearch.Matches(c, query))
                .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
        }
    }

    public async Task<IReadOnlyList<Contact>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate) return ids.Distinct().Select(rows.GetValueOrDefault).OfType<Contact>().ToList();
    }

    public async Task<IReadOnlyList<Contact>> FindByPhoneAsync(string digits, int max = 8, CancellationToken ct = default)
    {
        await Ready(ct);
        var d = new string((digits ?? "").Where(char.IsAsciiDigit).ToArray());
        if (d.Length < 3) return [];
        lock (gate)
            return rows.Values.Where(c => c.Phone?.Contains(d, StringComparison.Ordinal) ?? false)
                .OrderBy(c => c.Phone!.StartsWith(d, StringComparison.Ordinal) ? 0 : 1).ThenBy(c => c.DisplayName).Take(max).ToList();
    }

    public async Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(Contact draft, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate) return ContactMatching.Rank(ContactRules.Clean(draft), rows.Values);
    }

    public async Task<Contact> SaveAsync(Contact contact, string byName, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var c = ContactMatching.Shareable(contact);
            c = c with { CreatedAt = rows.TryGetValue(c.Id, out var old) ? old.CreatedAt : now, UpdatedAt = now };
            rows[c.Id] = c;
            SavedBy[c.Id] = byName;
            return c;
        }
    }

    /// <summary>Tests and the preview: the applications each client has.</summary>
    public Dictionary<Guid, List<ProgramApplication>> Applications { get; } = [];

    public async Task<IReadOnlyList<ProgramApplication>> GetApplicationsAsync(Guid contactId, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate) return Applications.TryGetValue(contactId, out var a) ? a.OrderByDescending(x => x.UpdatedAt).ToList() : [];
    }

    /// <summary>Tests and the preview: a contact that's already in the table (as Fuel Intake would have saved it).</summary>
    public void Add(Contact c) { lock (gate) rows[c.Id] = ContactMatching.Shareable(c); }
}
