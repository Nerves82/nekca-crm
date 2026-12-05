using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.Contacts;

/// <summary>One past caller found in the call log: their calls, and the saved contact they'll go on.</summary>
/// <param name="Draft">The contact that would be made (name from their most recent call; programs from their calls' departments).</param>
/// <param name="Existing">A saved contact with the same phone and name: their calls go on it and no new one is made.</param>
public sealed record PastCaller(Contact Draft, Contact? Existing, IReadOnlyList<Guid> CallIds);

/// <summary>What "Make contacts from past callers" found (a dry run) or did.</summary>
/// <param name="CallersLeft">Callers past the limit, newest first: the next run picks them up.</param>
public sealed record CallerContactsPlan(int Calls, int AlreadyOnAContact, int NoPhone, int NoName, int NoDepartment, IReadOnlyList<PastCaller> Callers,
    int CallersLeft = 0)
{
    public int NewContacts => Callers.Count(c => c.Existing is null);
    public int ExistingContacts => Callers.Count(c => c.Existing is not null);
    public int CallsToLink => Callers.Sum(c => c.CallIds.Count);
}

/// <summary>What a run did.</summary>
/// <param name="Stopped">Cancel was pressed: what is listed was done, the rest wasn't (run again to carry on).</param>
/// <summary>Where a dry run or run is up to, for the progress bar. Total 0: still reading the call log (no count yet).</summary>
public sealed record CallerContactsProgress(string Step, int Done, int Total)
{
    public int Percent => Total <= 0 ? 0 : Math.Clamp(Done * 100 / Total, 0, 100);
}

public sealed record CallerContactsReport(int ContactsMade, int CallsLinked, IReadOnlyList<string> Problems, bool Stopped = false);

/// <summary>
/// Settings > "Make contacts from past callers" (Steve, Dec 2026: "scan and generate contacts from the call list ... to
/// generate historical contacts"). Each caller in the call log not yet on a saved contact is grouped by phone number and
/// last name; a saved contact with the same phone and name gets their calls, otherwise a contact is made. Calls are
/// linked the same way as "Save caller as contact" (the call extras database), so the phone log itself never changes.
/// Calls with no phone number or no name are left alone. Running it again only picks up callers it hasn't done.
/// </summary>
public static class CallerContacts
{
    /// <summary>Every call, however old (the board's closed-calls window doesn't apply).</summary>
    public static readonly CallFilter AllCalls = new() { ClosedDays = 365 * 100 };

    private static readonly string[] OrganizationWords =
        ["co", "co.", "inc", "inc.", "llc", "corp", "company", "oil", "fuel", "fuels", "propane", "electric", "power", "gas",
         "agency", "department", "dept", "office", "housing", "authority", "bank", "school", "church", "services", "hospital", "clinic"];

    /// <summary>"Pretend Fuel Co." is an organization, "Robin Testcaller" a person.</summary>
    public static bool LooksLikeOrganization(string name) =>
        name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Any(w => OrganizationWords.Contains(w.ToLowerInvariant()));

