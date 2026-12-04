using System.Globalization;
using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Lists;

/// <summary>
/// The "extras" List kept beside the phone log: NEKCA's phone log can't get new columns (and its Additional Follow Up is
/// one line of 255 characters), so what the app adds to a call (later follow-up notes, the appointment, reminders) goes in
/// a second List with one row per call, linked by the phone log row's ID. A row is made only when a call first gets
/// something extra. Columns are found by their internal or shown names:
/// <list type="bullet">
/// <item>CallItemId (number): the phone log row's ID</item>
/// <item>FollowUpNotes (multiple lines of text): later notes, one per line, like "Dec 2 3:04 PM · Pat Example: Called back"</item>
/// <item>Appointment (single line of text): one <see cref="AppointmentTag"/></item>
/// <item>Reminders (multiple lines of text): <see cref="ReminderTag"/> lines, one per person</item>
/// </list>
/// </summary>
public sealed class CallExtrasMap
{
    public const string CallItemIdName = "CallItemId", NotesName = "FollowUpNotes", AppointmentName = "Appointment", RemindersName = "Reminders";

    /// <summary>The columns to create, for Settings and messages: (name, kind in Lists' words).</summary>
    public static readonly (string Name, string Kind)[] Needed =
    [
        (CallItemIdName, "Number, 0 decimal places"),
        (NotesName, "Multiple lines of text, plain text, append changes off"),
        (AppointmentName, "Single line of text"),
        (RemindersName, "Multiple lines of text, plain text, append changes off"),
    ];

    private readonly ListColumn? title, callItemId, notes, appointment, reminders;

    public CallExtrasMap(IReadOnlyList<ListColumn> columns)
    {
        ListColumn? Find(string name) =>
            columns.FirstOrDefault(c => Same(c.Name, name)) ?? columns.FirstOrDefault(c => Same(c.DisplayName, name));
        title = columns.FirstOrDefault(c => c.Name == "Title");
        callItemId = Find(CallItemIdName);
        notes = Find(NotesName);
        appointment = Find(AppointmentName);
        reminders = Find(RemindersName);
        var problems = new List<string>();
        if (callItemId is null) problems.Add($"there's no {CallItemIdName} column (Number)");
        else if (callItemId.Type is not (ListColumnType.Number or ListColumnType.Text)) problems.Add($"{callItemId.DisplayName} is {callItemId.Kind}; make it a Number");
        Check(problems, notes, NotesName, multiLine: true);
        Check(problems, appointment, AppointmentName, multiLine: false);
        Check(problems, reminders, RemindersName, multiLine: true);
        Problems = problems;
    }

    private static void Check(List<string> problems, ListColumn? col, string name, bool multiLine)
    {
        if (col is null) problems.Add($"there's no {name} column ({(multiLine ? "Multiple lines of text" : "Single line of text")})");
        else if (col.ReadOnly || col.Type is not (ListColumnType.Text or ListColumnType.Note)) problems.Add($"{col.DisplayName} is {col.Kind}; make it text");
        else if (multiLine && col.Type == ListColumnType.Text) problems.Add($"{col.DisplayName} is a single line of text; make it \"Multiple lines of text\"");
        else if (col.AppendOnly) problems.Add($"{col.DisplayName} has \"Append changes to existing text\" on; turn it off");
    }

    /// <summary>What's wrong with the List's columns, in plain words (empty: it's ready).</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The phone log row an extras row belongs to (null: not one of ours).</summary>
    public int? CallItemIdOf(ListItem row)
    {
        if (callItemId is null) return null;
        return row[callItemId.Name] switch
        {
            double d when d >= 1 && d == Math.Floor(d) => (int)d,
            int i when i >= 1 => i,
            long l when l is >= 1 and <= int.MaxValue => (int)l,
            string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1 => n,
            _ => null,
        };
    }

    public string Notes(ListItem? row) => Text(row, notes);
    public string AppointmentText(ListItem? row) => Text(row, appointment);
    public string RemindersText(ListItem? row) => Text(row, reminders);

    private static string Text(ListItem? row, ListColumn? col) =>
        row is null || col is null ? "" : Convert.ToString(row[col.Name], CultureInfo.InvariantCulture)?.Trim() ?? "";

    /// <summary>Fields for a new extras row for phone log row <paramref name="itemId"/> (call number <paramref name="number"/>).</summary>
    public Dictionary<string, object?> NewRow(int itemId, int number)
    {
        Ready();
        var f = new Dictionary<string, object?> { [callItemId!.Name] = callItemId.Type == ListColumnType.Number ? itemId : itemId.ToString(CultureInfo.InvariantCulture) };
        if (title is { ReadOnly: false }) f[title.Name] = $"Call #{number}";
        return f;
    }

    /// <summary>Adds a note line to the row's notes.</summary>
    public Dictionary<string, object?> NoteFields(ListItem? row, DateTimeOffset at, string who, string text)
    {
        Ready();
        var existing = Notes(row);
        var line = CallListMap.FormatNote(at, who, text);
        return new() { [notes!.Name] = existing.Length == 0 ? line : existing + "\n" + line };
    }

    public Dictionary<string, object?> AppointmentFields(Appointment? appt)
    {
        Ready();
        var text = appt is null ? "" : AppointmentTag.Format(appt);
        if (text.Length > (appointment!.Type == ListColumnType.Text ? appointment.MaxLength ?? 255 : int.MaxValue))
            throw new ListException("That appointment is too long for the extras List's Appointment column; shorten the place or the people.");
        return new() { [appointment.Name] = text };
    }

    public Dictionary<string, object?> ReminderFields(ListItem? row, string who, Reminder? reminder)
    {
        Ready();
        return new() { [reminders!.Name] = ReminderTag.Set(RemindersText(row), who, reminder) };
    }

    private void Ready()
    {
        if (Problems.Count > 0) throw new ListException(ProblemMessage(Problems));
    }

    public static string ProblemMessage(IReadOnlyList<string> problems) =>
        $"The extras List isn't set up yet: {string.Join("; ", problems)}. (Settings > Call log source lists the columns it needs.)";

    private static bool Same(string? a, string? b) =>
        a is not null && b is not null && Squash(a) == Squash(b);
    private static string Squash(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}

/// <summary>What "Test extras List" found: whether its columns are right and how many rows it has. Never List data.</summary>
public sealed record CallExtrasCheck(IReadOnlyList<string> ColumnProblems, int Rows, string? Problem)
{
    public bool Ok => Problem is null && ColumnProblems.Count == 0;

    public static async Task<CallExtrasCheck> RunAsync(IListClient list, CancellationToken ct = default)
    {
        try
        {
            var map = new CallExtrasMap(await list.GetColumnsAsync(ct));
            var rows = (await list.GetChangesAsync(ct)).Changed.Count;
            return new CallExtrasCheck(map.Problems, rows, null);
        }
        catch (ListException ex) { return new CallExtrasCheck([], 0, ex.Message); }
    }
}
