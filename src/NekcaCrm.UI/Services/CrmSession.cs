using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.Rules;

namespace NekcaCrm.UI.Services;

public enum Screen { Calls, Contacts, Contact, EditContact, FollowUps, Tasks, Settings }

/// <summary>Which screen is showing and who is using the app. One per window.</summary>
public sealed class CrmSession(ICrmStore store, TimeProvider clock, NekcaCrm.Core.Lists.ICallListSettingsStore? prefs = null,
    NekcaCrm.Core.Tasks.ITaskStore? tasks = null)
{
    public ICrmStore Store { get; } = store;
    /// <summary>The task board's tasks: Azure SQL when Settings has a database, otherwise in memory (not saved).</summary>
    public NekcaCrm.Core.Tasks.ITaskStore Tasks { get; } = tasks ?? new NekcaCrm.Core.Tasks.InMemoryTaskStore(clock);
    public TimeProvider Clock { get; } = clock;
    public Screen Screen { get; private set; } = Screen.Calls;
    public Guid? ContactId { get; private set; }
    public string Query { get; set; } = "";
    /// <summary>The contact group the contact list is showing, if any.</summary>
    public Guid? ContactGroupFilter { get; set; }
    public StaffMember Me { get; private set; } = new();
    public IReadOnlyList<StaffMember> Staff { get; private set; } = [];
    public IReadOnlyList<StaffGroup> Groups { get; private set; } = [];
    public IReadOnlyList<ServiceLocation> Locations { get; private set; } = [];
    public BoardSettings Board { get; private set; } = new();
    /// <summary>On a Microsoft List: its Call Status choices, which are the board's lanes. Empty otherwise.</summary>
    public IReadOnlyList<string> StatusChoices { get; private set; } = [];
    /// <summary>True when the board wraps a Microsoft List one to one (lanes, statuses, departments, locations are the List's).</summary>
    public bool ListLanes => StatusChoices.Count > 0;

    /// <summary>Departments offered for new calls and contacts (removed ones stay only on old records).</summary>
    public IEnumerable<StaffGroup> ActiveGroups => Groups.Where(g => !g.Retired);

    /// <summary>The call board's filters, kept while the window is open.</summary>
    public CallFilter CallFilter { get; set; } = new() { MyDepartments = true };
    /// <summary>How many days back the board shows (a month at first; "Load older calls" adds a month), kept while the window is open.</summary>
    public int HistoryDays { get; set; } = CallRules.HistoryDays;
    public DateTimeOffset HistorySince => Now.AddDays(-HistoryDays);

    /// <summary>Call details open as the large floating view instead of the side panel (while the window is open).</summary>
    public bool CallPanelExpanded { get; set; }
    /// <summary>"Log a call" opens as the large floating view (the default); "⤡ Side panel" keeps it at the side until the window closes.</summary>
    public bool LoggerExpanded { get; set; } = true;

    /// <summary>The department and location last used on "Log a call", offered first next time.</summary>
    public Guid? LastDepartmentId { get; set; }
    public Guid? LastLocationId { get; set; }
    public bool Ready { get; private set; }
    /// <summary>True when the person signed in with Microsoft (List trial); false in the preview's "Using as" mode.</summary>
    public bool SignedIn { get; private set; }
    /// <summary>Where the calls come from and what's wrong with reaching them, when the store says.</summary>
    public string? CallSource => (Store as ISignedInStore)?.Source;
    public string? CallProblem => (Store as ISignedInStore)?.Problem;

    public event Action? Changed;

    public DateTimeOffset Now => Clock.GetLocalNow();
    public TimeZoneInfo TimeZone => Clock.LocalTimeZone;
    public DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    public async Task InitializeAsync()
    {
        if (Ready) return;
        Staff = await Store.GetStaffAsync();
        Groups = await Store.GetGroupsAsync();
        Locations = await Store.GetServiceLocationsAsync();
        Board = await Store.GetBoardSettingsAsync();
        StatusChoices = await LoadStatusChoicesAsync();
        OnePersonPerCall = await LoadOnePersonAsync();
        Me = (Staff.FirstOrDefault() ?? new StaffMember { Name = "Nobody" }) with { LocationIds = SavedMyLocations() };
        if (Store is ISignedInStore signedIn && await signedIn.GetSignedInAsync() is { } person)
        {
            // the Microsoft List trial: you are who you signed in as
            Me = person with { GroupIds = SavedMyDepartments(), LocationIds = SavedMyLocations() };
            SignedIn = true;
            CallFilter = SavedFilter() ?? new() { MyDepartments = false };
        }
        Ready = true;
    }

    /// <summary>Until sign-in exists, the preview lets you act as any fake staff member to see what they'd see.</summary>
    public void ActAs(Guid staffId)
    {
        Me = (Staff.FirstOrDefault(s => s.Id == staffId) ?? Me) with { LocationIds = Me.LocationIds };
        LastDepartmentId = null;
        CallFilter = new() { MyDepartments = !(Me.IsAdmin || Me.SeesAllCalls) };
        if (Screen is Screen.Contact or Screen.EditContact) Show(Screen.Contacts);
        else if (Screen == Screen.Settings && !Me.IsAdmin) Show(Screen.Calls);
        else Notify();
    }

    public void Show(Screen screen, Guid? contactId = null)
    {
        Screen = screen;
        ContactId = contactId;
        if (screen != Screen.Tasks) { TaskId = null; NewTask = null; }
        Notify();
    }

    // ---------- the task board ----------

    /// <summary>The task board's filters, kept while the window is open ("My tasks" at first).</summary>
    public NekcaCrm.Core.Tasks.TaskFilter TaskFilter { get; set; } = new() { Mine = true };
    /// <summary>Task details open as the large floating view instead of the side panel (while the window is open).</summary>
    public bool TaskPanelExpanded { get; set; }
    /// <summary>The task to open on the task board.</summary>
    public Guid? TaskId { get; private set; }
    /// <summary>"Make a task" from a call or contact: the new task form opens filled in with this.</summary>
    public NekcaCrm.Core.Tasks.TaskDraft? NewTask { get; private set; }

    public void ShowTask(Guid taskId)
    {
        Screen = Screen.Tasks;
        ContactId = null;
        TaskId = taskId;
        NewTask = null;
        Notify();
    }

    public void StartTask(NekcaCrm.Core.Tasks.TaskDraft draft)
    {
        Screen = Screen.Tasks;
        ContactId = null;
        TaskId = null;
        NewTask = draft;
        Notify();
    }

    /// <summary>The task board took the task or draft it was asked to open.</summary>
    public void TaskOpened() { TaskId = null; NewTask = null; }

    /// <summary>My open tasks that are overdue or due today (the header count and the banner).</summary>
    public int TasksDueForMe { get; private set; }

    /// <summary>Counts my due tasks again; raises <see cref="TasksRead"/> when the count changes.</summary>
    public async Task CountTasksAsync()
    {
        try
        {
            var board = await Tasks.GetBoardAsync(Now.AddDays(-1));
            var due = NekcaCrm.Core.Tasks.TaskRules.DueForMe(board, Me, Today).Count;
            if (due == TasksDueForMe) return;
            TasksDueForMe = due;
        }
        catch (CrmException) { return; }
        TasksRead?.Invoke();
    }

    /// <summary>Raised when my due task count changes (the header and banner follow it).</summary>
    public event Action? TasksRead;

    public NekcaCrm.Core.Tasks.TaskPerson Person(Guid staffId) =>
        Staff.FirstOrDefault(s => s.Id == staffId) is { } s ? NekcaCrm.Core.Tasks.TaskRules.Person(s) : new(staffId, "Unknown");

    /// <summary>A task person's id in today's staff list (the List's people can get new ids; the email stays).</summary>
    public Guid StaffIdOf(NekcaCrm.Core.Tasks.TaskPerson p) =>
        Staff.FirstOrDefault(s => s.Id == p.Id)?.Id
        ?? (p.Email is { Length: > 0 } e ? Staff.FirstOrDefault(s => string.Equals(s.Email, e, StringComparison.OrdinalIgnoreCase))?.Id : null)
        ?? p.Id;

    /// <summary>"Pat E." for a task's people.</summary>
    public static string ShortName(NekcaCrm.Core.Tasks.TaskPerson p)
    {
        var parts = p.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? p.Name : $"{parts[0]} {parts[^1][0]}.";
    }

    public string StaffName(Guid id) => Staff.FirstOrDefault(s => s.Id == id)?.Name ?? "Unknown";
    public string GroupName(Guid id) => id == Guid.Empty ? "No department" : Groups.FirstOrDefault(g => g.Id == id)?.Name ?? "Unknown group";

    /// <summary>After an admin changes Settings: departments, locations and the board.</summary>
    public async Task ReloadListsAsync()
    {
        Groups = await Store.GetGroupsAsync();
        Locations = await Store.GetServiceLocationsAsync();
        Board = await Store.GetBoardSettingsAsync();
        StatusChoices = await LoadStatusChoicesAsync();
        OnePersonPerCall = await LoadOnePersonAsync();
        if (LastDepartmentId is { } d && Groups.All(g => g.Id != d || g.Retired)) LastDepartmentId = null;
        if (LastLocationId is { } l && Locations.All(x => x.Id != l || x.Retired)) LastLocationId = null;
        Notify();
    }

    /// <summary>
    /// On a Microsoft List: read its statuses, departments, locations and people again (the store re-reads the List's
    /// columns every minute), so choices added or removed in Lists show without a restart. Also covers a List that
    /// couldn't be reached when the app started.
    /// </summary>
    public async Task RefreshListChoicesAsync()
    {
        if (Store is not IListStatuses) return;
        StatusChoices = await LoadStatusChoicesAsync();
        OnePersonPerCall = await LoadOnePersonAsync();
        Staff = await Store.GetStaffAsync();
        Groups = await Store.GetGroupsAsync();
        Locations = await Store.GetServiceLocationsAsync();
    }

    /// <summary>
    /// On a List whose "Staff Caller Requested" column has "Allow multiple selections" turned off: only one person can be
    /// asked for, so the pickers stop at one and say why (instead of quietly saving only the first).
    /// </summary>
    public bool OnePersonPerCall { get; private set; }

    public const string OnePersonNote = "The phone log List takes one person here right now. To ask for several, turn on \"Allow multiple selections\" for its Staff Caller Requested column in Lists.";

    private async Task<bool> LoadOnePersonAsync()
    {
        if (Store is not IListStatuses list) return false;
        try { return await list.OnePersonPerCallAsync(); }
        catch (CrmException) { return OnePersonPerCall; }
    }

    private async Task<IReadOnlyList<string>> LoadStatusChoicesAsync()
    {
        if (Store is not IListStatuses list) return [];
        try { return await list.GetStatusChoicesAsync(); }
        catch (CrmException) { return StatusChoices; }
    }

    /// <summary>The status to show for a call: the List's own wording on a List, the app's otherwise.</summary>
    public string StatusText(Call c) => c.StatusLabel ?? NekcaCrm.Core.Rules.CallRules.Text(c.Status);

    /// <summary>On a List: the lane a call is in (its status, or the first lane if the List has a status we don't know).</summary>
    public string LaneFor(Call c) =>
        StatusChoices.FirstOrDefault(s => string.Equals(s, c.StatusLabel?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? StatusChoices.FirstOrDefault(s => !IsClosedStatus(s)) ?? StatusChoices[0];

    /// <summary>On a List: whether a status counts as closed (closed calls leave the board after a few days).</summary>
    public static bool IsClosedStatus(string status) =>
        NekcaCrm.Core.Lists.CallListMap.StatusFor(status) is CallStatus.ClosedFirstContact or CallStatus.ClosedFollowUp;

    /// <summary>Departments picked recently on this computer, newest first (up to 5), that are still offered.</summary>
    public IReadOnlyList<Guid> RecentDepartments => Recent.Ids(LoadPrefs()?.RecentDepartments ?? [], ActiveGroups.Select(g => g.Id));
    /// <summary>People picked recently as "Asked for" on this computer, newest first (up to 5).</summary>
    public IReadOnlyList<Guid> RecentStaff => Recent.Ids(LoadPrefs()?.RecentStaff ?? [], Staff.Select(s => s.Id));

    /// <summary>Remembers what was picked on "Log a call", for the top of the pickers next time.</summary>
    /// <summary>The board's filters as left last time on this computer, if any.</summary>
    private CallFilter? SavedFilter() =>
        LoadPrefs()?.BoardFilter?.ToFilter(d => Groups.Any(g => g.Id == d && !g.Retired), l => Locations.Any(x => x.Id == l && !x.Retired));

    /// <summary>Remembers the board's filters on this computer, so they're back next time the app starts.</summary>
    public void SaveFilter()
    {
        if (prefs is null) return;
        try
        {
            var saved = NekcaCrm.Core.Lists.SavedBoardFilter.From(CallFilter);
            var p = prefs.Load();
            if (p.BoardFilter == saved) return;
            prefs.Save(p with { BoardFilter = saved });
            cachedPrefs = null;
        }
        catch (IOException) { /* a preference; never worth failing over */ }
    }

    /// <summary>The departments this computer's person said they work in (only those that still exist).</summary>
    private HashSet<Guid> SavedMyDepartments() =>
        (LoadPrefs()?.MyDepartments ?? []).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty)
            .Where(g => Groups.Any(x => x.Id == g)).ToHashSet();

    /// <summary>
    /// On a List, "My departments" means the departments the person picked (saved on this computer); in the preview's
    /// "Using as" mode it's the made-up staff member's.
    /// </summary>
    public bool CanChooseMyDepartments => SignedIn && prefs is not null;

    public void SetMyDepartments(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        Me = Me with { GroupIds = set };
        if (prefs is not null)
        {
            try
            {
                prefs.Save(prefs.Load() with { MyDepartments = set.Select(g => g.ToString()).ToList() });
                cachedPrefs = null;
            }
            catch (IOException) { /* kept for this session anyway */ }
        }
        Notify();
    }

    /// <summary>The service locations this computer's person said they work at (only those that still exist).</summary>
    private HashSet<Guid> SavedMyLocations() =>
        (LoadPrefs()?.MyLocations ?? []).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty)
            .Where(g => Locations.Any(x => x.Id == g)).ToHashSet();

    /// <summary>"My location": each person picks theirs (saved on this computer when it can be; for this window otherwise).</summary>
    public void SetMyLocations(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        Me = Me with { LocationIds = set };
        if (prefs is not null)
        {
            try
            {
                prefs.Save(prefs.Load() with { MyLocations = set.Select(g => g.ToString()).ToList() });
                cachedPrefs = null;
            }
            catch (IOException) { /* kept for this session anyway */ }
        }
        Notify();
    }

    /// <summary>Each service location gets its own pill color (solid, so it never looks like a department).</summary>
    public string LocColor(Guid? id)
    {
        var i = id is { } l ? Locations.ToList().FindIndex(x => x.Id == l) : -1;
        return i < 0 ? "loc-none" : $"loc-c{i % 8}";
    }

    /// <summary>Each department gets its own pill color (by its place in the department list), the same everywhere.</summary>
    public string DeptColor(Guid id)
    {
        var i = Groups.ToList().FindIndex(g => g.Id == id);
        return i < 0 ? "dept-none" : $"dept-c{i % 16}";
    }

    /// <summary>"I want to..." actions last used on this computer, newest first.</summary>
    public IReadOnlyList<string> RecentActions => LoadPrefs()?.RecentActions ?? [];

    public void RememberAction(string actionId)
    {
        if (prefs is null) return;
        try
        {
            var p = prefs.Load();
            prefs.Save(p with { RecentActions = Recent.Push(p.RecentActions, [actionId]) });
            cachedPrefs = null;
        }
        catch (IOException) { /* a preference only */ }
    }

    public void RememberPicks(Guid departmentId, IEnumerable<Guid> staffIds)
    {
        if (prefs is null) return;
        try
        {
            var p = prefs.Load();
            prefs.Save(p with
            {
                RecentDepartments = departmentId == Guid.Empty ? p.RecentDepartments : Recent.Push(p.RecentDepartments, [departmentId.ToString()]),
                RecentStaff = Recent.Push(p.RecentStaff, staffIds.Select(s => s.ToString())),
            });
            cachedPrefs = null;
        }
        catch (IOException) { /* a preference; never worth failing a call over */ }
    }

    /// <summary>The List's statuses in this computer's lane order (the board's left-to-right order).</summary>
    public IReadOnlyList<string> OrderedStatusChoices => LaneOrder.Apply(StatusChoices.ToList(), LoadPrefs()?.LaneOrder);

    /// <summary>Call after saving per-computer preferences elsewhere (the board's lane order) so they're read again.</summary>
    public void PrefsChanged() => cachedPrefs = null;

    private NekcaCrm.Core.Lists.CallListSettings? cachedPrefs;
    private NekcaCrm.Core.Lists.CallListSettings? LoadPrefs()
    {
        try { return cachedPrefs ??= prefs?.Load(); }
        catch (IOException) { return null; }
    }

    /// <summary>"Today 2:30 PM", "Tomorrow 9:00 AM", "Mon 9:00 AM" this week, "Dec 12, 9:00 AM" otherwise (wall-clock times).</summary>
    public static string When(DateTime at, DateTime now)
    {
        var t = at.ToString("h:mm tt");
        if (at.Date == now.Date) return "Today " + t;
        if (at.Date == now.Date.AddDays(1)) return "Tomorrow " + t;
        if (at.Date == now.Date.AddDays(-1)) return "Yesterday " + t;
        return at.ToString(at.Date > now.Date && at.Date < now.Date.AddDays(7) ? "ddd h:mm tt" : "MMM d, h:mm tt");
    }

    public string LocationName(Guid? id) => id is { } i ? Locations.FirstOrDefault(l => l.Id == i)?.Name ?? "" : "";

    /// <summary>"Pat E." for cards.</summary>
    public string ShortName(Guid id)
    {
        var parts = StaffName(id).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? StaffName(id) : $"{parts[0]} {parts[^1][0]}.";
    }

    public void Notify() => Changed?.Invoke();

    /// <summary>Raised after the board reads the calls again (a call was logged, moved or changed), so the banner recounts.</summary>
    public event Action? CallsRead;
    public void CallsWereRead() => CallsRead?.Invoke();
}