    /// <summary>The contact a caller's typed name, phone and town make (null: no usable name).</summary>
    public static Contact? DraftFor(string callerName, string? phone, string? town, IEnumerable<Guid> departments)
    {
        var name = string.Join(' ', (callerName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) return null;
        var groups = departments.Where(d => d != Guid.Empty).ToHashSet();
        var address = new Address(Town: (town ?? "").Trim());
        if (LooksLikeOrganization(name))
            return new Contact { Kind = ContactKind.Other, Organization = name, Phone = phone, Address = address, GroupIds = groups };
        var (first, last) = CallRules.SplitName(name);
        // a client needs a first and last name; a single name is kept as "Other" so nobody's lost
        return new Contact { Kind = first.Length > 0 ? ContactKind.Client : ContactKind.Other, FirstName = first, LastName = last,
                             Phone = phone, Address = address, GroupIds = groups };
    }

    /// <summary>The caller's name as it was typed on the call ("Pretend Fuel Co.", "Robin Testcaller").</summary>
    private static string TypedName(Contact caller) =>
        caller.Organization is { Length: > 0 } org && caller.LastName.Trim().Length == 0 ? org.Trim()
            : $"{caller.FirstName.Trim()} {caller.LastName.Trim()}".Trim();

    /// <summary>Reads every call and works out what a run would do. Nothing is saved.</summary>
    /// <summary>The number of callers a run looks at unless the admin types another: a few minutes' work on a big call log.</summary>
    public const int DefaultLimit = 200;

    /// <param name="limit">At most this many callers (newest calls first); the rest are counted in CallersLeft for the
    /// next run. Callers already done drop out, so each run carries on where the last one stopped. 0 or less: all.</param>
    public static async Task<CallerContactsPlan> PlanAsync(ICrmStore store, StaffMember me, IProgress<CallerContactsProgress>? progress = null, CancellationToken ct = default,
        int limit = 0)
    {
        if (!me.IsAdmin) throw new CrmException("Only an admin can make contacts from past callers.");
        progress?.Report(new("Reading the call log", 0, 0));
        var calls = await store.GetBoardAsync(me, AllCalls);
        int linked = 0, noPhone = 0, noName = 0, noDept = 0;
        var groups = new Dictionary<string, List<CallView>>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in calls)
        {
            if (v.CallerSaved) { linked++; continue; }
            var phone = Phone.Normalize(v.Caller.Phone);
            if (phone is null) { noPhone++; continue; }
            var name = TypedName(v.Caller);
            if (name.Length == 0) { noName++; continue; }
            var draft = DraftFor(name, phone, null, [])!;
            var key = phone + "|" + (draft.Kind == ContactKind.Other && draft.Organization is { } org ? org : draft.LastName).ToLowerInvariant();
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(v);
        }

        // drafts first (no database work), newest caller first, so a limit takes the most recent callers
        var drafts = new List<(Contact Draft, List<CallView> Calls)>();
        foreach (var list in groups.Values)
        {
            var latest = list.OrderByDescending(v => v.Call.ReceivedAt).First();
            var draft = DraftFor(TypedName(latest.Caller), Phone.Normalize(latest.Caller.Phone), latest.Caller.Address.Town,
                list.Select(v => v.Call.DepartmentId))!;
            if (draft.GroupIds.Count == 0) { noDept += list.Count; continue; }
            drafts.Add((draft, list));
        }
        drafts = drafts.OrderByDescending(d => d.Calls.Max(v => v.Call.ReceivedAt)).ToList();
        var take = limit > 0 ? Math.Min(limit, drafts.Count) : drafts.Count;

        var callers = new List<PastCaller>();
        var n = 0;
        foreach (var (draft, list) in drafts.Take(take))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Checking callers against saved contacts", n++, take));
            var existing = (await store.FindPossibleMatchesAsync(me, draft)).FirstOrDefault(c => ContactMatching.LikelySame(draft, c));
            callers.Add(new PastCaller(draft, existing, list.OrderBy(v => v.Call.ReceivedAt).Select(v => v.Call.Id).ToList()));
        }
        progress?.Report(new("Checking callers against saved contacts", take, take));
        return new CallerContactsPlan(calls.Count, linked, noPhone, noName, noDept,
            callers.OrderBy(c => c.Existing is not null).ThenBy(c => c.Draft.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            drafts.Count - take);
    }

    /// <summary>
    /// Makes the contacts in <paramref name="plan"/> and puts each caller's calls on their contact. A caller that fails is
    /// listed and skipped; the rest carry on. Safe to run again.
    /// </summary>
    public static async Task<CallerContactsReport> RunAsync(ICrmStore store, StaffMember me, CallerContactsPlan plan,
        IProgress<CallerContactsProgress>? progress = null, CancellationToken ct = default)
    {
        if (!me.IsAdmin) throw new CrmException("Only an admin can make contacts from past callers.");
        int made = 0, linked = 0, n = 0;
        var problems = new List<string>();
        foreach (var caller in plan.Callers)
        {
            if (ct.IsCancellationRequested) return new CallerContactsReport(made, linked, problems, Stopped: true);
            progress?.Report(new("Making contacts", n++, plan.Callers.Count));
            try
            {
                // checked again now: someone may have saved them since the dry run
                var contact = caller.Existing
                    ?? (await store.FindPossibleMatchesAsync(me, caller.Draft)).FirstOrDefault(c => ContactMatching.LikelySame(caller.Draft, c));
                if (contact is null)
                {
                    contact = await store.SaveContactAsync(me, caller.Draft);
                    made++;
                }
                foreach (var id in caller.CallIds)
                {
                    var v = await store.GetCallAsync(me, id);
                    if (v is null || v.CallerSaved) continue;
                    await store.LinkCallerAsync(me, id, contact.Id);
                    linked++;
                }
            }
            catch (CrmException ex)
            {
                // names stay on screen only (never written to a log)
                problems.Add($"{caller.Draft.DisplayName}: {ex.Message}");
            }
        }
        progress?.Report(new("Making contacts", plan.Callers.Count, plan.Callers.Count));
        return new CallerContactsReport(made, linked, problems);
    }
}
