namespace NekcaCrm.Core.Tasks;

/// <summary>
/// The task board's lanes (Steve, Dec 2026: one set for everyone, filtered by program). Stored by name, so the order
/// here is only the board's left-to-right order.
/// </summary>
public enum TaskLane { ToDo, InProgress, Waiting, Done }

public enum TaskPriority { Normal, High, Urgent }

/// <summary>A staff member on a task: kept by id and name (and email when known), so a task still says who if the staff list changes.</summary>
public sealed record TaskPerson(Guid Id, string Name, string? Email = null);

/// <summary>A step inside a task (Steve: subtasks yes), ticked off on its own, optionally someone's.</summary>
public sealed record Subtask(Guid Id, string Title, bool Done = false, TaskPerson? AssignedTo = null, DateTimeOffset? DoneAt = null);

/// <summary>A note on a task, or (<paramref name="IsChange"/>) a line the app wrote when someone changed it ("Moved to Done").</summary>
public sealed record TaskNote(Guid Id, DateTimeOffset At, string ByName, string Text, bool IsChange = false);

/// <summary>
/// A piece of work tracked through the task board, like a Jira card (Steve, Dec 2026). Everyone sees every task for now.
/// It can be linked to a contact and a call it came from, or to nothing (internal work). Follow-ups stay a separate thing.
/// </summary>
public sealed record WorkTask
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>"Task 12": numbered by the store, starting at 1.</summary>
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public TaskLane Lane { get; init; } = TaskLane.ToDo;
    public TaskPriority Priority { get; init; } = TaskPriority.Normal;
    /// <summary>The program (department) it belongs to; <see cref="Guid.Empty"/> for none.</summary>
    public Guid DepartmentId { get; init; }
    /// <summary>The program's name when it was set (shown if the department list changes).</summary>
    public string DepartmentName { get; init; } = "";
    public IReadOnlyList<TaskPerson> Assignees { get; init; } = [];
    public DateOnly? Due { get; init; }
    public Guid? ContactId { get; init; }
    public string? ContactName { get; init; }
    public Guid? CallId { get; init; }
    public int? CallNumber { get; init; }
    public IReadOnlyList<Subtask> Subtasks { get; init; } = [];
    /// <summary>Notes and change lines, oldest first.</summary>
    public IReadOnlyList<TaskNote> Notes { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
    public string? CreatedByEmail { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
    /// <summary>When it went to Done (null while open).</summary>
    public DateTimeOffset? DoneAt { get; init; }

    public bool IsDone => Lane == TaskLane.Done;
}

/// <summary>What's typed on "New task" (and what a call or contact fills in for "Make a task").</summary>
public sealed record TaskDraft
{
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public Guid DepartmentId { get; init; }
    public string DepartmentName { get; init; } = "";
    public IReadOnlyList<TaskPerson> Assignees { get; init; } = [];
    public DateOnly? Due { get; init; }
    public TaskPriority Priority { get; init; } = TaskPriority.Normal;
    public Guid? ContactId { get; init; }
    public string? ContactName { get; init; }
    public Guid? CallId { get; init; }
    public int? CallNumber { get; init; }
    public IReadOnlyList<string> Subtasks { get; init; } = [];
}

/// <summary>The fields changed together from the task panel.</summary>
public sealed record TaskDetails(string Title, string Description, Guid DepartmentId, string DepartmentName, IReadOnlyList<TaskPerson> Assignees, DateOnly? Due, TaskPriority Priority);

/// <summary>Which tasks the board shows. Everyone may see every task; these only narrow it.</summary>
public sealed record TaskFilter
{
    /// <summary>Assigned to me (the task, or one of its subtasks).</summary>
    public bool Mine { get; init; }
    /// <summary>In one of my departments (programs), like "My departments" on the call board.</summary>
    public bool MyDepartments { get; init; }
    public Guid? DepartmentId { get; init; }
    public Guid? AssigneeId { get; init; }
    public string? Search { get; init; }
}
