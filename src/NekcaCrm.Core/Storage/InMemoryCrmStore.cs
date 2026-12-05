using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Storage;

/// <summary>
/// Keeps everything in memory, for previews and tests. Applies the same rules the web API will, so screens built on it
/// behave the same against the real database. Holds fake data only.
/// </summary>
public sealed class InMemoryCrmStore(TimeProvider clock) : ICrmStore, IContactCache
{
    private readonly object gate = new();
    private readonly List<StaffGroup> groups = [];
    private readonly List<StaffMember> staff = [];
    private readonly Dictionary<Guid, Contact> contacts = [];
    private readonly List<Activity> activities = [];
    private readonly List<FollowUp> followUps = [];
    private readonly List<ServiceLocation> locations = [];
    private readonly List<Call> calls = [];
    private BoardSettings board = new();
    private readonly List<ContactGroup> contactGroups = [];
    private readonly HashSet<(Guid Group, Guid Contact)> members = [];

    public InMemoryCrmStore(TimeProvider clock, TestData.FakeCrmData data) : this(clock)
    {
        groups.AddRange(data.Groups);
        staff.AddRange(data.Staff);
        foreach (var c in data.Contacts) contacts[c.Id] = c;
        activities.AddRange(data.Activities);
        followUps.AddRange(data.FollowUps);
        locations.AddRange(data.ServiceLocations);
        calls.AddRange(data.Calls);
        contactGroups.AddRange(data.ContactGroups);
        members.UnionWith(data.ContactGroupMembers);
    }

    private DateTimeOffset Now => clock.GetLocalNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    public Task<IReadOnlyList<StaffGroup>> GetGroupsAsync() { lock (gate) return Task.FromResult<IReadOnlyList<StaffGroup>>(groups.ToList()); }
    public Task<IReadOnlyList<StaffMember>> GetStaffAsync() { lock (gate) return Task.FromResult<IReadOnlyList<StaffMember>>(staff.ToList()); }

