using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Storage;

/// <summary>
/// Keeps everything in memory, for previews and tests. Applies the same rules the web API will, so screens built on it
/// behave the same against the real database. Holds fake data only.
/// </summary>
public sealed class InMemoryCrmStore(TimeProvider clock) : ICrmStore
{
    private readonly object gate = new();
    private readonly List<StaffGroup> groups = [];
    private readonly List<StaffMember> staff = [];
    private readonly Dictionary<Guid, Contact> contacts = [];
    private readonly List<Activity> activities = [];
    private readonly List<FollowUp> followUps = [];

    public InMemoryCrmStore(TimeProvider clock, TestData.FakeCrmData data) : this(clock)
    {
        groups.AddRange(data.Groups);
        staff.AddRange(data.Staff);
        foreach (var c in data.Contacts) contacts[c.Id] = c;
        activities.AddRange(data.Activities);
        followUps.AddRange(data.FollowUps);
    }

    private DateTimeOffset Now => clock.GetLocalNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    public Task<IReadOnlyList<StaffGroup>> GetGroupsAsync() { lock (gate) return Task.FromResult<IReadOnlyList<StaffGroup>>(groups.ToList()); }
    public Task<IReadOnlyList<StaffMember>> GetStaffAsync() { lock (gate) return Task.FromResult<IReadOnlyList<StaffMember>>(staff.ToList()); }

    public Task<IReadOnlyList<Contact>> SearchContactsAsync(StaffMember me, string? query)
    {
        lock (gate) return Task.FromResult(ContactSearch.Find(contacts.Values, me, query));
    }

    public Task<Contact?> GetContactAsync(StaffMember me, Guid id)
    {
        lock (gate) return Task.FromResult(Visible(me, id));
    }

    public Task<Contact> SaveContactAsync(StaffMember me, Contact contact)
    {
        lock (gate)
        {
            var c = ContactRules.Clean(contact);
            var problems = ContactRules.Problems(c, Today);
            if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));
            var existing = contacts.GetValueOrDefault(c.Id);
            if (existing is not null && !Access.CanSee(me, existing)) throw new CrmException("You can't change this contact.");
            // groups staff add must be their own; groups they can't manage stay as they were
            var added = c.GroupIds.Except(existing?.GroupIds ?? new HashSet<Guid>());
            var removed = (existing?.GroupIds ?? new HashSet<Guid>()).Except(c.GroupIds);
            if (!Access.CanAssignGroups(me, added.Concat(removed))) throw new CrmException("You can only add or remove your own program groups.");
            c = c with { CreatedAt = existing?.CreatedAt ?? Now, UpdatedAt = Now };
            contacts[c.Id] = c;
            return Task.FromResult(c);
        }
    }

    public Task<IReadOnlyList<Activity>> GetTimelineAsync(StaffMember me, Guid contactId)
    {
        lock (gate)
        {
            Require(me, contactId);
            return Task.FromResult(ActivityRules.Timeline(activities, contactId));
        }
    }

    public Task<Activity> LogActivityAsync(StaffMember me, Activity activity)
    {
        lock (gate)
        {
            Require(me, activity.ContactId);
            var a = activity with { Summary = activity.Summary.Trim(), LoggedBy = me.Id, LoggedAt = Now };
            var problems = ActivityRules.Problems(a, Now);
            if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));
            activities.Add(a);
            return Task.FromResult(a);
        }
    }

    public Task<IReadOnlyList<FollowUp>> GetFollowUpsAsync(StaffMember me, Guid contactId)
    {
        lock (gate)
        {
            Require(me, contactId);
            return Task.FromResult<IReadOnlyList<FollowUp>>(followUps.Where(f => f.ContactId == contactId)
                .OrderBy(f => f.IsDone).ThenBy(f => f.Due).ToList());
        }
    }

    public Task<IReadOnlyList<(FollowUp FollowUp, Contact Contact)>> GetMyFollowUpsAsync(StaffMember me)
    {
        lock (gate)
        {
            IReadOnlyList<(FollowUp, Contact)> mine = FollowUpRules.OpenFor(followUps, me.Id)
                .Select(f => (f, Visible(me, f.ContactId)))
                .Where(x => x.Item2 is not null)
                .Select(x => (x.f, x.Item2!)).ToList();
            return Task.FromResult(mine);
        }
    }

    public Task<FollowUp> AddFollowUpAsync(StaffMember me, FollowUp followUp)
    {
        lock (gate)
        {
            Require(me, followUp.ContactId);
            var f = followUp with { Note = followUp.Note.Trim(), CreatedBy = me.Id, CreatedAt = Now, CompletedAt = null, CompletedBy = null };
            var problems = FollowUpRules.Problems(f, Today);
            if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));
            var assignee = staff.FirstOrDefault(s => s.Id == f.AssignedTo) ?? throw new CrmException("That staff member doesn't exist.");
            if (!Access.CanSee(assignee, contacts[f.ContactId])) throw new CrmException($"{assignee.Name} can't see this contact.");
            followUps.Add(f);
            return Task.FromResult(f);
        }
    }

    public Task<FollowUp> CompleteFollowUpAsync(StaffMember me, Guid followUpId)
    {
        lock (gate)
        {
            var i = followUps.FindIndex(f => f.Id == followUpId);
            if (i < 0 || Visible(me, followUps[i].ContactId) is null) throw new CrmException("That follow-up doesn't exist.");
            if (followUps[i].IsDone) return Task.FromResult(followUps[i]);
            followUps[i] = followUps[i] with { CompletedAt = Now, CompletedBy = me.Id };
            return Task.FromResult(followUps[i]);
        }
    }

    private Contact? Visible(StaffMember me, Guid id) =>
        contacts.TryGetValue(id, out var c) && Access.CanSee(me, c) ? c : null;

    private Contact Require(StaffMember me, Guid id) =>
        Visible(me, id) ?? throw new CrmException("That contact doesn't exist or isn't in your programs.");
}
