using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Lists;

/// <summary>The call log's columns, by the names people see in the List.</summary>
public enum CallColumn
{
    CallId, AnsweredBy, ReceivedAt, Department, CallerName, CallerPhone, CallerTown, Reason, RequestedStaff, Status,
    FollowUpNote, FollowedUpBy, AdditionalFollowUp, ServiceLocation, HighImportance, FromVoicemail,
}

/// <summary>
/// Turns rows of the phone log List into calls and back. Columns are found by the names people see ("Call Status"), so a
/// copy of the List with the same columns works without setup. A call's id comes from the row's id, a caller's from
/// their phone number, a department's and location's from the List's choices, so they stay the same between loads.
/// </summary>
public sealed partial class CallListMap
{
    public static readonly IReadOnlyDictionary<CallColumn, string> DisplayNames = new Dictionary<CallColumn, string>
    {
        [CallColumn.CallId] = "Call ID",
        [CallColumn.AnsweredBy] = "Call Answered By",
        [CallColumn.ReceivedAt] = "Call Date and Time",
        [CallColumn.Department] = "Department",
        [CallColumn.CallerName] = "Name of Caller",
        [CallColumn.CallerPhone] = "Caller Phone Number",
        [CallColumn.CallerTown] = "Town of Caller",
        [CallColumn.Reason] = "Reason for Call",
        [CallColumn.RequestedStaff] = "NEKCA Staff Caller Requested",
        [CallColumn.Status] = "Call Status",
        [CallColumn.FollowUpNote] = "Follow Up Note",
        [CallColumn.FollowedUpBy] = "Followed Up By",
        [CallColumn.AdditionalFollowUp] = "Additional Follow Up",
        [CallColumn.ServiceLocation] = "Service Location",
        [CallColumn.HighImportance] = "High Importance",
        [CallColumn.FromVoicemail] = "Originated From a VM",
    };

    /// <summary>Without these the board can't work.</summary>
    public static readonly CallColumn[] Required =
        [CallColumn.ReceivedAt, CallColumn.Department, CallColumn.CallerName, CallColumn.CallerPhone, CallColumn.Reason, CallColumn.Status];

    private readonly Dictionary<CallColumn, ListColumn> columns;
    private readonly IReadOnlyDictionary<int, ListUser> users;
    private readonly IReadOnlyDictionary<int, StaffMember> staffByLookup;

    public IReadOnlyList<string> Missing { get; }
    public IReadOnlyList<StaffGroup> Departments { get; }
    public IReadOnlyList<ServiceLocation> Locations { get; }
    public IReadOnlyList<StaffMember> Staff { get; }

    /// <param name="knownGroups">The app's departments; a List choice with the same name reuses its id.</param>
    /// <param name="knownLocations">The same for service locations.</param>
    /// <param name="isAdmin">Who may change Settings, by email.</param>
    public CallListMap(IReadOnlyList<ListColumn> listColumns, IReadOnlyList<ListUser> siteUsers,
        IReadOnlyList<StaffGroup>? knownGroups = null, IReadOnlyList<ServiceLocation>? knownLocations = null, Func<string?, bool>? isAdmin = null)
    {
        columns = [];
        foreach (var (key, display) in DisplayNames)
        {
            var match = listColumns.FirstOrDefault(c => Same(c.DisplayName, display))
                ?? listColumns.FirstOrDefault(c => Same(c.Name, display));
            if (match is not null) columns[key] = match;
        }
        Missing = Required.Where(r => !columns.ContainsKey(r)).Select(r => DisplayNames[r]).ToList();

        users = siteUsers.GroupBy(u => u.LookupId).ToDictionary(g => g.Key, g => g.First());
        // trial: the List's own permissions decide who sees what, so everyone signed in sees every call
        Staff = siteUsers.Where(u => !string.IsNullOrWhiteSpace(u.Email))
            .Select(u => new StaffMember { Id = StableId("user", u.LookupId.ToString(CultureInfo.InvariantCulture)), Name = u.Name, Email = u.Email, SeesAllCalls = true, IsAdmin = isAdmin?.Invoke(u.Email) ?? false })
            .OrderBy(s => s.Name).ToList();
        staffByLookup = siteUsers.Where(u => !string.IsNullOrWhiteSpace(u.Email))
            .ToDictionary(u => u.LookupId, u => Staff.First(s => s.Id == StableId("user", u.LookupId.ToString(CultureInfo.InvariantCulture))));

        Departments = Choices(CallColumn.Department)
            .Select(choice =>
            {
                var name = Model.Departments.FromListChoice(choice) ?? choice.Trim();
                return knownGroups?.FirstOrDefault(g => Same(g.Name, name)) ?? new StaffGroup(StableId("dept", name), name);
            }).DistinctBy(g => g.Id).ToList();
        Locations = Choices(CallColumn.ServiceLocation)
            .Select(choice => knownLocations?.FirstOrDefault(l => Same(l.Name, choice)) ?? new ServiceLocation(StableId("loc", choice), choice.Trim()))
            .DistinctBy(l => l.Id).ToList();
    }