    public Task<IReadOnlyList<Contact>> SearchContactsAsync(StaffMember me, string? query, Guid? contactGroupId = null)
    {
        lock (gate)
        {
            var pool = contactGroupId is { } g ? contacts.Values.Where(c => members.Contains((g, c.Id))) : contacts.Values;
            return Task.FromResult(ContactSearch.Find(pool, me, query));
        }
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
            var fromCalls = calls.Where(c => c.ContactId == contactId && CallRules.CanSee(me, c)).Select(AsActivity);
            return Task.FromResult(ActivityRules.Timeline(activities.Concat(fromCalls), contactId));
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

    // --- call log ---

    /// <summary>A call as it shows on the caller's timeline.</summary>
    private Activity AsActivity(Call c) => new()
    {
        Id = c.Id, ContactId = c.ContactId, Type = ActivityType.PhoneCall, Direction = Direction.Inbound,
        OccurredAt = c.ReceivedAt, LoggedAt = c.LoggedAt, LoggedBy = c.AnsweredBy,
        Summary = $"Call #{c.Number} ({groups.FirstOrDefault(g => g.Id == c.DepartmentId)?.Name}): {c.Reason}",
        Details = c.Notes.Count == 0 ? c.Details : string.Join("\n", new[] { c.Details }.Concat(c.Notes.Select(n => n.Text)).Where(t => !string.IsNullOrWhiteSpace(t))),
        Outcome = CallRules.Text(c.Status),
    };

    public Task<IReadOnlyList<ContactGroupView>> GetContactGroupsAsync(StaffMember me)
    {
        lock (gate)
        {
            IReadOnlyList<ContactGroupView> list = contactGroups
                .Select(g => new ContactGroupView(g, members.Count(m => m.Group == g.Id && contacts.TryGetValue(m.Contact, out var c) && Access.CanSee(me, c))))
                .OrderBy(v => v.Group.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ContactGroup> CreateContactGroupAsync(StaffMember me, string name)
    {
        lock (gate)
        {
            var g = new ContactGroup { Name = CheckGroupName(name, null), CreatedBy = me.Id, CreatedAt = Now };
            contactGroups.Add(g);
            return Task.FromResult(g);
        }
    }

    public Task<ContactGroup> RenameContactGroupAsync(StaffMember me, Guid groupId, string name)
    {
        lock (gate)
        {
            var i = RequireOwnGroup(me, groupId);
            contactGroups[i] = contactGroups[i] with { Name = CheckGroupName(name, groupId) };
            return Task.FromResult(contactGroups[i]);
        }
    }

    public Task DeleteContactGroupAsync(StaffMember me, Guid groupId)
    {
        lock (gate)
        {
            contactGroups.RemoveAt(RequireOwnGroup(me, groupId));
            members.RemoveWhere(m => m.Group == groupId);
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlySet<Guid>> GetContactGroupIdsAsync(StaffMember me, Guid contactId)
    {
        lock (gate)
        {
            IReadOnlySet<Guid> ids = Require(me, contactId) is { } c
                ? members.Where(m => m.Contact == c.Id).Select(m => m.Group).ToHashSet() : new HashSet<Guid>();
            return Task.FromResult(ids);
        }
    }

    public Task<int> AddToContactGroupAsync(StaffMember me, Guid groupId, IEnumerable<Guid> contactIds)
    {
        lock (gate)
        {
            if (contactGroups.All(g => g.Id != groupId)) throw new CrmException("That group doesn't exist.");
            var added = 0;
            foreach (var id in contactIds.Distinct())
                if (members.Add((groupId, Require(me, id).Id))) added++;
            return Task.FromResult(added);
        }
    }

    public Task RemoveFromContactGroupAsync(StaffMember me, Guid groupId, Guid contactId)
    {
        lock (gate)
        {
            members.Remove((groupId, Require(me, contactId).Id));
            return Task.CompletedTask;
        }
    }

    private string CheckGroupName(string name, Guid? id)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) throw new CrmException("Give the group a name.");
        if (n.Length > 60) throw new CrmException("Keep the group name to 60 characters or fewer.");
        if (contactGroups.Any(g => g.Id != id && g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            throw new CrmException($"There is already a group called {n}.");
        return n;
    }

    private int RequireOwnGroup(StaffMember me, Guid groupId)
    {
        var i = contactGroups.FindIndex(g => g.Id == groupId);
        if (i < 0) throw new CrmException("That group doesn't exist.");
        if (contactGroups[i].CreatedBy != me.Id && !me.IsAdmin)
            throw new CrmException("Only the person who made this group, or an admin, can rename or delete it.");
        return i;
    }

    public Task<IReadOnlyList<ServiceLocation>> GetServiceLocationsAsync()
    {
        lock (gate) return Task.FromResult<IReadOnlyList<ServiceLocation>>(locations.ToList());
    }

    public Task<ServiceLocation> SaveServiceLocationAsync(StaffMember me, ServiceLocation location)
    {
        lock (gate)
        {
            if (!me.IsAdmin) throw new CrmException("Only admins can change service locations.");
            var l = location with { Name = location.Name.Trim() };
            if (l.Name.Length == 0) throw new CrmException("Enter a name.");
            if (locations.Any(x => x.Id != l.Id && x.Name.Equals(l.Name, StringComparison.OrdinalIgnoreCase)))
                throw new CrmException($"There is already a location called {l.Name}.");
            var i = locations.FindIndex(x => x.Id == l.Id);
            if (i < 0) locations.Add(l); else locations[i] = l;
            return Task.FromResult(l);
        }
    }

    public Task<bool> RemoveServiceLocationAsync(StaffMember me, Guid locationId)
    {
        lock (gate)
        {
            if (!me.IsAdmin) throw new CrmException("Only admins can change service locations.");
            var i = locations.FindIndex(x => x.Id == locationId);
            if (i < 0) throw new CrmException("That location doesn't exist.");
            if (calls.Any(c => c.ServiceLocationId == locationId))
            {
                locations[i] = locations[i] with { Retired = true };
                return Task.FromResult(false);
            }
            locations.RemoveAt(i);
            return Task.FromResult(true);
        }
    }

    public Task<StaffGroup> SaveGroupAsync(StaffMember me, StaffGroup group)
    {
        lock (gate)
        {
            if (!me.IsAdmin) throw new CrmException("Only admins can change departments.");
            var g = group with { Name = group.Name.Trim() };
            if (g.Name.Length == 0) throw new CrmException("Enter a name.");
            if (g.Name.Length > 40) throw new CrmException("Keep the name to 40 characters or fewer.");
            if (groups.Any(x => x.Id != g.Id && x.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase)))
                throw new CrmException($"There is already a department called {g.Name}.");
            var i = groups.FindIndex(x => x.Id == g.Id);
            if (i < 0) groups.Add(g); else groups[i] = g;
            return Task.FromResult(g);
        }
    }

    public Task<bool> RemoveGroupAsync(StaffMember me, Guid groupId)
    {
        lock (gate)
        {
            if (!me.IsAdmin) throw new CrmException("Only admins can change departments.");
            var i = groups.FindIndex(x => x.Id == groupId);
            if (i < 0) throw new CrmException("That department doesn't exist.");
            var used = calls.Any(c => c.DepartmentId == groupId) || contacts.Values.Any(c => c.GroupIds.Contains(groupId))
                || staff.Any(s => s.GroupIds.Contains(groupId));
            if (used)
            {
                groups[i] = groups[i] with { Retired = true };
                return Task.FromResult(false);
            }
            groups.RemoveAt(i);
            return Task.FromResult(true);
        }
    }

    public Task<BoardSettings> GetBoardSettingsAsync() { lock (gate) return Task.FromResult(board); }

    public Task<BoardSettings> SaveBoardSettingsAsync(StaffMember me, BoardSettings settings)
    {
        lock (gate)
        {
            if (!me.IsAdmin) throw new CrmException("Only admins can change the call board.");
            var problems = CallRules.Problems(settings).ToList();
            if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));
            board = settings;
            return Task.FromResult(board);
        }
    }

    public Task<IReadOnlyList<Contact>> FindCallersAsync(StaffMember me, string phoneTyped)
    {
        lock (gate)
        {
            var digits = new string((phoneTyped ?? "").Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 11 && digits[0] == '1') digits = digits[1..];
            if (digits.Length < 3) return Task.FromResult<IReadOnlyList<Contact>>([]);
            var found = contacts.Values
                .Where(c => c.Phone is { } p && (digits.Length == 10 ? p == digits : p.Contains(digits, StringComparison.Ordinal)))
                .Where(c => digits.Length == 10 || Access.CanSee(me, c))
                .OrderBy(c => c.Phone!.StartsWith(digits, StringComparison.Ordinal) ? 0 : 1).ThenBy(c => c.DisplayName)
                .Take(8).ToList();
            return Task.FromResult<IReadOnlyList<Contact>>(found);
        }
    }

    public Task<CallView> LogCallAsync(StaffMember me, CallEntry entry)
    {
        lock (gate)
        {
            var problems = CallRules.Problems(entry, Now).ToList();
            if (entry.DepartmentId != Guid.Empty && groups.FirstOrDefault(g => g.Id == entry.DepartmentId) is not { Retired: false })
                problems.Add("That department doesn't exist or has been removed.");
            if (entry.ServiceLocationId is { } loc && locations.FirstOrDefault(l => l.Id == loc) is not { Retired: false })
                problems.Add("That service location doesn't exist or has been removed.");
            if (entry.Status == CallStatus.InProgress && !board.UseInProgress) problems.Add("The In progress lane is turned off.");
            if (entry.RequestedStaffIds.Any(r => staff.All(s => s.Id != r))) problems.Add("That staff member doesn't exist.");
            if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));

            var phone = Phone.Normalize(entry.Phone);
            Contact? caller = entry.ContactId is { } id ? contacts.GetValueOrDefault(id)
                : phone is null ? null : contacts.Values.FirstOrDefault(c => c.Phone == phone);
            if (entry.ContactId is not null && caller is null) throw new CrmException("That caller doesn't exist.");
            if (caller is null)
            {
                var (first, last) = CallRules.SplitName(entry.CallerName);
                caller = new Contact
                {
                    Kind = ContactKind.Client, FirstName = first, LastName = last, Phone = phone,
                    Address = new Address(Town: entry.Town.Trim()), GroupIds = new HashSet<Guid> { entry.DepartmentId },
                    CreatedAt = Now, UpdatedAt = Now,
                };
            }
            else if (!caller.GroupIds.Contains(entry.DepartmentId))
            {
                // the department the call is for must be able to open the caller
                caller = caller with { GroupIds = caller.GroupIds.Append(entry.DepartmentId).ToHashSet(), UpdatedAt = Now };
            }
            if (caller.Address.Town.Length == 0 && entry.Town.Trim().Length > 0)
                caller = caller with { Address = caller.Address with { Town = entry.Town.Trim() } };
            contacts[caller.Id] = caller;

            var closed = entry.Status == CallStatus.ClosedFirstContact;
            var call = new Call
            {
                Number = calls.Count == 0 ? 1001 : calls.Max(c => c.Number) + 1,
                ContactId = caller.Id, DepartmentId = entry.DepartmentId, AnsweredBy = me.Id,
                ReceivedAt = entry.ReceivedAt ?? Now, Reason = entry.Reason.Trim(),
                Details = string.IsNullOrWhiteSpace(entry.Details) ? null : entry.Details.Trim(),
                RequestedStaffIds = entry.RequestedStaffIds.Distinct().ToList(), Status = entry.Status, ServiceLocationId = entry.ServiceLocationId,
                HighImportance = entry.HighImportance, FromVoicemail = entry.FromVoicemail,
                LoggedAt = Now, UpdatedAt = Now, ClosedAt = closed ? Now : null, ClosedBy = closed ? me.Id : null,
            };
            calls.Add(call);
            return Task.FromResult(new CallView(call, caller));
        }
    }

    public Task UndoLogCallAsync(StaffMember me, Guid callId)
    {
        lock (gate)
        {
            var c = calls.FirstOrDefault(x => x.Id == callId) ?? throw new CrmException("That call doesn't exist.");
            if (c.AnsweredBy != me.Id || Now - c.LoggedAt > TimeSpan.FromMinutes(2) || c.Notes.Count > 0)
                throw new CrmException("It's too late to undo this call; add a note to it instead.");
            calls.Remove(c);
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<CallView>> GetBoardAsync(StaffMember me, CallFilter filter)
    {
        lock (gate)
        {
            IReadOnlyList<CallView> list = calls.Where(c => CallRules.CanSee(me, c))
                .Select(c => new CallView(c, contacts[c.ContactId]))
                .Where(v => CallRules.Matches(v, filter, me, Now)).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<CallView?> GetCallAsync(StaffMember me, Guid callId)
    {
        lock (gate)
        {
            var c = calls.FirstOrDefault(x => x.Id == callId);
            return Task.FromResult(c is not null && CallRules.CanSee(me, c) ? new CallView(c, contacts[c.ContactId]) : null);
        }
    }

    public Task<CallView> MoveCallAsync(StaffMember me, Guid callId, CallStatus status, string? note = null)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            if (status == CallStatus.InProgress && !board.UseInProgress) throw new CrmException("The In progress lane is turned off.");
            if (status == CallStatus.ClosedFollowUp && c.Notes.Count == 0 && string.IsNullOrWhiteSpace(note))
                throw new CrmException("Add a follow-up note saying what was done before closing the call.");
            if (!string.IsNullOrWhiteSpace(note)) c = c with { Notes = c.Notes.Append(new CallNote(Guid.NewGuid(), me.Id, Now, note.Trim())).ToList() };
            var closing = status is CallStatus.ClosedFirstContact or CallStatus.ClosedFollowUp;
            c = c with
            {
                Status = status, UpdatedAt = Now,
                ClosedAt = closing ? (c.IsClosed ? c.ClosedAt : Now) : null,
                ClosedBy = closing ? (c.IsClosed ? c.ClosedBy : me.Id) : null,
            };
            calls[i] = c;
            return Task.FromResult(new CallView(c, contacts[c.ContactId]));
        }
    }

    public Task<CallView> AddCallNoteAsync(StaffMember me, Guid callId, string text)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            if (string.IsNullOrWhiteSpace(text)) throw new CrmException("Write the note first.");
            c = c with { Notes = c.Notes.Append(new CallNote(Guid.NewGuid(), me.Id, Now, text.Trim())).ToList(), UpdatedAt = Now };
            // a note on a waiting call means someone has picked it up
            if (c.Status == CallStatus.AttentionNeeded && board.UseInProgress) c = c with { Status = CallStatus.InProgress };
            calls[i] = c;
            return Task.FromResult(new CallView(c, contacts[c.ContactId]));
        }
    }

    public Task<CallView> UpdateCallAsync(StaffMember me, Guid callId, IReadOnlyList<Guid> requestedStaffIds, bool highImportance, bool fromVoicemail, Guid? serviceLocationId)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            if (requestedStaffIds.Any(r => staff.All(s => s.Id != r))) throw new CrmException("That staff member doesn't exist.");
            c = c with
            {
                RequestedStaffIds = requestedStaffIds.Distinct().ToList(), HighImportance = highImportance, FromVoicemail = fromVoicemail,
                ServiceLocationId = serviceLocationId, UpdatedAt = Now,
            };
            calls[i] = c;
            return Task.FromResult(new CallView(c, contacts[c.ContactId]));
        }
    }

    public Task<CallView> SetAppointmentAsync(StaffMember me, Guid callId, Appointment? appointment)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            if (appointment is { Minutes: <= 0 }) throw new CrmException("An appointment needs a length.");
            c = c with { Appointment = appointment, UpdatedAt = Now };
            calls[i] = c;
            return Task.FromResult(new CallView(c, contacts[c.ContactId]));
        }
    }

    public Task<CallView> SetReminderAsync(StaffMember me, Guid callId, Reminder? reminder)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            var others = c.Reminders.Where(r => !r.IsFor(me));
            c = c with { Reminders = reminder is null ? others.ToList() : [.. others, reminder with { For = me.Name }], UpdatedAt = Now };
            calls[i] = c;
            return Task.FromResult(new CallView(c, contacts[c.ContactId]));
        }
    }

    public Task<IReadOnlyList<Call>> GetCallsForContactAsync(StaffMember me, Guid contactId)
    {
        lock (gate)
        {
            IReadOnlyList<Call> list = calls.Where(c => c.ContactId == contactId && CallRules.CanSee(me, c))
                .OrderByDescending(c => c.ReceivedAt).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(StaffMember me, Contact draft)
    {
        lock (gate)
            return Task.FromResult(Contacts.ContactMatching.Rank(ContactRules.Clean(draft), contacts.Values.Where(c => Access.CanSee(me, c))));
    }

    public Task<CallView> LinkCallerAsync(StaffMember me, Guid callId, Guid? contactId)
    {
        lock (gate)
        {
            var (i, c) = RequireCall(me, callId);
            if (contactId is not { } id) throw new CrmException("A call here always has a caller; link it to another contact instead.");
            var caller = Require(me, id);
            c = c with { ContactId = caller.Id, UpdatedAt = Now };
            calls[i] = c;
            return Task.FromResult(new CallView(c, caller));
        }
    }

    /// <summary>Keeps a copy of a contact that lives elsewhere (the shared contacts table), so its timeline and follow-ups work here.</summary>
    public void Remember(Contact contact)
    {
        lock (gate) contacts[contact.Id] = contact;
    }

    private (int Index, Call Call) RequireCall(StaffMember me, Guid id)
    {
        var i = calls.FindIndex(c => c.Id == id);
        if (i < 0 || !CallRules.CanSee(me, calls[i])) throw new CrmException("That call doesn't exist or isn't in your departments.");
        return (i, calls[i]);
    }

    private Contact? Visible(StaffMember me, Guid id) =>
        contacts.TryGetValue(id, out var c) && Access.CanSee(me, c) ? c : null;

    private Contact Require(StaffMember me, Guid id) =>
        Visible(me, id) ?? throw new CrmException("That contact doesn't exist or isn't in your programs.");
}
