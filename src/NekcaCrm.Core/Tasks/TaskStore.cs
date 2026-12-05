using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.Tasks;

/// <summary>
/// Where tasks are kept: Azure SQL (NekcaCrm.SqlStore, the <c>tasks</c> schema) when Settings has a database, in memory
/// otherwise (the preview and tests). Everyone may see and change every task for now (Steve, Dec 2026); only deleting is
/// limited (<see cref="TaskRules.CanDelete"/>). Failures are <see cref="CrmException"/>s with a message that's safe to show.
/// </summary>
public interface ITaskStore
{
    /// <summary>False when tasks are only kept while the app is open (no database set in Settings).</summary>
    bool Saved { get; }
    /// <summary>Every open task, and tasks done since <paramref name="doneSince"/>.</summary>
    Task<IReadOnlyList<WorkTask>> GetBoardAsync(DateTimeOffset doneSince, CancellationToken ct = default);
    Task<WorkTask?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>A contact's tasks (open and done), newest first.</summary>
    Task<IReadOnlyList<WorkTask>> GetForContactAsync(Guid contactId, CancellationToken ct = default);
    Task<WorkTask> CreateAsync(StaffMember me, TaskDraft draft, CancellationToken ct = default);
    Task<WorkTask> UpdateAsync(StaffMember me, Guid id, TaskDetails details, CancellationToken ct = default);
    Task<WorkTask> MoveAsync(StaffMember me, Guid id, TaskLane lane, CancellationToken ct = default);
    Task<WorkTask> AddNoteAsync(StaffMember me, Guid id, string text, CancellationToken ct = default);
    Task<WorkTask> AddSubtaskAsync(StaffMember me, Guid id, string title, TaskPerson? assignTo = null, CancellationToken ct = default);
    Task<WorkTask> SetSubtaskDoneAsync(StaffMember me, Guid id, Guid subtaskId, bool done, CancellationToken ct = default);
    Task<WorkTask> RemoveSubtaskAsync(StaffMember me, Guid id, Guid subtaskId, CancellationToken ct = default);
    /// <summary>Whoever made it, or an admin.</summary>
    Task DeleteAsync(StaffMember me, Guid id, CancellationToken ct = default);
}

/// <summary>
/// Every change is read, changed by <see cref="TaskRules"/> and written back in one step (<see cref="ChangeAsync"/>), so
/// the in-memory and SQL stores behave the same.
/// </summary>
public abstract class TaskStoreBase(TimeProvider? clock) : ITaskStore
{
    protected TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    protected const string Gone = "That task isn't there any more. Someone may have deleted it.";

    public abstract bool Saved { get; }
    public abstract Task<IReadOnlyList<WorkTask>> GetBoardAsync(DateTimeOffset doneSince, CancellationToken ct = default);
    public abstract Task<WorkTask?> GetAsync(Guid id, CancellationToken ct = default);
    public abstract Task<IReadOnlyList<WorkTask>> GetForContactAsync(Guid contactId, CancellationToken ct = default);

    /// <summary>Saves a new task, giving it the next number (<paramref name="make"/> is called with it).</summary>
    protected abstract Task<WorkTask> InsertAsync(Func<int, WorkTask> make, CancellationToken ct);
    /// <summary>Reads the task, applies <paramref name="change"/> and saves the result, with nobody else changing it in between.</summary>
    protected abstract Task<WorkTask> ChangeAsync(Guid id, Func<WorkTask, WorkTask> change, CancellationToken ct);
    protected abstract Task RemoveAsync(Guid id, CancellationToken ct);

    private DateTimeOffset Now => Clock.GetUtcNow();

    public Task<WorkTask> CreateAsync(StaffMember me, TaskDraft draft, CancellationToken ct = default)
    {
        TaskRules.Create(draft, me, Now, 1); // check it before taking a number
        return InsertAsync(n => TaskRules.Create(draft, me, Now, n), ct);
    }

    public Task<WorkTask> UpdateAsync(StaffMember me, Guid id, TaskDetails details, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.Update(t, details, me, Now), ct);

