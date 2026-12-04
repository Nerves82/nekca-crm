using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.TestData;

/// <summary>
/// A pretend phone log List with the real List's columns and made-up calls, for tests and the browser preview. Column
/// internal names look like SharePoint's, so the code that finds columns by their shown names is exercised.
/// </summary>
public sealed class FakeListClient : IListClient
{
    public static readonly string[] DepartmentChoices = Departments.All.Select(d => "AA " + d).ToArray();
    public static readonly string[] StatusChoices = ["Closed on First Contact", "Attention Needed", "Closed on Follow Up"];

    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly Dictionary<int, ListItem> items = [];
    private readonly HashSet<int> changed = [], deleted = [];
    private bool sentAll;
    private int nextId = 1;

    public List<ListColumn> Columns { get; }
    public List<ListUser> Users { get; }
    public (string Name, string? Email) Me { get; set; }
    /// <summary>Set to make every call fail, as if Microsoft 365 couldn't be reached.</summary>
    public string? FailWith { get; set; }
    public int ChangeRequests { get; private set; }
    /// <summary>Set to a field name to make any write containing it fail like SharePoint's "500 generalException".</summary>
    public string? RefuseField { get; set; }
    /// <summary>How long each write takes, like Microsoft 365 does (the preview uses ~1.5 s; tests use none).</summary>
    public TimeSpan WriteDelay { get; set; }
    /// <summary>How long reading the whole List takes (the preview shows the quick first look meanwhile).</summary>
    public TimeSpan FullReadDelay { get; set; }
    /// <summary>Tests: the whole-List read waits for this.</summary>
    public TaskCompletionSource? HoldFullRead { get; set; }
    /// <summary>False: act like a big List that can't filter by Created quickly.</summary>
    public bool CanFilterRecent { get; set; } = true;
    public int RecentRequests { get; private set; }

