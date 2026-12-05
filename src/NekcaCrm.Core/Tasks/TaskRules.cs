using System.Globalization;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.Tasks;

/// <summary>How a task's due date reads on its card.</summary>
public enum TaskDueState { None, Later, Soon, Today, Overdue }

/// <summary>
/// The task board's rules: wording, who a task is for, what the board shows and in what order, and every change to a
/// task (each change writes a plain line in the task's history, so anyone can see who did what).
/// </summary>
public static class TaskRules
{
    public const int TitleMax = 200;
    public const int TextMax = 4000;
    /// <summary>Done tasks stay on the board this long, then are only found from their contact or by search.</summary>
    public const int DoneDays = 30;
    /// <summary>"Due soon": within this many days.</summary>
    public const int SoonDays = 3;

    public static IReadOnlyList<TaskLane> Lanes { get; } = Enum.GetValues<TaskLane>();

    public static string Text(TaskLane lane) => lane switch
    {
        TaskLane.ToDo => "To do",
        TaskLane.InProgress => "In progress",
        TaskLane.Waiting => "Waiting on someone",
        TaskLane.Done => "Done",
        _ => lane.ToString(),
    };

    public static string Text(TaskPriority p) => p switch
    {
        TaskPriority.High => "High",
        TaskPriority.Urgent => "Urgent",
        _ => "Normal",
    };

    public static bool Same(TaskPerson p, StaffMember me) =>
        p.Id == me.Id || (p.Email is { Length: > 0 } e && string.Equals(e, me.Email, StringComparison.OrdinalIgnoreCase));

    public static TaskPerson Person(StaffMember s) => new(s.Id, s.Name, s.Email);

    /// <summary>Assigned to <paramref name="me"/>: the task itself, or one of its subtasks that isn't done.</summary>
    public static bool IsMine(WorkTask t, StaffMember me) =>
        t.Assignees.Any(a => Same(a, me)) || t.Subtasks.Any(s => !s.Done && s.AssignedTo is { } a && Same(a, me));

    public static TaskDueState DueState(WorkTask t, DateOnly today) =>
        t.IsDone || t.Due is not { } due ? TaskDueState.None
        : due < today ? TaskDueState.Overdue
        : due == today ? TaskDueState.Today
        : due <= today.AddDays(SoonDays) ? TaskDueState.Soon
        : TaskDueState.Later;

    /// <summary>"Overdue (Dec 3)", "Due today", "Due tomorrow", "Due Fri", "Due Dec 18".</summary>
    public static string DueText(DateOnly due, DateOnly today)
    {
        var c = CultureInfo.InvariantCulture;
        if (due < today) return $"Overdue ({due.ToString("MMM d", c)})";
        if (due == today) return "Due today";
        if (due == today.AddDays(1)) return "Due tomorrow";
        return "Due " + due.ToString(due < today.AddDays(7) ? "ddd" : due.Year == today.Year ? "MMM d" : "MMM d, yyyy", c);
    }

    /// <summary>On the board: every open task, and done ones for <see cref="DoneDays"/> days.</summary>
    public static bool OnBoard(WorkTask t, DateTimeOffset now) => !t.IsDone || (t.DoneAt ?? t.ModifiedAt) >= now.AddDays(-DoneDays);

    public static bool Matches(WorkTask t, TaskFilter f, StaffMember me)
    {
        if (f.Mine && !IsMine(t, me)) return false;
        if (f.MyDepartments && !me.GroupIds.Contains(t.DepartmentId)) return false;
        if (f.DepartmentId is { } d && t.DepartmentId != d) return false;
        if (f.AssigneeId is { } a && t.Assignees.All(p => p.Id != a) && t.Subtasks.All(s => s.AssignedTo?.Id != a)) return false;
        if (f.Search is { } q && !string.IsNullOrWhiteSpace(q))
        {
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var text = $"{t.Number} task {t.Number} {t.Title} {t.Description} {t.ContactName} {t.DepartmentName} {string.Join(' ', t.Assignees.Select(a => a.Name))} {string.Join(' ', t.Subtasks.Select(s => s.Title))}";
            if (!words.All(w => text.Contains(w.TrimStart('#'), StringComparison.OrdinalIgnoreCase))) return false;
        }
        return true;
    }