    public bool Has(CallColumn c) => columns.ContainsKey(c);

    /// <summary>
    /// "Additional Follow Up" is a single line of text (255 characters, no line breaks) on NEKCA's phone log, so the
    /// appointment and later notes share one line, separated by <see cref="AppointmentTag.OneLineSeparator"/>, and
    /// reminders are kept on each computer instead.
    /// </summary>
    public bool AdditionalIsOneLine => columns.GetValueOrDefault(CallColumn.AdditionalFollowUp) is { Type: ListColumnType.Text };
    private string Separator => AdditionalIsOneLine ? AppointmentTag.OneLineSeparator : "\n";

    /// <summary>
    /// The List's "Staff Caller Requested" person column takes only one person ("Allow multiple selections" is off in
    /// Lists), so only the first person picked would be saved.
    /// </summary>
    public bool OnePersonPerCall => columns.GetValueOrDefault(CallColumn.RequestedStaff) is { Type: ListColumnType.Person, Multi: false };
    public ListColumn? Column(CallColumn c) => columns.GetValueOrDefault(c);

    /// <summary>The column a written field belongs to, as people see it ("PersonLookupId" → "Call Answered By").</summary>
    public string DisplayNameOf(string field) =>
        columns.Values.FirstOrDefault(c => c.Name == field || c.Name + "LookupId" == field)?.DisplayName ?? field;

    /// <summary>"Additional Follow Up (multiple lines of text)": the column a written field belongs to, and its kind.</summary>
    public string Describe(string field) =>
        columns.Values.FirstOrDefault(c => c.Name == field || c.Name + "LookupId" == field) is { } col ? $"{col.DisplayName} ({col.Kind})" : field;
    private IReadOnlyList<string> Choices(CallColumn c) => columns.TryGetValue(c, out var col) ? col.Choices : [];

    /// <summary>The signed-in person as a staff member (matched by email).</summary>
    public StaffMember? StaffFor(string? email) =>
        email is null ? null : Staff.FirstOrDefault(s => string.Equals(s.Email, email, StringComparison.OrdinalIgnoreCase));

    // ---------- reading ----------