    public Task<IReadOnlyList<ListItem>?> GetRecentAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        Check();
        lock (gate)
        {
            RecentRequests++;
            IReadOnlyList<ListItem>? result = CanFilterRecent
                ? items.Values.Where(i => (i["Call_x0020_Date_x0020_and_x0020_Time"] is string d && DateTimeOffset.TryParse(d, out var at) ? at : i.Modified) >= since).ToList()
                : null;
            return Task.FromResult(result);
        }
    }

    private void CheckWrite(IReadOnlyDictionary<string, object?> fields)
    {
        if (RefuseField is { } r && fields.ContainsKey(r))
            throw new ListException("The List couldn't save the change (Microsoft 365 answered 500 generalException). One of the List's columns didn't accept what was sent.");
    }

    public FakeListClient(TimeProvider clock, FakeCrmData data, bool withInProgressChoice = false, int calls = 40)
    {
        this.clock = clock;
        Columns =
        [
            new("Title", "Call ID", ListColumnType.Text),
            new("Call_x0020_Answered_x0020_By", "Call Answered By", ListColumnType.Person),
            new("Call_x0020_Date_x0020_and_x0020_Time", "Call Date and Time", ListColumnType.DateTime),
            new("Department", "Department", ListColumnType.Choice, DepartmentChoices),
            new("Name_x0020_of_x0020_Caller", "Name of Caller", ListColumnType.Text),
            new("Caller_x0020_Phone_x0020_Number", "Caller Phone Number", ListColumnType.Text),
            new("Town_x0020_of_x0020_Caller", "Town of Caller", ListColumnType.Text),
            new("Reason_x0020_for_x0020_Call", "Reason for Call", ListColumnType.Note),
            new("NEKCA_x0020_Staff_x0020_Caller_x0020_Requested", "NEKCA Staff Caller Requested", ListColumnType.Person, [], Multi: true),
            new("Call_x0020_Status", "Call Status", ListColumnType.Choice, withInProgressChoice ? [.. StatusChoices, "In Progress"] : StatusChoices),
            new("Follow_x0020_Up_x0020_Note", "Follow Up Note", ListColumnType.Note),
            new("Followed_x0020_Up_x0020_By", "Followed Up By", ListColumnType.Person),
            new("Additional_x0020_Follow_x0020_Up", "Additional Follow Up", ListColumnType.Note),
            new("Service_x0020_Location", "Service Location", ListColumnType.Choice, ["North", "South", "IP/ Canaan"]),
            new("High_x0020_Importance", "High Importance", ListColumnType.Boolean),
            new("Originated_x0020_From_x0020_a_x0020_VM", "Originated From a VM", ListColumnType.Boolean),
            new("Modified", "Modified", ListColumnType.DateTime, [], false, true),
        ];
        // site users: the fake staff, with made-up addresses
        Users = data.Staff.Select((s, i) => new ListUser(10 + i, s.Name, s.Name.Split(' ')[0].ToLowerInvariant() + "@example.org")).ToList();
        Me = (Users[3].Name, Users[3].Email); // Robin Frontdesk answers the phone

        var lookup = data.Staff.Select((s, i) => (s.Id, Lookup: 10 + i)).ToDictionary(x => x.Id, x => x.Lookup);
        foreach (var c in data.Calls.TakeLast(calls))
        {
            var caller = data.Contacts.First(x => x.Id == c.ContactId);
            var dept = data.Groups.First(g => g.Id == c.DepartmentId).Name;
            var f = new Dictionary<string, object?>
            {
                ["Title"] = c.Number.ToString(),
                ["Call_x0020_Answered_x0020_ByLookupId"] = lookup[c.AnsweredBy].ToString(),
                ["Call_x0020_Date_x0020_and_x0020_Time"] = c.ReceivedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["Department"] = "AA " + dept,
                ["Name_x0020_of_x0020_Caller"] = caller.DisplayName,
                ["Caller_x0020_Phone_x0020_Number"] = Phone.Format(caller.Phone),
                ["Town_x0020_of_x0020_Caller"] = caller.Address.Town,
                ["Reason_x0020_for_x0020_Call"] = c.Reason,
                ["Call_x0020_Status"] = c.Status switch
                {
                    CallStatus.ClosedFirstContact => "Closed on First Contact",
                    CallStatus.ClosedFollowUp => "Closed on Follow Up",
                    CallStatus.InProgress when withInProgressChoice => "In Progress",
                    _ => "Attention Needed",
                },
                ["Service_x0020_Location"] = c.ServiceLocationId is { } loc ? data.ServiceLocations.First(l => l.Id == loc).Name.Replace("IP/Canaan", "IP/ Canaan") : null,
                ["High_x0020_Importance"] = c.HighImportance,
                ["Originated_x0020_From_x0020_a_x0020_VM"] = c.FromVoicemail,
            };
            if (c.RequestedStaffId is { } r) f["NEKCA_x0020_Staff_x0020_Caller_x0020_RequestedLookupId"] = lookup[r].ToString();
            if (c.Notes.Count > 0)
            {
                f["Follow_x0020_Up_x0020_Note"] = c.Notes[0].Text;
                f["Followed_x0020_Up_x0020_ByLookupId"] = lookup[c.Notes[0].By].ToString();
            }
            var id = nextId++;
            items[id] = new ListItem(id, f, c.UpdatedAt);
        }
    }

    /// <summary>A pretend, empty extras List (see <see cref="CallExtrasMap"/>), set up as Steve is asked to.</summary>
    public static FakeListClient Extras(TimeProvider clock, FakeCrmData data)
    {
        var x = new FakeListClient(clock, data, calls: 0);
        x.Columns.Clear();
        x.Columns.AddRange(
        [
            new("Title", "Title", ListColumnType.Text) { MaxLength = 255 },
            new("CallItemId", "Call item ID", ListColumnType.Number),
            new("FollowUpNotes", "Follow-up notes", ListColumnType.Note),
            new("Appointment", "Appointment", ListColumnType.Text) { MaxLength = 255 },
            new("Reminders", "Reminders", ListColumnType.Note),
            new("Modified", "Modified", ListColumnType.DateTime, [], false, true),
        ]);
        return x;
    }

    /// <summary>
    /// Old made-up rows like a long-running phone log has: months back, one with a department that's no longer a choice,
    /// one with none. For the preview and tests of the board's history window.
    /// </summary>
    public FakeListClient WithOldRows(DateTimeOffset now)
    {
        (int Days, string? Dept, string Status)[] old =
            [(45, "AA Fuel", "Attention Needed"), (75, "AA Weatherization", "Attention Needed"), (200, null, "Closed on Follow Up"), (380, "AA Housing", "Attention Needed")];
        foreach (var (days, dept, status) in old)
        {
            var id = nextId++;
            var at = now.AddDays(-days);
            items[id] = new ListItem(id, new Dictionary<string, object?>
            {
                ["Title"] = (900 + id).ToString(),
                ["Call_x0020_Date_x0020_and_x0020_Time"] = at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["Department"] = dept,
                ["Name_x0020_of_x0020_Caller"] = $"Oldrow Testcaller{id}",
                ["Caller_x0020_Phone_x0020_Number"] = $"(802) 555-01{id % 100:00}",
                ["Reason_x0020_for_x0020_Call"] = $"Old test call from {days} days ago",
                ["Call_x0020_Status"] = status,
            }, at);
        }
        return this;
    }

    /// <summary>
    /// A long-running phone log for checking speed: <paramref name="count"/> made-up rows spread over the last
    /// <paramref name="days"/> days (fake names, 555 numbers), most of them closed, some with follow-up notes.
    /// </summary>
    public FakeListClient WithManyRows(DateTimeOffset now, int count, int days)
    {
        var r = new Random(7);
        string[] first = ["Testy", "Sample", "Fakey", "Demo", "Placeholder"];
        string[] last = ["Testcaller", "Example", "Specimen", "Dummyfield", "Trialworth"];
        string[] reasons = ["Needs a call back", "Question about application status", "Delivery hasn't come yet", "Rent help question", "Food shelf hours"];
        string[] towns = ["Newport", "Derby", "Hardwick", "Lyndonville", "Island Pond"];
        for (var n = 0; n < count; n++)
        {
            var id = nextId++;
            var at = now.AddMinutes(-r.Next(days * 24 * 60));
            var open = r.Next(12) == 0;
            var f = new Dictionary<string, object?>
            {
                ["Title"] = (5000 + id).ToString(),
                ["Call_x0020_Answered_x0020_ByLookupId"] = Users[r.Next(Users.Count)].LookupId.ToString(),
                ["Call_x0020_Date_x0020_and_x0020_Time"] = at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["Department"] = DepartmentChoices[r.Next(DepartmentChoices.Length)],
                ["Name_x0020_of_x0020_Caller"] = $"{first[r.Next(first.Length)]} {last[r.Next(last.Length)]}{r.Next(400)}",
                ["Caller_x0020_Phone_x0020_Number"] = $"(802) 555-{r.Next(10000):0000}",
                ["Town_x0020_of_x0020_Caller"] = towns[r.Next(towns.Length)],
                ["Reason_x0020_for_x0020_Call"] = reasons[r.Next(reasons.Length)],
                ["Call_x0020_Status"] = open ? "Attention Needed" : StatusChoices[r.Next(2) * 2],
                ["Service_x0020_Location"] = new[] { "North", "South", "IP/ Canaan" }[r.Next(3)],
                ["NEKCA_x0020_Staff_x0020_Caller_x0020_RequestedLookupId"] = new[] { Users[r.Next(Users.Count)].LookupId.ToString() },
            };
            if (!open || r.Next(2) == 0)
            {
                f["Follow_x0020_Up_x0020_Note"] = "Called back, left a message";
                f["Followed_x0020_Up_x0020_ByLookupId"] = Users[r.Next(Users.Count)].LookupId.ToString();
                f["Additional_x0020_Follow_x0020_Up"] = $"{at.AddDays(1):M/d/yyyy} Spoke with caller, all set";
            }
            items[id] = new ListItem(id, f, at.AddHours(r.Next(48)));
        }
        return this;
    }

    private void Check()
    {
        if (FailWith is not null) throw new ListException(FailWith);
    }

    public Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default) { Check(); return Task.FromResult<IReadOnlyList<ListColumn>>(Columns); }
    public Task<IReadOnlyList<ListUser>> GetUsersAsync(CancellationToken ct = default) { Check(); return Task.FromResult<IReadOnlyList<ListUser>>(Users); }
    public Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default) { Check(); return Task.FromResult(Me); }

    public async Task<ListChanges> GetChangesAsync(CancellationToken ct = default)
    {
        Check();
        if (!sentAll)
        {
            if (HoldFullRead is { } hold) await hold.Task.WaitAsync(ct);
            if (FullReadDelay > TimeSpan.Zero) await Task.Delay(FullReadDelay, ct);
        }
        lock (gate)
        {
            ChangeRequests++;
            ListChanges result = !sentAll
                ? new ListChanges(items.Values.ToList(), [], true)
                : new ListChanges(changed.Where(items.ContainsKey).Select(i => items[i]).ToList(), deleted.ToList(), false);
            sentAll = true;
            changed.Clear();
            deleted.Clear();
            return result;
        }
    }

    public async Task<ListItem> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        if (WriteDelay > TimeSpan.Zero) await Task.Delay(WriteDelay, ct);
        return await Create(fields);
    }

    private Task<ListItem> Create(IReadOnlyDictionary<string, object?> fields)
    {
        Check();
        CheckWrite(fields);
        lock (gate)
        {
            var id = nextId++;
            var f = Normalize(fields);
            f.TryAdd("Title", id.ToString());
            items[id] = new ListItem(id, f, clock.GetUtcNow());
            changed.Add(id);
            return Task.FromResult(items[id]);
        }
    }

    public async Task<ListItem> UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        if (WriteDelay > TimeSpan.Zero) await Task.Delay(WriteDelay, ct);
        return await Update(id, fields);
    }

    private Task<ListItem> Update(int id, IReadOnlyDictionary<string, object?> fields)
    {
        Check();
        CheckWrite(fields);
        lock (gate)
        {
            if (!items.TryGetValue(id, out var old)) throw new ListException("Couldn't find that row.");
            var f = new Dictionary<string, object?>(old.Fields);
            foreach (var (k, v) in Normalize(fields)) f[k] = v;
            items[id] = new ListItem(id, f, clock.GetUtcNow());
            changed.Add(id);
            return Task.FromResult(items[id]);
        }
    }

    /// <summary>Someone changes a row in Lists directly.</summary>
    public void EditInLists(int id, string column, object? value) => UpdateItemAsync(id, new Dictionary<string, object?> { [column] = value }).Wait();

    public Task DeleteItemAsync(int id, CancellationToken ct = default)
    {
        Check();
        lock (gate)
        {
            if (items.Remove(id)) deleted.Add(id);
            return Task.CompletedTask;
        }
    }

    /// <summary>Tests: the next read returns everything again, as for another computer reading the same List.</summary>
    public void ReadFromStart() { lock (gate) sentAll = false; }

    public ListItem Item(int id) { lock (gate) return items[id]; }
    public IReadOnlyList<ListItem> Items { get { lock (gate) return items.Values.OrderBy(i => i.Id).ToList(); } }
    public IReadOnlyList<ListItem> All { get { lock (gate) return items.Values.ToList(); } }

    /// <summary>Like Graph: dates come back as ISO text, and a choice must be one of the column's choices.</summary>
    private Dictionary<string, object?> Normalize(IReadOnlyDictionary<string, object?> fields)
    {
        var f = new Dictionary<string, object?>();
        foreach (var (k, v) in fields)
        {
            var col = Columns.FirstOrDefault(c => c.Name == k || c.Name + "LookupId" == k)
                ?? throw new ListException($"The List has no column {k}.");
            if (col.ReadOnly) throw new ListException($"{col.DisplayName} can't be changed.");
            if (col.Type == ListColumnType.Choice && v is string s && !col.Choices.Contains(s) && !col.AllowsFillIn)
                throw new ListException($"\"{s}\" isn't a choice for {col.DisplayName}.");
            if (col.Type == ListColumnType.Person && k == col.Name) throw new ListException($"{col.DisplayName} needs a person's LookupId.");
            // like SharePoint: a multi-value column takes a list, and a single-value column doesn't
            if (col.Multi && v is not (null or string[]) || !col.Multi && v is string[])
                throw new ListException("The List couldn't save the change (Microsoft 365 answered 500 generalException). One of the List's columns didn't accept what was sent.");
            f[k] = v switch
            {
                DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                string[] many => string.Join(",", many), // how a multi-person column reads back
                _ => v,
            };
        }
        return f;
    }
}
