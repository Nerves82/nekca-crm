using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.Lists;

/// <summary>
/// The call log on a Microsoft List (the trial): the List is the only copy of the calls, so the board, the logger and the
/// call panel read and write List rows, and anything changed in Lists shows here on the next refresh. Everything else
/// (contacts, follow-ups, contact groups, board settings) comes from <paramref name="inner"/>.
/// Callers are the List's "Name of Caller" / "Caller Phone Number" / "Town of Caller"; a caller whose number matches a
/// saved contact is shown as that contact.
/// </summary>
/// <param name="prefs">This computer's settings, where reminders are kept when there's no call extras database. Without
/// either (tests), reminders go in the List's "Additional Follow Up" when that column can hold them.</param>
/// <param name="extras">The call extras database (Azure SQL): later notes, the appointment and reminders go there, keyed
/// by the phone log row, since the phone log's columns can't be changed.</param>
/// <param name="contacts">The shared contacts table (same database): contacts are saved there instead of <paramref name="inner"/>,
/// and a call's caller is the contact the call was linked to ("Save caller as contact"), not a phone number match.</param>
public sealed class ListCallStore(ICrmStore inner, IListClient list, CallListSettings settings, TimeProvider clock, ICallListSettingsStore? prefs = null,
    ICallExtrasStore? extras = null, IContactStore? contacts = null)
    : ICrmStore, ISignedInStore, IListStatuses
{
    /// <summary>How old the copy of the List may be before the board fetches changes again.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(10);
    /// <summary>How old the List's columns (their choices) and site people may be before they're read again.</summary>
    public static readonly TimeSpan ChoicesRefreshAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<int, ListItem> items = [];
    private readonly Dictionary<int, DateTimeOffset> loggedHere = [];
    private CallListMap? map;
    /// <summary>What <see cref="map"/> was built from; a re-read that finds the same columns and people keeps the map.</summary>
    private string mapInputs = "";
    /// <summary>
    /// Each row as a call, read once: a long phone log has thousands of rows, and turning them all into calls on every
    /// refresh froze the screen. A row is read again only when it changes (a new <see cref="ListItem"/>) or the map does.
    /// </summary>
    private readonly Dictionary<int, (ListItem Item, CallListMap Map, CallView View)> reads = [];
    private DateTimeOffset mapAt = DateTimeOffset.MinValue;
    private (string Name, string? Email) whoAmI;
    private DateTimeOffset lastSync = DateTimeOffset.MinValue;

    public string? Problem { get; private set; }
    /// <summary>Why the call extras database can't be used right now (null: fine, or there isn't one).</summary>
    public string? ExtrasProblem { get; private set; }
    public bool UsesExtras => extras is not null;
    /// <summary>Contacts are in the shared contacts table, which never holds SSNs or dates of birth.</summary>
    public bool ContactsHoldPrivateDetails => contacts is null && inner.ContactsHoldPrivateDetails;
    public bool HasProgramApplications => contacts is not null;

    public async Task<IReadOnlyList<ProgramApplication>> GetApplicationsAsync(StaffMember me, Guid contactId)
    {
        if (contacts is null) return [];
        if (await FindContactAsync(me, contactId) is null) throw new CrmException("That contact doesn't exist, or you can't see it.");
        return await contacts.GetApplicationsAsync(contactId);
    }
    public string Source => $"Microsoft List: {settings.ListName}";
    public DateTimeOffset? LastSynced => lastSync == DateTimeOffset.MinValue ? null : lastSync;
    public bool Syncing { get; private set; }

    public Task RefreshAsync() => Locked(async () =>
    {
        mapAt = DateTimeOffset.MinValue; // choices and people too
        await SyncAsync(force: true);
        return true;
    });
    private DateTimeOffset Now => clock.GetLocalNow();

    // ---------- connecting and refreshing ----------

    /// <summary>
    /// The List's columns, choices and people, read again every <see cref="ChoicesRefreshAfter"/>, so a choice added to
    /// or removed from a column in Lists (a status, department, location) shows here without a restart.
    /// </summary>
    private async Task<CallListMap> MapAsync()
    {
        if (map is not null && Now - mapAt < ChoicesRefreshAfter) return map;
        try
        {
            var columns = await list.GetColumnsAsync();
            var users = await list.GetUsersAsync();
            if (map is null) whoAmI = await list.GetMeAsync();
            var groups = await inner.GetGroupsAsync();
            var locations = await inner.GetServiceLocationsAsync();
            var inputs = MapInputs(columns, users, groups, locations);
            if (map is not null && inputs == mapInputs)
            {
                // nothing changed in Lists: keep the map, so the calls already read stay read
                mapAt = Now;
                Problem = null;
                return map;
            }
            var m = new CallListMap(columns, users, groups, locations, settings.IsAdmin);
            if (m.Missing.Count > 0)
                throw new ListException($"The List \"{settings.ListName}\" is missing these columns: {string.Join(", ", m.Missing)}.");
            map = m;
            mapInputs = inputs;
            mapAt = Now;
            Problem = null;
            return m;
        }
        catch (ListException ex)
        {
            Problem = ex.Message;
            // keep using the choices we had; say so only if we have none
            if (map is not null) { mapAt = Now; return map; }
            throw new CrmException(ex.Message);
        }
    }

    private static string MapInputs(IReadOnlyList<ListColumn> columns, IReadOnlyList<ListUser> users, IReadOnlyList<StaffGroup> groups, IReadOnlyList<ServiceLocation> locations) =>
        string.Join("\n", columns.Select(c => $"{c.Name}|{c.DisplayName}|{c.Type}|{c.AllowsFillIn}|{c.ReadOnly}|{c.Multi}|{string.Join("\u001f", c.Choices)}"))
        + "\n--\n" + string.Join("\n", users.Select(u => $"{u.LookupId}|{u.Name}|{u.Email}"))
        + "\n--\n" + string.Join("\n", groups.Select(g => $"{g.Id}|{g.Name}|{g.Retired}"))
        + "\n--\n" + string.Join("\n", locations.Select(l => $"{l.Id}|{l.Name}|{l.Retired}"));

    /// <summary>
    /// Reading a long phone log takes a while, so the first read asks only for the last month's rows (the board shows
    /// those at once) and reads the rest in the background. True while that's still going.
    /// </summary>
    public bool LoadingHistory => history is { IsCompleted: false };
    private Task? history;
    private bool triedRecent;

    /// <summary>Fetches what changed in the List if our copy is older than <see cref="RefreshAfter"/>.</summary>
    private async Task<CallListMap> SyncAsync(bool force = false)
    {
        var m = await MapAsync();
        await SyncExtrasAsync(force);
        // the background read brings everything (and starts the change feed); until then, what we have is current
        if (LoadingHistory) return m;
        if (!force && Now - lastSync < RefreshAfter) return m;
        if (items.Count == 0 && !triedRecent)
        {
            triedRecent = true;
            IReadOnlyList<ListItem>? recent = null;
            Syncing = true;
            try { recent = await list.GetRecentAsync(Now.AddDays(-(CallRules.HistoryDays + 1))); }
            catch (ListException) { /* read everything below instead */ }
            finally { Syncing = false; }
            if (recent is not null)
            {
                foreach (var i in recent) items[i.Id] = i;
                lastSync = Now;
                Problem = null;
                history = Task.Run(LoadHistoryAsync);
                return m;
            }
        }
        Syncing = true;
        try
        {
            var changes = await list.GetChangesAsync();
            if (changes.Reset) items.Clear();
            foreach (var i in changes.Changed) items[i.Id] = i;
            foreach (var id in changes.Deleted) items.Remove(id);
            lastSync = Now;
            Problem = null;
        }
        catch (ListException ex)
        {
            Problem = ex.Message;
            // keep showing what we had; say so only if we have nothing
            if (items.Count == 0) throw new CrmException(ex.Message);
        }
        finally { Syncing = false; }
        return m;
    }

    // ---------- call extras (the app's database) ----------

    private readonly Dictionary<int, CallExtra> extrasByCall = [];
    private long extrasVersion;
    private DateTimeOffset extrasSync = DateTimeOffset.MinValue;
    private string PhoneLog => settings.PhoneLogKey;

    private async Task SyncExtrasAsync(bool force = false)
    {
        if (extras is null) return;
        if (!force && Now - extrasSync < RefreshAfter) return;
        try
        {
            var changes = await extras.GetChangesAsync(PhoneLog, extrasVersion);
            foreach (var x in changes.Changed) extrasByCall[x.ItemId] = x;
            extrasVersion = Math.Max(extrasVersion, changes.Version);
            extrasSync = Now;
            ExtrasProblem = null;
            await SyncLinkedAsync();
        }
        catch (CrmException ex) { ExtrasProblem = ex.Message; }
    }

    // ---------- callers linked to saved contacts ----------

    /// <summary>The contacts calls are linked to (by the call extras' ContactId), as last read from the contacts table.</summary>
    private readonly Dictionary<Guid, Contact> linked = [];
    private DateTimeOffset linkedSync = DateTimeOffset.MinValue;

    /// <summary>Reads contacts newly linked to a call, and every <see cref="ChoicesRefreshAfter"/> all of them again (they're edited elsewhere too).</summary>
    private async Task SyncLinkedAsync()
    {
        if (contacts is null) return;
        var ids = extrasByCall.Values.Select(x => x.ContactId).OfType<Guid>().ToHashSet();
        var all = Now - linkedSync >= ChoicesRefreshAfter;
        var wanted = all ? ids : ids.Where(id => !linked.ContainsKey(id)).ToHashSet();
        if (wanted.Count == 0) return;
        var found = await contacts.GetManyAsync(wanted);
        if (all)
        {
            foreach (var gone in linked.Keys.Where(id => !ids.Contains(id)).ToList()) linked.Remove(gone);
            foreach (var missing in wanted.Where(id => found.All(c => c.Id != id))) linked.Remove(missing);
            linkedSync = Now;
        }
        foreach (var c in found) Keep(c);
    }

    /// <summary>A contact read from the contacts table: kept for the calls linked to it, and in <c>inner</c> for its timeline and follow-ups.</summary>
    private Contact Keep(Contact c)
    {
        if (contacts is not null || linked.ContainsKey(c.Id)) linked[c.Id] = c;
        if (contacts is not null && inner is IContactCache cache) cache.Remember(c);
        return c;
    }

    /// <summary>Saves to the call extras database and keeps the answer.</summary>
    private async Task SaveExtrasAsync(Func<ICallExtrasStore, Task<CallExtra>> save)
    {
        CallExtra x;
        try { x = await save(extras!); }
        catch (CrmException ex) { ExtrasProblem = ex.Message; throw; }
        extrasByCall[x.ItemId] = x;
        ExtrasProblem = null;
    }

    /// <summary>The call with what the app's database adds: later notes, the appointment, reminders.</summary>
    private CallView WithExtras(CallListMap m, CallView v, int itemId)
    {
        var c = v.Call;
        IReadOnlyList<Reminder> reminders = c.Reminders;
        if (extrasByCall.TryGetValue(itemId, out var x))
        {
            if (x.Notes.Count > 0)
                c = c with { Notes = [.. c.Notes, .. x.Notes.OrderBy(n => n.At).Select(n => new CallNote(n.Id, m.StaffIdFor(n.ByName, n.ByEmail), n.At, n.Text))] };
            if (x.Appointment is { } appt) c = c with { Appointment = appt };
            reminders = [.. reminders.Where(r => !x.Reminders.Any(s => Same(s.For, r.For))), .. x.Reminders];
            if (x.ModifiedAt > c.UpdatedAt) c = c with { UpdatedAt = x.ModifiedAt };
        }
        if (LocalReminders().TryGetValue(itemId, out var here))
        {
            if (extras is null) // this computer's reminders win over a List line for the same person
                reminders = [.. reminders.Where(r => !here.Any(h => Same(h.For, r.For))), .. here];
            else // left from before the database: they count where it has none for that person
                reminders = [.. reminders, .. here.Where(h => !reminders.Any(r => Same(r.For, h.For)))];
        }
        return ReferenceEquals(c, v.Call) && ReferenceEquals(reminders, c.Reminders) ? v : v with { Call = c with { Reminders = reminders } };
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The whole List, read after the quick first look; rows saved here meanwhile are kept if they're newer.</summary>
    private async Task LoadHistoryAsync()
    {
        ListChanges all;
        try { all = await list.GetChangesAsync(); }
        catch (ListException ex) { Problem = ex.Message; return; } // the next refresh reads everything the usual way
        await gate.WaitAsync();
        try
        {
            var fresh = all.Changed.ToDictionary(i => i.Id);
            foreach (var (id, mine) in items)
                if (!fresh.TryGetValue(id, out var theirs) || mine.Modified >= theirs.Modified) fresh[id] = mine;
            items.Clear();
            foreach (var (id, i) in fresh) items[id] = i;
            lastSync = Now;
            Problem = null;
        }
        finally { gate.Release(); }
    }

    /// <summary>Tests: wait for the background read of older rows.</summary>
    public Task HistoryLoaded => history ?? Task.CompletedTask;

    /// <summary>
    /// One List operation at a time, run off the screen's thread: reading and sorting thousands of rows must never
    /// hold up typing or clicking.
    /// </summary>
    private async Task<T> Locked<T>(Func<Task<T>> work)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(work).ConfigureAwait(false); }
        catch (ListException ex) { throw new CrmException(ex.Message); }
        finally { gate.Release(); }
    }

    public async Task<StaffMember?> GetSignedInAsync()
    {
        try
        {
            return await Locked(async () =>
            {
                var m = await MapAsync();
                return m.StaffFor(whoAmI.Email) ?? new StaffMember
                {
                    Id = CallListMap.StableId("email", whoAmI.Email ?? whoAmI.Name), Name = whoAmI.Name, Email = whoAmI.Email,
                    SeesAllCalls = true, IsAdmin = settings.IsAdmin(whoAmI.Email),
                };
            });
        }
        catch (CrmException) { return null; }
    }

    /// <summary>Saved contacts to match callers to by phone number; none with the contacts table (calls are linked to their caller instead).</summary>
    private async Task<IReadOnlyList<Contact>> SavedContactsAsync(StaffMember me) => contacts is null ? await inner.SearchContactsAsync(me, null) : [];

    /// <summary>Saved contacts by phone number (the first one with each number).</summary>
    private static Dictionary<string, Contact> ByPhone(IReadOnlyList<Contact> saved)
    {
        var byPhone = new Dictionary<string, Contact>(StringComparer.Ordinal);
        foreach (var c in saved)
            if (c.Phone is { } p) byPhone.TryAdd(p, c);
        return byPhone;
    }

    /// <summary>A List row as a call; the caller is the saved contact with that phone number when there is one.</summary>
    private CallView View(CallListMap m, ListItem item, IReadOnlyList<Contact> saved) => View(m, item, ByPhone(saved));

    private CallView View(CallListMap m, ListItem item, Dictionary<string, Contact> saved)
    {
        CallView v;
        if (reads.TryGetValue(item.Id, out var r) && ReferenceEquals(r.Item, item) && ReferenceEquals(r.Map, m)) v = r.View;
        else
        {
            v = m.Read(item);
            reads[item.Id] = (item, m, v);
        }
        v = WithExtras(m, v, item.Id);
        if (extrasByCall.TryGetValue(item.Id, out var x) && x.ContactId is { } linkedId && linked.TryGetValue(linkedId, out var contact))
            return new CallView(v.Call with { ContactId = contact.Id }, contact, true);
        var match = v.Caller.Phone is { } p ? saved.GetValueOrDefault(p) : null;
        return match is null ? v with { CallerSaved = false } : new CallView(v.Call with { ContactId = match.Id }, match, true);
    }

    /// <param name="sync">False: use the copy we have (opening a call shouldn't wait for Microsoft 365).</param>
    private async Task<IReadOnlyList<CallView>> ViewsAsync(StaffMember me, bool force = false, bool sync = true)
    {
        var m = sync || items.Count == 0 ? await SyncAsync(force) : await MapAsync();
        var saved = ByPhone(await SavedContactsAsync(me));
        if (reads.Count > items.Count + 100)
            foreach (var gone in reads.Keys.Where(id => !items.ContainsKey(id)).ToList()) reads.Remove(gone);
        return items.Values.Select(i => View(m, i, saved)).Where(v => CallRules.CanSee(me, v.Call)).ToList();
    }

    private async Task<(CallListMap Map, CallView View, int ItemId)> RequireAsync(StaffMember me, Guid callId)
    {
        var m = await SyncAsync();
        var saved = ByPhone(await SavedContactsAsync(me));
        foreach (var i in items.Values)
            if (CallListMap.CallId(i.Id) == callId)
            {
                var v = View(m, i, saved);
                if (!CallRules.CanSee(me, v.Call)) break;
                return (m, v, i.Id);
            }
        throw new CrmException("That call isn't in the List any more, or you can't see it.");
    }

    private async Task<CallView> SaveAsync(StaffMember me, int itemId, IReadOnlyDictionary<string, object?> fields)
    {
        if (fields.Count == 0) return View(map!, items[itemId], await SavedContactsAsync(me));
        ListItem updated;
        try { updated = await list.UpdateItemAsync(itemId, fields); }
        catch (ListException ex) when (fields.Count > 0 && map is { } m)
        {
            // name the columns that were being changed, with their kind, so the message says where to look
            throw new ListException($"{ex.Message} Columns being changed: {string.Join("; ", fields.Keys.Select(m.Describe))}.");
        }
        items[updated.Id] = updated;
        return View(map!, updated, await SavedContactsAsync(me));
    }

    // ---------- the call log ----------

    public Task<IReadOnlyList<CallView>> GetBoardAsync(StaffMember me, CallFilter filter) => Locked(async () =>
    {
        IReadOnlyList<CallView> views = (await ViewsAsync(me)).Where(v => CallRules.Matches(v, filter, me, Now)).ToList();
        return views;
    });

    public Task<CallView?> GetCallAsync(StaffMember me, Guid callId) => Locked(async () =>
        (await ViewsAsync(me, sync: false)).FirstOrDefault(v => v.Call.Id == callId));

    public Task<IReadOnlyList<Call>> GetCallsForContactAsync(StaffMember me, Guid contactId) => Locked(async () =>
    {
        IReadOnlyList<Call> calls = (await ViewsAsync(me, sync: false)).Where(v => v.Caller.Id == contactId)
            .Select(v => v.Call).OrderByDescending(c => c.ReceivedAt).ToList();
        return calls;
    });

    public Task<IReadOnlyList<Contact>> FindCallersAsync(StaffMember me, string phoneTyped) => Locked(async () =>
    {
        var digits = new string((phoneTyped ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 11 && digits[0] == '1') digits = digits[1..];
        if (digits.Length < 3) return (IReadOnlyList<Contact>)[];
        var saved = contacts is null ? await inner.FindCallersAsync(me, phoneTyped ?? "")
            : (await contacts.FindByPhoneAsync(digits)).Select(Keep).Where(c => Access.CanSee(me, c)).ToList();
        var fromList = (await ViewsAsync(me)).OrderByDescending(v => v.Call.ReceivedAt).Select(v => v.Caller)
            .Where(c => c.Phone is { } p && (digits.Length == 10 ? p == digits : p.Contains(digits, StringComparison.Ordinal)));
        IReadOnlyList<Contact> found = saved.Concat(fromList).DistinctBy(c => c.Phone ?? c.Id.ToString())
            .OrderBy(c => c.Phone!.StartsWith(digits, StringComparison.Ordinal) ? 0 : 1).ThenBy(c => c.DisplayName).Take(8).ToList();
        return found;
    });

    public Task<CallView> LogCallAsync(StaffMember me, CallEntry entry) => Locked(async () =>
    {
        var m = await SyncAsync();
        var problems = CallRules.Problems(entry, Now).ToList();
        if (entry.DepartmentId != Guid.Empty && m.Departments.All(d => d.Id != entry.DepartmentId))
            problems.Add("That department isn't one of the List's choices.");
        if (entry.ServiceLocationId is { } loc && m.Locations.All(l => l.Id != loc)) problems.Add("That service location isn't one of the List's choices.");
        if (entry.StatusLabel is { } label && m.StatusChoices.Count > 0 && m.StatusChoice(label) is null)
            problems.Add($"\"{label}\" isn't one of the List's Call Status choices.");
        if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));

        Contact? caller = null;
        if (entry.ContactId is { } id)
        {
            caller = await FindContactAsync(me, id)
                ?? (await ViewsAsync(me)).Select(v => v.Caller).FirstOrDefault(c => c.Id == id)
                ?? throw new CrmException("That caller doesn't exist.");
        }
        var fields = m.NewItem(entry, caller, me, Now, m.LookupForEmail(me.Email));
        ListItem created;
        IReadOnlyList<string> refused = [];
        try { created = await list.CreateItemAsync(fields); }
        catch (ListException first) when (first.Message.Contains("couldn't save", StringComparison.Ordinal))
        {
            (created, refused) = await CreateInStagesAsync(m, fields, first);
        }
        items[created.Id] = created;
        loggedHere[created.Id] = Now;
        if (extras is not null && caller is not null && (contacts is null || linked.ContainsKey(caller.Id)))
        {
            // a saved caller was chosen: link the new call to them (the List row has their name and number either way)
            linked.TryAdd(caller.Id, caller);
            try { await SaveExtrasAsync(x => x.SetContactAsync(PhoneLog, created.Id, m.Read(created).Call.Number, caller.Id, me.Name)); }
            catch (CrmException) { /* ExtrasProblem says why; the call is saved, it just isn't linked */ }
        }
        var view = View(m, created, await SavedContactsAsync(me));
        if (refused.Count > 0)
            throw new CrmException($"Call #{view.Call.Number} was saved, but the List didn't accept these columns, so they're empty: "
                + $"{string.Join("; ", refused)}. Don't log it again; fill them in in Lists, and send this message to whoever looks after NEKCA CRM.");
        return view;
    });

    /// <summary>
    /// SharePoint answered "500 generalException" to the whole row, which doesn't say which column it disliked. Save an
    /// empty row, then each field on its own, so the call is saved and the column that fails is named.
    /// </summary>
    private async Task<(ListItem Item, IReadOnlyList<string> Refused)> CreateInStagesAsync(CallListMap m, Dictionary<string, object?> fields, ListException first)
    {
        ListItem item;
        try { item = await list.CreateItemAsync(new Dictionary<string, object?>()); }
        catch (ListException) { throw first; }
        var refused = new List<string>();
        foreach (var (key, value) in fields)
        {
            try { item = await list.UpdateItemAsync(item.Id, new Dictionary<string, object?> { [key] = value }); }
            catch (ListException ex) { refused.Add($"{m.DisplayNameOf(key)} ({ex.Message})"); }
        }
        return (item, refused);
    }

    public Task UndoLogCallAsync(StaffMember me, Guid callId) => Locked(async () =>
    {
        var (_, v, itemId) = await RequireAsync(me, callId);
        if (!loggedHere.TryGetValue(itemId, out var at) || Now - at > TimeSpan.FromMinutes(2) || v.Call.Notes.Count > 0)
            throw new CrmException("It's too late to undo this call; add a note to it instead.");
        await list.DeleteItemAsync(itemId);
        items.Remove(itemId);
        loggedHere.Remove(itemId);
        return true;
    });

    // The List is wrapped one to one: a status is whatever the List's Call Status choices allow, and a note never changes
    // it. The List doesn't require a follow-up note to close a call, so neither does this.

    public Task<IReadOnlyList<string>> GetStatusChoicesAsync() => Locked(async () => (await MapAsync()).StatusChoices);

    public Task<bool> OnePersonPerCallAsync() => Locked(async () => (await MapAsync()).OnePersonPerCall);

    public Task<CallView> SetStatusAsync(StaffMember me, Guid callId, string status, string? note = null) => Locked(async () =>
    {
        var (m, v, itemId) = await RequireAsync(me, callId);
        return await SaveAsync(me, itemId, await WithNoteAsync(m, v, itemId, me, m.StatusFields(status), note));
    });

    public Task<CallView> MoveCallAsync(StaffMember me, Guid callId, CallStatus status, string? note = null) => Locked(async () =>
    {
        var (m, v, itemId) = await RequireAsync(me, callId);
        return await SaveAsync(me, itemId, await WithNoteAsync(m, v, itemId, me, m.StatusFields(status), note));
    });

    public Task<CallView> AddCallNoteAsync(StaffMember me, Guid callId, string text) => Locked(async () =>
    {
        if (string.IsNullOrWhiteSpace(text)) throw new CrmException("Write the note first.");
        var (m, v, itemId) = await RequireAsync(me, callId);
        return await SaveAsync(me, itemId, await NoteAsync(m, v, itemId, me, text));
    });

    private async Task<Dictionary<string, object?>> WithNoteAsync(CallListMap m, CallView v, int itemId, StaffMember me, Dictionary<string, object?> fields, string? note)
    {
        if (!string.IsNullOrWhiteSpace(note))
            foreach (var (k, val) in await NoteAsync(m, v, itemId, me, note)) fields[k] = val;
        return fields;
    }

    /// <summary>Notes go at the top of the phone log's "Follow Up Note", where everyone sees them in Lists too.</summary>
    private Task<Dictionary<string, object?>> NoteAsync(CallListMap m, CallView v, int itemId, StaffMember me, string text) =>
        Task.FromResult(m.NoteFields(items[itemId], v.Call, me, m.LookupForEmail(me.Email), Now, text.Trim()));

    public Task<CallView> UpdateCallAsync(StaffMember me, Guid callId, IReadOnlyList<Guid> requestedStaffIds, bool highImportance, bool fromVoicemail, Guid? serviceLocationId) =>
        Locked(async () =>
        {
            var (m, _, itemId) = await RequireAsync(me, callId);
            return await SaveAsync(me, itemId, m.DetailFields(requestedStaffIds, highImportance, fromVoicemail, serviceLocationId));
        });

    public Task<CallView> SetReminderAsync(StaffMember me, Guid callId, Reminder? reminder) => Locked(async () =>
    {
        var (m, v, itemId) = await RequireAsync(me, callId);
        if (extras is not null)
        {
            await SaveExtrasAsync(x => x.SetReminderAsync(PhoneLog, itemId, v.Call.Number, me.Name, reminder));
            ForgetLocalReminder(itemId, me);
            return await WithoutOldListReminderAsync(m, me, itemId);
        }
        if (prefs is null) return await SaveAsync(me, itemId, m.ReminderFields(items[itemId], me.Name, reminder));
        // kept on this computer
        var all = prefs.Load();
        var kept = all.Reminders.Where(x => !(x.ItemId == itemId && string.Equals(x.For, me.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (reminder is not null) kept.Add(new SavedReminder(itemId, reminder.Due, me.Name, reminder.Note));
        try { prefs.Save(all with { Reminders = kept }); }
        catch (IOException ex) { throw new CrmException($"Couldn't save the reminder on this computer: {ex.Message}"); }
        local = null;
        return await WithoutOldListReminderAsync(m, me, itemId);
    });

    /// <summary>An older reminder line of mine in the phone log would come back after "Done": take it out (best effort).</summary>
    private async Task<CallView> WithoutOldListReminderAsync(CallListMap m, StaffMember me, int itemId)
    {
        if (m.Read(items[itemId]).Call.Reminders.Any(x => x.IsFor(me)))
        {
            try { return await SaveAsync(me, itemId, m.ReminderFields(items[itemId], me.Name, null)); }
            catch (ListException) { /* the List can't be changed; the newer reminder still wins */ }
        }
        return View(m, items[itemId], await SavedContactsAsync(me));
    }

    /// <summary>A reminder of mine kept on this computer from before the call extras database: the shared one replaces it.</summary>
    private void ForgetLocalReminder(int itemId, StaffMember me)
    {
        if (prefs is null) return;
        try
        {
            var all = prefs.Load();
            if (!all.Reminders.Any(x => x.ItemId == itemId && Same(x.For, me.Name))) return;
            prefs.Save(all with { Reminders = all.Reminders.Where(x => !(x.ItemId == itemId && Same(x.For, me.Name))).ToList() });
        }
        catch (IOException) { /* it stays; the shared one wins */ }
        local = null;
    }

    private Dictionary<int, List<Reminder>>? local;

    /// <summary>This computer's reminders by List row (read once, again after a change).</summary>
    private Dictionary<int, List<Reminder>> LocalReminders()
    {
        if (local is not null) return local;
        IReadOnlyList<SavedReminder> saved;
        try { saved = prefs?.Load().Reminders ?? []; }
        catch (IOException) { saved = []; }
        return local = saved.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.Select(x => new Reminder(x.Due, x.For, x.Note)).ToList());
    }

    public Task<CallView> SetAppointmentAsync(StaffMember me, Guid callId, Appointment? appointment) => Locked(async () =>
    {
        if (appointment is { Minutes: <= 0 }) throw new CrmException("An appointment needs a length.");
        var (m, v, itemId) = await RequireAsync(me, callId);
        if (extras is null) return await SaveAsync(me, itemId, m.AppointmentFields(items[itemId], appointment));
        await SaveExtrasAsync(x => x.SetAppointmentAsync(PhoneLog, itemId, v.Call.Number, appointment, me.Name));
        // an appointment line from before in the phone log would come back after "Remove": take it out (best effort)
        if (m.Read(items[itemId]).Call.Appointment is not null)
        {
            try { return await SaveAsync(me, itemId, m.AppointmentFields(items[itemId], null)); }
            catch (ListException) { /* stays; the call extras database's appointment wins while it has one */ }
        }
        return View(m, items[itemId], await SavedContactsAsync(me));
    });

    // ---------- lists that come from the List's choices and people ----------

    public async Task<IReadOnlyList<StaffMember>> GetStaffAsync()
    {
        try { return await Locked(async () => (await MapAsync()).Staff); }
        catch (CrmException) { return await inner.GetStaffAsync(); }
    }

    public async Task<IReadOnlyList<StaffGroup>> GetGroupsAsync()
    {
        var known = await inner.GetGroupsAsync();
        try
        {
            var fromList = await Locked(async () =>
            {
                var m = await MapAsync();
                return m.Departments.Concat(m.OtherDepartments(items.Values)).ToList();
            });
            // the app's own departments still label saved contacts
            return fromList.Concat(known.Where(k => fromList.All(f => f.Id != k.Id)).Select(k => k with { Retired = true })).ToList();
        }
        catch (CrmException) { return known; }
    }

    public async Task<IReadOnlyList<ServiceLocation>> GetServiceLocationsAsync()
    {
        try { return await Locked(async () => (await MapAsync()).Locations); }
        catch (CrmException) { return await inner.GetServiceLocationsAsync(); }
    }

    private const string ChangeInList = "The call log is on a Microsoft List, so departments and service locations are the List's choices: change them in the List.";
    public Task<ServiceLocation> SaveServiceLocationAsync(StaffMember me, ServiceLocation location) => throw new CrmException(ChangeInList);
    public Task<bool> RemoveServiceLocationAsync(StaffMember me, Guid locationId) => throw new CrmException(ChangeInList);
    public Task<StaffGroup> SaveGroupAsync(StaffMember me, StaffGroup group) => throw new CrmException(ChangeInList);
    public Task<bool> RemoveGroupAsync(StaffMember me, Guid groupId) => throw new CrmException(ChangeInList);

    // ---------- everything else is the app's own data ----------

    public Task<BoardSettings> GetBoardSettingsAsync() => inner.GetBoardSettingsAsync();
    public Task<BoardSettings> SaveBoardSettingsAsync(StaffMember me, BoardSettings s) => inner.SaveBoardSettingsAsync(me, s);
    // ---------- contacts: the shared contacts table when there is one ----------

    public async Task<IReadOnlyList<Contact>> SearchContactsAsync(StaffMember me, string? query, Guid? contactGroupId = null)
    {
        if (contacts is null) return await inner.SearchContactsAsync(me, query, contactGroupId);
        var found = (await contacts.SearchAsync(query)).Select(Keep).Where(c => Access.CanSee(me, c)).ToList();
        if (contactGroupId is not { } g) return found;
        var inGroup = new List<Contact>();
        foreach (var c in found)
            if ((await inner.GetContactGroupIdsAsync(me, c.Id)).Contains(g)) inGroup.Add(c);
        return inGroup;
    }

    public Task<Contact?> GetContactAsync(StaffMember me, Guid id) => FindContactAsync(me, id);

    private async Task<Contact?> FindContactAsync(StaffMember me, Guid id)
    {
        if (contacts is null) return await inner.GetContactAsync(me, id);
        var c = (await contacts.GetManyAsync([id])).FirstOrDefault();
        return c is not null && Access.CanSee(me, Keep(c)) ? c : null;
    }

    public async Task<Contact> SaveContactAsync(StaffMember me, Contact contact)
    {
        if (contacts is null) return await inner.SaveContactAsync(me, contact);
        var c = ContactMatching.Shareable(contact);
        var problems = ContactRules.Problems(c, DateOnly.FromDateTime(Now.DateTime));
        if (problems.Count > 0) throw new CrmException(string.Join(" ", problems));
        // front desk staff save callers for any program, so the programs (staff groups) aren't limited to their own here
        return Keep(await contacts.SaveAsync(c, me.Name));
    }

    public async Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(StaffMember me, Contact draft) =>
        contacts is null ? await inner.FindPossibleMatchesAsync(me, draft)
            : (await contacts.FindPossibleMatchesAsync(draft)).Select(Keep).Where(c => Access.CanSee(me, c)).ToList();

    public Task<CallView> LinkCallerAsync(StaffMember me, Guid callId, Guid? contactId) => Locked(async () =>
    {
        if (extras is null)
            throw new CrmException("Linking a call to a contact needs the call extras database (Settings > Call log source).");
        var (m, v, itemId) = await RequireAsync(me, callId);
        if (contactId is { } id)
        {
            var c = await FindContactAsync(me, id) ?? throw new CrmException("That contact doesn't exist, or you can't see it.");
            linked[c.Id] = c;
        }
        await SaveExtrasAsync(x => x.SetContactAsync(PhoneLog, itemId, v.Call.Number, contactId, me.Name));
        return View(m, items[itemId], await SavedContactsAsync(me));
    });
    public Task<IReadOnlyList<Activity>> GetTimelineAsync(StaffMember me, Guid contactId) => inner.GetTimelineAsync(me, contactId);
    public Task<Activity> LogActivityAsync(StaffMember me, Activity activity) => inner.LogActivityAsync(me, activity);
    public Task<IReadOnlyList<FollowUp>> GetFollowUpsAsync(StaffMember me, Guid contactId) => inner.GetFollowUpsAsync(me, contactId);
    public Task<IReadOnlyList<(FollowUp FollowUp, Contact Contact)>> GetMyFollowUpsAsync(StaffMember me) => inner.GetMyFollowUpsAsync(me);
    public Task<FollowUp> AddFollowUpAsync(StaffMember me, FollowUp followUp) => inner.AddFollowUpAsync(me, followUp);
    public Task<FollowUp> CompleteFollowUpAsync(StaffMember me, Guid followUpId) => inner.CompleteFollowUpAsync(me, followUpId);
    public Task<IReadOnlyList<ContactGroupView>> GetContactGroupsAsync(StaffMember me) => inner.GetContactGroupsAsync(me);
    public Task<ContactGroup> CreateContactGroupAsync(StaffMember me, string name) => inner.CreateContactGroupAsync(me, name);
    public Task<ContactGroup> RenameContactGroupAsync(StaffMember me, Guid groupId, string name) => inner.RenameContactGroupAsync(me, groupId, name);
    public Task DeleteContactGroupAsync(StaffMember me, Guid groupId) => inner.DeleteContactGroupAsync(me, groupId);
    public Task<IReadOnlySet<Guid>> GetContactGroupIdsAsync(StaffMember me, Guid contactId) => inner.GetContactGroupIdsAsync(me, contactId);
    public Task<int> AddToContactGroupAsync(StaffMember me, Guid groupId, IEnumerable<Guid> contactIds) => inner.AddToContactGroupAsync(me, groupId, contactIds);
    public Task RemoveFromContactGroupAsync(StaffMember me, Guid groupId, Guid contactId) => inner.RemoveFromContactGroupAsync(me, groupId, contactId);
}