    /// <summary>A List row as a call and its caller.</summary>
    public CallView Read(ListItem item)
    {
        var name = Text(item, CallColumn.CallerName);
        var phone = Phone.Normalize(Text(item, CallColumn.CallerPhone));
        var town = Text(item, CallColumn.CallerTown);
        var dept = DepartmentFor(Text(item, CallColumn.Department));
        var answeredBy = Person(item, CallColumn.AnsweredBy);
        var followedUpBy = Person(item, CallColumn.FollowedUpBy);
        var received = Date(item, CallColumn.ReceivedAt) ?? item.Modified;

        var notes = new List<CallNote>();
        notes.AddRange(FollowUpNotes(item, followedUpBy, received));
        notes.AddRange(ParseAdditional(item.Id, Text(item, CallColumn.AdditionalFollowUp), received));
        // notes tagged in Follow Up Note and older lines in Additional Follow Up: in the order they were written
        if (notes.Count > 1) notes = [.. notes.Select((n, i) => (n, i)).OrderBy(x => x.n.At).ThenBy(x => x.i).Select(x => x.n)];

        var statusText = Text(item, CallColumn.Status);
        var status = StatusFor(statusText);
        var closed = status is CallStatus.ClosedFirstContact or CallStatus.ClosedFollowUp;
        var (firstName, lastName) = CallRules.SplitName(name);
        var caller = new Contact
        {
            Id = CallerId(phone, name), Kind = ContactKind.Client, FirstName = firstName, LastName = lastName, Phone = phone,
            Address = new Address(Town: town), GroupIds = dept is null ? new HashSet<Guid>() : new HashSet<Guid> { dept.Id },
            CreatedAt = received, UpdatedAt = item.Modified,
        };
        var call = new Call
        {
            Id = CallId(item.Id),
            Number = CallNumber(item),
            ListId = item.Id,
            ContactId = caller.Id,
            DepartmentId = dept?.Id ?? Guid.Empty,
            AnsweredBy = answeredBy ?? Guid.Empty,
            ReceivedAt = received,
            Reason = Text(item, CallColumn.Reason) is { Length: > 0 } r ? r : "(no reason given)",
            RequestedStaffIds = People(item, CallColumn.RequestedStaff),
            Status = status,
            StatusLabel = statusText.Length > 0 ? statusText : null,
            ServiceLocationId = LocationFor(Text(item, CallColumn.ServiceLocation))?.Id,
            HighImportance = Bool(item, CallColumn.HighImportance),
            FromVoicemail = Bool(item, CallColumn.FromVoicemail),
            Notes = notes,
            Appointment = AppointmentTag.Parse(Text(item, CallColumn.AdditionalFollowUp)),
            Reminders = ReminderTag.Parse(Text(item, CallColumn.AdditionalFollowUp)),
            LoggedAt = received,
            UpdatedAt = item.Modified,
            ClosedAt = closed ? item.Modified : null,
            ClosedBy = closed ? (followedUpBy ?? answeredBy) : null,
        };
        return new CallView(call, caller);
    }

    private int CallNumber(ListItem item) =>
        Has(CallColumn.CallId) && item[columns[CallColumn.CallId].Name] is { } v
            && int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n : item.Id;

    /// <summary>
    /// Departments rows use that aren't (any longer) among the column's choices, e.g. on old calls: kept as retired
    /// departments so cards show the List's own wording instead of "Unknown".
    /// </summary>
    public IReadOnlyList<StaffGroup> OtherDepartments(IEnumerable<ListItem> items) =>
        items.Select(i => DepartmentFor(Text(i, CallColumn.Department))).OfType<StaffGroup>()
            .Where(g => Departments.All(d => d.Id != g.Id)).DistinctBy(g => g.Id).Select(g => g with { Retired = true }).ToList();

    private StaffGroup? DepartmentFor(string choice) =>
        choice.Length == 0 ? null
        : Departments.FirstOrDefault(d => Same(d.Name, Model.Departments.FromListChoice(choice) ?? choice))
            ?? new StaffGroup(StableId("dept", choice), choice);

    private ServiceLocation? LocationFor(string choice) =>
        choice.Length == 0 ? null : Locations.FirstOrDefault(l => Same(l.Name, choice)) ?? new ServiceLocation(StableId("loc", choice), choice);

    /// <summary>
    /// The app's own idea of a List status, used for "is it closed" (how long it stays on the board) and the contact's
    /// call history. The board itself shows the List's statuses as they are (<see cref="Call.StatusLabel"/>).
    /// </summary>
    public static CallStatus StatusFor(string choice)
    {
        var c = Squash(choice);
        if (c.Contains("firstcontact")) return CallStatus.ClosedFirstContact;
        if (c.Contains("closed") || c.Contains("done") || c.Contains("complete")) return CallStatus.ClosedFollowUp;
        if (c.Contains("progress")) return CallStatus.InProgress;
        return CallStatus.AttentionNeeded;
    }

    /// <summary>
    /// The status a new call starts in: the List's "Attention Needed" (by whatever spelling), else its first open status,
    /// else its first.
    /// </summary>
    public static string? NewCallStatus(IReadOnlyList<string> choices) =>
        choices.FirstOrDefault(s => Squash(s).Contains("attention"))
        ?? choices.FirstOrDefault(s => StatusFor(s) is not (CallStatus.ClosedFirstContact or CallStatus.ClosedFollowUp))
        ?? choices.FirstOrDefault();

    /// <summary>The List's Call Status choices, in the List's order.</summary>
    public IReadOnlyList<string> StatusChoices => Choices(CallColumn.Status);

    /// <summary>The List's own spelling of <paramref name="status"/>, or null if it isn't one of its choices.</summary>
    public string? StatusChoice(string status) => StatusChoices.FirstOrDefault(c => Same(c, status));