    /// <summary>
    /// A lane's cards: most urgent first, then the soonest due (no due date last), then oldest. Done: most recently done first.
    /// </summary>
    public static IEnumerable<WorkTask> Order(IEnumerable<WorkTask> tasks) =>
        tasks.OrderBy(t => t.IsDone ? 0 : 1)
            .ThenByDescending(t => t.IsDone ? t.DoneAt ?? t.ModifiedAt : DateTimeOffset.MinValue)
            .ThenByDescending(t => t.Priority)
            .ThenBy(t => t.Due ?? DateOnly.MaxValue)
            .ThenBy(t => t.Number);

    /// <summary>My open tasks that are overdue or due today (the banner), soonest first.</summary>
    public static IReadOnlyList<WorkTask> DueForMe(IEnumerable<WorkTask> tasks, StaffMember me, DateOnly today) =>
        tasks.Where(t => IsMine(t, me) && DueState(t, today) is TaskDueState.Overdue or TaskDueState.Today)
            .OrderBy(t => t.Due).ThenByDescending(t => t.Priority).ThenBy(t => t.Number).ToList();

    // ---------- changes (each returns the changed task; the store saves it) ----------

    public static WorkTask Create(TaskDraft d, StaffMember me, DateTimeOffset now, int number)
    {
        var title = Title(d.Title);
        return new WorkTask
        {
            Number = number,
            Title = title,
            Description = Text(d.Description, "The description"),
            DepartmentId = d.DepartmentId,
            DepartmentName = d.DepartmentId == Guid.Empty ? "" : d.DepartmentName.Trim(),
            Assignees = Distinct(d.Assignees),
            Due = d.Due,
            Priority = d.Priority,
            ContactId = d.ContactId,
            ContactName = d.ContactId is null ? null : d.ContactName?.Trim(),
            CallId = d.CallId,
            CallNumber = d.CallId is null ? null : d.CallNumber,
            Subtasks = d.Subtasks.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => new Subtask(Guid.NewGuid(), Title(s, "A subtask"))).ToList(),
            CreatedAt = now,
            CreatedBy = me.Name,
            CreatedByEmail = me.Email,
            ModifiedAt = now,
        };
    }

    public static WorkTask Update(WorkTask t, TaskDetails d, StaffMember me, DateTimeOffset now)
    {
        var lines = new List<string>();
        var title = Title(d.Title);
        if (title != t.Title) lines.Add($"Renamed it from \"{t.Title}\"");
        var description = Text(d.Description, "The description");
        if (description != t.Description) lines.Add("Changed the description");
        if (d.DepartmentId != t.DepartmentId)
            lines.Add(d.DepartmentId == Guid.Empty ? "Took off the program" : $"Program: {d.DepartmentName.Trim()}");
        var assignees = Distinct(d.Assignees);
        var added = assignees.Where(a => t.Assignees.All(x => x.Id != a.Id)).Select(a => a.Name).ToList();
        var removed = t.Assignees.Where(x => assignees.All(a => a.Id != x.Id)).Select(x => x.Name).ToList();
        if (added.Count > 0) lines.Add("Assigned to " + string.Join(", ", added));
        if (removed.Count > 0) lines.Add("Took off " + string.Join(", ", removed));
        if (d.Due != t.Due) lines.Add(d.Due is { } due ? "Due date: " + due.ToString("ddd MMM d", CultureInfo.InvariantCulture) : "Took off the due date");
        if (d.Priority != t.Priority) lines.Add("Priority: " + Text(d.Priority));
        if (lines.Count == 0) return t;
        return Changed(t with
        {
            Title = title,
            Description = description,
            DepartmentId = d.DepartmentId,
            DepartmentName = d.DepartmentId == Guid.Empty ? "" : d.DepartmentId == t.DepartmentId && d.DepartmentName.Trim().Length == 0 ? t.DepartmentName : d.DepartmentName.Trim(),
            Assignees = assignees,
            Due = d.Due,
            Priority = d.Priority,
        }, me, now, lines);
    }

    public static WorkTask Move(WorkTask t, TaskLane lane, StaffMember me, DateTimeOffset now)
    {
        if (lane == t.Lane) return t;
        var open = t.Subtasks.Count(s => !s.Done);
        var line = $"Moved to {Text(lane)}" + (lane == TaskLane.Done && open > 0 ? $" ({open} subtask{(open == 1 ? "" : "s")} not ticked off)" : "");
        return Changed(t with { Lane = lane, DoneAt = lane == TaskLane.Done ? now : null }, me, now, [line]);
    }

    public static WorkTask AddNote(WorkTask t, string text, StaffMember me, DateTimeOffset now)
    {
        var note = Text(text, "The note");
        if (note.Length == 0) throw new CrmException("Write the note first.");
        return t with { Notes = [.. t.Notes, new TaskNote(Guid.NewGuid(), now, me.Name, note)], ModifiedAt = now };
    }

    public static WorkTask AddSubtask(WorkTask t, string title, TaskPerson? who, StaffMember me, DateTimeOffset now)
    {
        var s = new Subtask(Guid.NewGuid(), Title(title, "A subtask"), AssignedTo: who);
        return Changed(t with { Subtasks = [.. t.Subtasks, s] }, me, now, [$"Added subtask \"{s.Title}\"" + (who is null ? "" : $" for {who.Name}")]);
    }

    public static WorkTask SetSubtaskDone(WorkTask t, Guid subtaskId, bool done, StaffMember me, DateTimeOffset now)
    {
        var s = Subtask(t, subtaskId);
        if (s.Done == done) return t;
        return Changed(t with { Subtasks = t.Subtasks.Select(x => x.Id == subtaskId ? x with { Done = done, DoneAt = done ? now : null } : x).ToList() },
            me, now, [done ? $"Ticked off \"{s.Title}\"" : $"Unticked \"{s.Title}\""]);
    }

    public static WorkTask RemoveSubtask(WorkTask t, Guid subtaskId, StaffMember me, DateTimeOffset now)
    {
        var s = Subtask(t, subtaskId);
        return Changed(t with { Subtasks = t.Subtasks.Where(x => x.Id != subtaskId).ToList() }, me, now, [$"Removed subtask \"{s.Title}\""]);
    }

    /// <summary>Only whoever made a task, or an admin, can delete it (anyone can move it to Done).</summary>
    public static bool CanDelete(WorkTask t, StaffMember me) =>
        me.IsAdmin
        || (t.CreatedByEmail is { Length: > 0 } e ? string.Equals(e, me.Email, StringComparison.OrdinalIgnoreCase)
            : string.Equals(t.CreatedBy.Trim(), me.Name.Trim(), StringComparison.OrdinalIgnoreCase));

    private static Subtask Subtask(WorkTask t, Guid id) =>
        t.Subtasks.FirstOrDefault(s => s.Id == id) ?? throw new CrmException("That subtask isn't on this task any more. Someone may have removed it.");

    private static WorkTask Changed(WorkTask t, StaffMember me, DateTimeOffset now, IEnumerable<string> lines) =>
        t with { ModifiedAt = now, Notes = [.. t.Notes, .. lines.Select(l => new TaskNote(Guid.NewGuid(), now, me.Name, l, IsChange: true))] };

    private static string Title(string? s, string what = "The title")
    {
        var t = (s ?? "").ReplaceLineEndings(" ").Trim();
        if (t.Length == 0) throw new CrmException(what == "The title" ? "Give the task a title, like \"Order coat drive flyers\"." : "Give the subtask a name.");
        if (t.Length > TitleMax) throw new CrmException($"{what} is too long ({t.Length} characters; {TitleMax} at most).");
        return t;
    }

    private static string Text(string? s, string what)
    {
        var t = (s ?? "").Trim();
        if (t.Length > TextMax) throw new CrmException($"{what} is too long ({t.Length} characters; {TextMax} at most).");
        return t;
    }

    private static List<TaskPerson> Distinct(IEnumerable<TaskPerson> people) =>
        people.GroupBy(p => p.Id).Select(g => g.First() with { Name = g.First().Name.Trim() }).ToList();
}