    public Task<WorkTask> MoveAsync(StaffMember me, Guid id, TaskLane lane, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.Move(t, lane, me, Now), ct);

    public Task<WorkTask> AddNoteAsync(StaffMember me, Guid id, string text, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.AddNote(t, text, me, Now), ct);

    public Task<WorkTask> AddSubtaskAsync(StaffMember me, Guid id, string title, TaskPerson? assignTo = null, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.AddSubtask(t, title, assignTo, me, Now), ct);

    public Task<WorkTask> SetSubtaskDoneAsync(StaffMember me, Guid id, Guid subtaskId, bool done, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.SetSubtaskDone(t, subtaskId, done, me, Now), ct);

    public Task<WorkTask> RemoveSubtaskAsync(StaffMember me, Guid id, Guid subtaskId, CancellationToken ct = default) =>
        ChangeAsync(id, t => TaskRules.RemoveSubtask(t, subtaskId, me, Now), ct);

    public async Task DeleteAsync(StaffMember me, Guid id, CancellationToken ct = default)
    {
        var t = await GetAsync(id, ct) ?? throw new CrmException(Gone);
        if (!TaskRules.CanDelete(t, me)) throw new CrmException($"Only {t.CreatedBy} (who made it) or an admin can delete this task. Anyone can move it to Done.");
        await RemoveAsync(id, ct);
    }
}

/// <summary>Tasks in memory (the preview, tests, and the app when no database is set): nothing is saved.</summary>
public sealed class InMemoryTaskStore(TimeProvider? clock = null) : TaskStoreBase(clock)
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, WorkTask> tasks = [];
    private int last;

    public override bool Saved => false;

    /// <summary>Tests: make every call fail, as if the database couldn't be reached.</summary>
    public string? FailWith { get; set; }

    private void Ready()
    {
        if (FailWith is { } f) throw new CrmException(f);
    }

    /// <summary>Puts a task in as it is (made-up tasks for the preview).</summary>
    public WorkTask Add(WorkTask t)
    {
        lock (gate)
        {
            if (t.Number == 0) t = t with { Number = last + 1 };
            last = Math.Max(last, t.Number);
            tasks[t.Id] = t;
            return t;
        }
    }

    public override Task<IReadOnlyList<WorkTask>> GetBoardAsync(DateTimeOffset doneSince, CancellationToken ct = default)
    {
        Ready();
        lock (gate)
            return Task.FromResult<IReadOnlyList<WorkTask>>(tasks.Values.Where(t => !t.IsDone || (t.DoneAt ?? t.ModifiedAt) >= doneSince).OrderBy(t => t.Number).ToList());
    }

    public override Task<WorkTask?> GetAsync(Guid id, CancellationToken ct = default)
    {
        Ready();
        lock (gate) return Task.FromResult(tasks.GetValueOrDefault(id));
    }

    public override Task<IReadOnlyList<WorkTask>> GetForContactAsync(Guid contactId, CancellationToken ct = default)
    {
        Ready();
        lock (gate)
            return Task.FromResult<IReadOnlyList<WorkTask>>(tasks.Values.Where(t => t.ContactId == contactId).OrderByDescending(t => t.CreatedAt).ToList());
    }

    protected override Task<WorkTask> InsertAsync(Func<int, WorkTask> make, CancellationToken ct)
    {
        Ready();
        lock (gate)
        {
            var t = make(last + 1);
            last = t.Number;
            tasks[t.Id] = t;
            return Task.FromResult(t);
        }
    }

    protected override Task<WorkTask> ChangeAsync(Guid id, Func<WorkTask, WorkTask> change, CancellationToken ct)
    {
        Ready();
        lock (gate)
        {
            if (!tasks.TryGetValue(id, out var t)) throw new CrmException(Gone);
            return Task.FromResult(tasks[id] = change(t));
        }
    }

    protected override Task RemoveAsync(Guid id, CancellationToken ct)
    {
        Ready();
        lock (gate) tasks.Remove(id);
        return Task.CompletedTask;
    }
}