    /// <summary>The List's choice closest to one of the app's statuses (for the logger's defaults and older code paths).</summary>
    public string? ChoiceFor(CallStatus status) => StatusChoices.FirstOrDefault(c => StatusFor(c) == status)
        ?? (status == CallStatus.ClosedFirstContact ? StatusChoices.FirstOrDefault(c => StatusFor(c) == CallStatus.ClosedFollowUp) : null);

    private string Text(ListItem item, CallColumn c) =>
        columns.TryGetValue(c, out var col) && item[col.Name] is { } v ? (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim() : "";

    private bool Bool(ListItem item, CallColumn c) =>
        columns.TryGetValue(c, out var col) && item[col.Name] switch
        {
            bool b => b,
            string s => Squash(s) is "yes" or "true" or "1",
            double d => d != 0,
            _ => false,
        };

    private DateTimeOffset? Date(ListItem item, CallColumn c) =>
        columns.TryGetValue(c, out var col) ? item[col.Name] switch
        {
            DateTimeOffset d => d,
            DateTime d => new DateTimeOffset(d),
            string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) => d,
            _ => null,
        } : null;

    /// <summary>A person column (or a text column holding a name) as a staff id.</summary>
    /// <summary>Lookup ids from a person field: one ("13"), or several (a multi-person column).</summary>
    private static IEnumerable<int> LookupIds(object? raw) => raw switch
    {
        null => [],
        int i => [i],
        double d => [(int)d],
        string s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (int?)null).OfType<int>(),
        System.Collections.IEnumerable many => many.Cast<object?>().SelectMany(LookupIds),
        _ => [],
    };

    /// <summary>Everyone in a person column (several, if the List allows it); names in a text column, separated by ";".</summary>
    private IReadOnlyList<Guid> People(ListItem item, CallColumn c)
    {
        if (!columns.TryGetValue(c, out var col)) return [];
        if (col.Type == ListColumnType.Person)
            return LookupIds(item[col.Name + "LookupId"])
                .Select(id => staffByLookup.TryGetValue(id, out var s) ? s.Id : StableId("user", id.ToString(CultureInfo.InvariantCulture)))
                .Distinct().ToList();
        return Text(item, c).Split(';', ',').Select(n => n.Trim()).Where(n => n.Length > 0)
            .Select(n => Staff.FirstOrDefault(s => Same(s.Name, n) || Same(s.Email, n))?.Id).OfType<Guid>().Distinct().ToList();
    }

    /// <summary>
    /// Several people in one column: all of them if the List's column allows several, otherwise the first; in a text
    /// column, their names separated by "; ".
    /// </summary>
    private void SetPeople(Dictionary<string, object?> f, CallColumn c, IReadOnlyList<Guid> people)
    {
        if (!Writable(c, out var col)) return;
        if (col.Type == ListColumnType.Person)
        {
            var ids = people.Select(LookupFor).OfType<int>().Distinct().Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
            if (ids.Length == 0) return;
            f[col.Name + "LookupId"] = col.Multi ? ids : ids[0];
        }
        else f[col.Name] = string.Join("; ", people.Select(NameOf));
    }

    private Guid? Person(ListItem item, CallColumn c)
    {
        if (!columns.TryGetValue(c, out var col)) return null;
        if (col.Type == ListColumnType.Person)
        {
            var raw = item[col.Name + "LookupId"];
            var id = raw switch { int i => i, double d => (int)d, string s when int.TryParse(s, out var i) => i, _ => (int?)null };
            return id is { } lookup && staffByLookup.TryGetValue(lookup, out var s2) ? s2.Id
                : id is { } other ? StableId("user", other.ToString(CultureInfo.InvariantCulture)) : null;
        }
        var text = Text(item, c);
        return text.Length == 0 ? null : Staff.FirstOrDefault(s => Same(s.Name, text) || Same(s.Email, text))?.Id;
    }

    // ---------- notes ----------

    /// <summary>
    /// The notes in "Follow Up Note": tagged ones (<see cref="NoteTag"/>), oldest first, after any untagged text (the
    /// note written in Lists or before the app tagged them, by whoever "Followed Up By" says).
    /// </summary>
    private IEnumerable<CallNote> FollowUpNotes(ListItem item, Guid? followedUpBy, DateTimeOffset received)
    {
        var (tagged, other) = NoteTag.Parse(Text(item, CallColumn.FollowUpNote));
        if (other is not null)
            yield return new CallNote(StableId("note", $"{item.Id}/0"), tagged.Count == 0 ? followedUpBy ?? Guid.Empty : Guid.Empty, tagged.Count == 0 ? item.Modified : received, other);
        // written newest first; the note number counts from the oldest, so a note keeps its id as more are added
        var i = 0;
        foreach (var n in tagged.Reverse())
        {
            var at = n.At == DateTime.MinValue ? received : new DateTimeOffset(n.At, received.ToLocalTime().Offset);
            yield return new CallNote(StableId("note", $"{item.Id}/f{i++}"), Staff.FirstOrDefault(s => Same(s.Name, n.Who))?.Id ?? StableId("name", n.Who), at, n.Text);
        }
    }

    /// <summary>Follow Up Note is a single line of text (255 characters), so notes are separated by spaces and soon fill it.</summary>
    public bool FollowUpNoteIsOneLine => columns.GetValueOrDefault(CallColumn.FollowUpNote) is { Type: ListColumnType.Text };

    /// <summary>"Dec 2 3:04 PM · Pat Example: Called back" — one line per note after the first, in "Additional Follow Up".</summary>
    [GeneratedRegex(@"^(?<when>[A-Z][a-z]{2} \d{1,2} \d{1,2}:\d{2} [AP]M) · (?<who>[^:]{1,80}): (?<text>.*)$")]
    private static partial Regex NoteLine();

    public static string FormatNote(DateTimeOffset at, string who, string text) =>
        $"{at.ToLocalTime().ToString("MMM d h:mm tt", CultureInfo.InvariantCulture)} · {who}: {text.ReplaceLineEndings(" ").Trim()}";

    /// <summary>The staff member who wrote a note kept in the app's database (by email, then name).</summary>
    public Guid StaffIdFor(string name, string? email) =>
        (email is not null ? Staff.FirstOrDefault(s => Same(s.Email, email)) : null)?.Id
        ?? Staff.FirstOrDefault(s => Same(s.Name, name))?.Id
        ?? StableId("name", name.Trim());

    private IEnumerable<CallNote> ParseAdditional(int itemId, string text, DateTimeOffset received)
    {
        if (text.Length == 0) yield break;
        var i = 1;
        var pending = new List<(DateTimeOffset At, Guid By, StringBuilder Text)>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n').SelectMany(l => l.Split('¦')))
        {
            var line = raw.Trim();
            if (line.Length == 0 || AppointmentTag.IsTag(line) || ReminderTag.IsTag(line)) continue;
            var m = NoteLine().Match(line);
            if (m.Success)
            {
                var at = DateTime.TryParseExact(m.Groups["when"].Value, "MMM d h:mm tt", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? NearestYear(d, received) : received;
                var who = m.Groups["who"].Value.Trim();
                var by = Staff.FirstOrDefault(s => Same(s.Name, who))?.Id ?? StableId("name", who);
                pending.Add((at, by, new StringBuilder(m.Groups["text"].Value)));
            }
            else if (pending.Count > 0) pending[^1].Text.Append(' ').Append(line);
            else pending.Add((received, Guid.Empty, new StringBuilder(line)));
        }
        foreach (var p in pending) yield return new CallNote(StableId("note", $"{itemId}/{i++}"), p.By, p.At, p.Text.ToString());
    }

    /// <summary>The note line has no year: use the one that puts it closest after the call came in.</summary>
    private static DateTimeOffset NearestYear(DateTime noYear, DateTimeOffset received)
    {
        var local = received.ToLocalTime();
        var guess = new DateTimeOffset(new DateTime(local.Year, noYear.Month, Math.Min(noYear.Day, DateTime.DaysInMonth(local.Year, noYear.Month)), noYear.Hour, noYear.Minute, 0), local.Offset);
        return guess < local.AddDays(-1) ? guess.AddYears(1) : guess;
    }

    // ---------- writing ----------

    /// <summary>Fields for a new row.</summary>
    public Dictionary<string, object?> NewItem(CallEntry entry, Contact? caller, StaffMember me, DateTimeOffset now, int? lookupForMe)
    {
        var f = new Dictionary<string, object?>();
        Set(f, CallColumn.ReceivedAt, (entry.ReceivedAt ?? now).ToUniversalTime());
        Set(f, CallColumn.CallerName, caller?.DisplayName ?? entry.CallerName.Trim());
        Set(f, CallColumn.CallerPhone, Phone.Format(caller?.Phone ?? Phone.Normalize(entry.Phone)));
        var town = caller?.Address.Town is { Length: > 0 } t ? t : entry.Town.Trim();
        if (town.Length > 0) SetChoiceOrText(f, CallColumn.CallerTown, town);
        SetDepartment(f, entry.DepartmentId);
        Set(f, CallColumn.Reason, entry.Reason.Trim());
        // the List has no details column, so details ride along with the reason
        if (!string.IsNullOrWhiteSpace(entry.Details)) Set(f, CallColumn.Reason, $"{entry.Reason.Trim()} — {entry.Details.Trim()}");
        SetPerson(f, CallColumn.AnsweredBy, lookupForMe, me.Name);
        if (entry.RequestedStaffIds.Count > 0) SetPeople(f, CallColumn.RequestedStaff, entry.RequestedStaffIds);
        if (entry.StatusLabel is { } label) SetStatus(f, label);
        else SetStatus(f, entry.Status);
        if (entry.ServiceLocationId is { } loc && Locations.FirstOrDefault(l => l.Id == loc) is { } l) SetChoiceOrText(f, CallColumn.ServiceLocation, l.Name);
        Set(f, CallColumn.HighImportance, entry.HighImportance);
        Set(f, CallColumn.FromVoicemail, entry.FromVoicemail);
        return f;
    }

    /// <summary>Fields that set a call's status to the List's choice nearest <paramref name="status"/>.</summary>
    public Dictionary<string, object?> StatusFields(CallStatus status)
    {
        var f = new Dictionary<string, object?>();
        SetStatus(f, status);
        return f;
    }

    /// <summary>Fields that set a call's status to exactly one of the List's choices.</summary>
    public Dictionary<string, object?> StatusFields(string status)
    {
        var f = new Dictionary<string, object?>();
        SetStatus(f, status);
        return f;
    }

    /// <summary>
    /// Fields after adding a note: it goes at the top of "Follow Up Note" (<see cref="NoteTag"/>), and "Followed Up By"
    /// is set. A List without "Follow Up Note" gets it as a line in "Additional Follow Up" instead.
    /// </summary>
    public Dictionary<string, object?> NoteFields(ListItem item, Call call, StaffMember me, int? lookupForMe, DateTimeOffset now, string text)
    {
        var f = new Dictionary<string, object?>();
        if (columns.TryGetValue(CallColumn.FollowUpNote, out var col))
        {
            var fix = "In Lists, the column's settings would need \"Multiple lines of text\" (plain text) with \"Append changes to existing text\" off.";
            if (col.ReadOnly || col.Type is not (ListColumnType.Text or ListColumnType.Note))
                throw new ListException($"The List's \"{col.DisplayName}\" column is {col.Kind}, so the app can't add notes to it. {fix}");
            if (col.AppendOnly)
                throw new ListException($"The List's \"{col.DisplayName}\" column has \"Append changes to existing text\" on, so the app can't add notes to it. {fix}");
            var value = NoteTag.Prepend(Text(item, CallColumn.FollowUpNote), now.ToLocalTime().DateTime, me.Name, text, FollowUpNoteIsOneLine ? " " : "\n");
            if (FollowUpNoteIsOneLine && value.Length > (col.MaxLength ?? 255))
                throw new ListException($"The List's \"{col.DisplayName}\" column is full: it holds {col.MaxLength ?? 255} characters and this note would make it {value.Length}. "
                    + "Shorten the note, or what's there in Lists.");
            f[col.Name] = value;
            SetPerson(f, CallColumn.FollowedUpBy, lookupForMe, me.Name);
            return f;
        }
        var lines = call.Notes.Select(n => FormatNote(n.At, NameOf(n.By), n.Text)).Append(FormatNote(now, me.Name, text));
        // the appointment and reminder lines live in the same field: keep them
        var notes = string.Join(Separator, lines);
        if (!AdditionalIsOneLine) notes = ReminderTag.Put(notes, call.Reminders);
        SetLines(f, "follow-up notes", AppointmentTag.Set(notes, call.Appointment, Separator));
        SetPerson(f, CallColumn.FollowedUpBy, lookupForMe, me.Name);
        return f;
    }

    /// <summary>Marks who followed up last (when the note itself goes to the extras List).</summary>
    public Dictionary<string, object?> FollowedUpByFields(int? lookupForMe, string name)
    {
        var f = new Dictionary<string, object?>();
        SetPerson(f, CallColumn.FollowedUpBy, lookupForMe, name);
        return f;
    }

    /// <summary>Sets or clears the appointment line in "Additional Follow Up", leaving the rest of the field as it is.</summary>
    public Dictionary<string, object?> AppointmentFields(ListItem item, Appointment? appointment)
    {
        if (!Has(CallColumn.AdditionalFollowUp))
            throw new ListException("The List has no \"Additional Follow Up\" column to keep appointments in.");
        var f = new Dictionary<string, object?>();
        SetLines(f, "appointments", AppointmentTag.Set(Text(item, CallColumn.AdditionalFollowUp), appointment, Separator));
        return f;
    }

    /// <summary>Sets or clears <paramref name="who"/>'s reminder line in "Additional Follow Up", leaving the rest as it is.</summary>
    public Dictionary<string, object?> ReminderFields(ListItem item, string who, Reminder? reminder)
    {
        var f = new Dictionary<string, object?>();
        SetLines(f, "reminders", ReminderTag.Set(Text(item, CallColumn.AdditionalFollowUp), who, reminder));
        return f;
    }

    /// <summary>
    /// Writes several lines (notes, appointment, reminders) to "Additional Follow Up", or says plainly why the List's
    /// column can't take them, instead of SharePoint's bare "Invalid request".
    /// </summary>
    private void SetLines(Dictionary<string, object?> f, string what, string text)
    {
        if (!columns.TryGetValue(CallColumn.AdditionalFollowUp, out var col))
            throw new ListException($"The List has no \"Additional Follow Up\" column to keep {what} in.");
        var fix = $"In Lists, open the column's settings and make it \"Multiple lines of text\" (plain text) with \"Append changes to existing text\" off.";
        if (col.ReadOnly || col.Type is not (ListColumnType.Text or ListColumnType.Note))
            throw new ListException($"The List's \"{col.DisplayName}\" column is {col.Kind}, so it can't hold {what}. {fix}");
        if (col.Type == ListColumnType.Text && text.Contains('\n'))
            throw new ListException($"The List's \"{col.DisplayName}\" column is a {col.Kind}, so it can't hold {what}. {fix}");
        if (col.Type == ListColumnType.Text && text.Length > (col.MaxLength ?? 255))
            throw new ListException($"The List's \"{col.DisplayName}\" column is full: it holds {col.MaxLength ?? 255} characters and this would make it {text.Length}. "
                + "Shorten what's there in Lists (or the note), or ask the List's owner to make it \"Multiple lines of text\".");
        if (col.AppendOnly)
            throw new ListException($"The List's \"{col.DisplayName}\" column has \"Append changes to existing text\" on, so the app can't keep {what} in it. {fix}");
        f[col.Name] = text;
    }

    public Dictionary<string, object?> DetailFields(IReadOnlyList<Guid> requestedStaffIds, bool highImportance, bool fromVoicemail, Guid? serviceLocationId)
    {
        var f = new Dictionary<string, object?>();
        if (requestedStaffIds.Count > 0) SetPeople(f, CallColumn.RequestedStaff, requestedStaffIds);
        else if (Has(CallColumn.RequestedStaff)) Clear(f, CallColumn.RequestedStaff);
        Set(f, CallColumn.HighImportance, highImportance);
        Set(f, CallColumn.FromVoicemail, fromVoicemail);
        if (serviceLocationId is { } loc && Locations.FirstOrDefault(l => l.Id == loc) is { } l) SetChoiceOrText(f, CallColumn.ServiceLocation, l.Name);
        else if (serviceLocationId is null && Has(CallColumn.ServiceLocation)) Clear(f, CallColumn.ServiceLocation);
        return f;
    }

    public int? LookupFor(Guid staffId) => staffByLookup.FirstOrDefault(kv => kv.Value.Id == staffId) is { Value: not null } kv ? kv.Key : null;
    public int? LookupForEmail(string? email) =>
        email is null ? null : users.Values.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase))?.LookupId;

    private string NameOf(Guid staffId) => Staff.FirstOrDefault(s => s.Id == staffId)?.Name ?? "Someone";

    /// <summary>A column of a kind the call log doesn't know how to fill (location, lookup, hyperlink...): left alone.</summary>
    private bool Writable(CallColumn c, out ListColumn col) =>
        columns.TryGetValue(c, out col!) && !col.ReadOnly && col.Type != ListColumnType.Other;

    private void Set(Dictionary<string, object?> f, CallColumn c, object? value)
    {
        if (!Writable(c, out var col)) return;
        f[col.Name] = col.Type switch
        {
            ListColumnType.Boolean => value,
            ListColumnType.Choice when value is bool b => ChoiceFor(col, b ? "Yes" : "No"),
            ListColumnType.Text or ListColumnType.Note when value is bool b => b ? "Yes" : "No",
            _ => value,
        };
    }

    private void Clear(Dictionary<string, object?> f, CallColumn c)
    {
        var col = columns[c];
        f[col.Type == ListColumnType.Person ? col.Name + "LookupId" : col.Name] = null;
    }

    private void SetDepartment(Dictionary<string, object?> f, Guid departmentId)
    {
        if (!columns.TryGetValue(CallColumn.Department, out var col)) return;
        var dept = Departments.FirstOrDefault(d => d.Id == departmentId) ?? throw new ListException("That department isn't one of the List's choices.");
        f[col.Name] = col.Choices.FirstOrDefault(ch => Same(Model.Departments.FromListChoice(ch) ?? ch, dept.Name)) ?? dept.Name;
    }

    private void SetChoiceOrText(Dictionary<string, object?> f, CallColumn c, string value)
    {
        if (!Writable(c, out var col)) return;
        if (col.Type == ListColumnType.Choice)
        {
            var choice = col.Choices.FirstOrDefault(ch => Same(ch, value));
            if (choice is null && !col.AllowsFillIn)
                throw new ListException($"\"{value}\" isn't one of the choices for {col.DisplayName} in the List.");
            f[col.Name] = choice ?? value;
        }
        else f[col.Name] = value;
    }

    private static string? ChoiceFor(ListColumn col, string value) => col.Choices.FirstOrDefault(ch => Same(ch, value)) ?? value;

    private void SetStatus(Dictionary<string, object?> f, CallStatus status)
    {
        if (!columns.TryGetValue(CallColumn.Status, out var col)) return;
        f[col.Name] = ChoiceFor(status) ?? (col.Choices.Count > 0
            ? throw new ListException($"The List's Call Status has no choice for \"{CallRules.Text(status)}\".")
            : CallRules.Text(status));
    }

    private void SetStatus(Dictionary<string, object?> f, string status)
    {
        if (!columns.TryGetValue(CallColumn.Status, out var col)) return;
        f[col.Name] = col.Choices.Count == 0 ? status.Trim()
            : StatusChoice(status) ?? throw new ListException($"\"{status}\" isn't one of the List's Call Status choices.");
    }

    private void SetPerson(Dictionary<string, object?> f, CallColumn c, int? lookupId, string? name)
    {
        if (!Writable(c, out var col)) return;
        if (col.Type == ListColumnType.Person)
        {
            // a person the site doesn't know can't go in a person column; leave it rather than fail the call
            if (lookupId is { } id) f[col.Name + "LookupId"] = id.ToString(CultureInfo.InvariantCulture);
        }
        else if (name is not null) f[col.Name] = name;
    }

    // ---------- ids ----------

    public static Guid CallId(int itemId) => StableId("call", itemId.ToString(CultureInfo.InvariantCulture));
    public static int? ItemId(Call call) => call.ListId;

    /// <summary>Callers are told apart by phone number (or by name when there is none).</summary>
    public static Guid CallerId(string? phone, string name) => phone is not null ? StableId("phone", phone) : StableId("caller", Squash(name));

    public static Guid StableId(string kind, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"nekca-crm-list/{kind}/{key.ToLowerInvariant()}"));
        hash[7] = (byte)((hash[7] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16));
    }

    private static bool Same(string? a, string? b) => a is not null && b is not null && Squash(a) == Squash(b);
    private static string Squash(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
