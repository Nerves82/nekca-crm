using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.Tasks;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>The task board (Steve, Dec 2026): Jira-style tasks for every program, with subtasks.</summary>
public class TaskTests
{
    private static readonly Guid Fuel = Guid.NewGuid();
    private static readonly StaffMember Pat = new() { Name = "Pat Example", Email = "pat@example.org" };
    private static readonly StaffMember Sam = new() { Name = "Sam Placeholder", Email = "sam@example.org" };
    private static readonly StaffMember Admin = new() { Name = "Admin Tester", Email = "admin@example.org", IsAdmin = true };
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static (InMemoryTaskStore Store, FixedClock Clock) New()
    {
        var clock = new FixedClock(Start);
        return (new InMemoryTaskStore(clock), clock);
    }

    private static TaskDraft Draft(string title = "Order coat drive flyers") => new()
    {
        Title = title, DepartmentId = Fuel, DepartmentName = "Fuel", Assignees = [TaskRules.Person(Pat)],
        Due = new DateOnly(2026, 12, 9), Subtasks = ["Get a quote", "  ", "Proof it"],
    };

    [Fact]
    public async Task New_tasks_are_numbered_start_in_to_do_and_keep_who_made_them()
    {
        var (store, _) = New();
        var a = await store.CreateAsync(Sam, Draft());
        var b = await store.CreateAsync(Sam, Draft("Second"));
        Assert.Equal(1, a.Number);
        Assert.Equal(2, b.Number);
        Assert.Equal(TaskLane.ToDo, a.Lane);
        Assert.Equal("Sam Placeholder", a.CreatedBy);
        Assert.Equal("Fuel", a.DepartmentName);
        Assert.Equal(["Get a quote", "Proof it"], a.Subtasks.Select(s => s.Title));
    }

    [Fact]
    public async Task A_task_needs_a_title()
    {
        var (store, _) = New();
        var ex = await Assert.ThrowsAsync<CrmException>(() => store.CreateAsync(Pat, Draft("   ")));
        Assert.Contains("title", ex.Message);
        Assert.Empty(await store.GetBoardAsync(DateTimeOffset.MinValue));
    }

    [Fact]
    public async Task Moving_writes_a_history_line_and_done_keeps_the_time()
    {
        var (store, clock) = New();
        var t = await store.CreateAsync(Pat, Draft());
        clock.Now = Start.AddHours(1);
        t = await store.MoveAsync(Sam, t.Id, TaskLane.Done);
        Assert.Equal(TaskLane.Done, t.Lane);
        Assert.Equal(Start.AddHours(1), t.DoneAt);
        var line = Assert.Single(t.Notes);
        Assert.True(line.IsChange);
        Assert.Equal("Sam Placeholder", line.ByName);
        Assert.Equal("Moved to Done (2 subtasks not ticked off)", line.Text);

        t = await store.MoveAsync(Sam, t.Id, TaskLane.InProgress);
        Assert.Null(t.DoneAt);
    }

    [Fact]
    public async Task Changing_details_says_what_changed()
    {
        var (store, _) = New();
        var t = await store.CreateAsync(Pat, Draft());
        t = await store.UpdateAsync(Sam, t.Id, new TaskDetails(t.Title, "", Fuel, "Fuel", [TaskRules.Person(Sam)], null, TaskPriority.Urgent));
        Assert.Equal(["Assigned to Sam Placeholder", "Took off Pat Example", "Took off the due date", "Priority: Urgent"],
            t.Notes.Select(n => n.Text));
        // nothing changed: nothing written
        var same = await store.UpdateAsync(Sam, t.Id, new TaskDetails(t.Title, "", Fuel, "Fuel", [TaskRules.Person(Sam)], null, TaskPriority.Urgent));
        Assert.Equal(t.Notes.Count, same.Notes.Count);
    }

    [Fact]
    public async Task Subtasks_can_be_added_ticked_and_removed()
    {
        var (store, _) = New();
        var t = await store.CreateAsync(Pat, Draft());
        t = await store.AddSubtaskAsync(Pat, t.Id, "Drop off flyers", TaskRules.Person(Sam));
        var drop = t.Subtasks.Last();
        Assert.Equal("Sam Placeholder", drop.AssignedTo?.Name);
        t = await store.SetSubtaskDoneAsync(Sam, t.Id, drop.Id, true);
        Assert.True(t.Subtasks.Last().Done);
        t = await store.RemoveSubtaskAsync(Pat, t.Id, t.Subtasks[0].Id);
        Assert.Equal(2, t.Subtasks.Count);
        Assert.Equal(["Added subtask \"Drop off flyers\" for Sam Placeholder", "Ticked off \"Drop off flyers\"", "Removed subtask \"Get a quote\""],
            t.Notes.Select(n => n.Text));
    }

    [Fact]
    public async Task Notes_need_text()
    {
        var (store, _) = New();
        var t = await store.CreateAsync(Pat, Draft());
        await Assert.ThrowsAsync<CrmException>(() => store.AddNoteAsync(Pat, t.Id, "  "));
        t = await store.AddNoteAsync(Sam, t.Id, "Printer says Friday");
        Assert.False(Assert.Single(t.Notes).IsChange);
    }

    [Fact]
    public async Task Only_the_maker_or_an_admin_can_delete()
    {
        var (store, _) = New();
        var t = await store.CreateAsync(Pat, Draft());
        await Assert.ThrowsAsync<CrmException>(() => store.DeleteAsync(Sam, t.Id));
        await store.DeleteAsync(Pat, t.Id);
        Assert.Null(await store.GetAsync(t.Id));
        var u = await store.CreateAsync(Pat, Draft());
        await store.DeleteAsync(Admin, u.Id);
        Assert.Null(await store.GetAsync(u.Id));
    }

    [Fact]
    public void Mine_means_assigned_to_me_or_an_open_subtask_of_mine_matched_by_id_or_email()
    {
        var t = new WorkTask { Assignees = [new TaskPerson(Guid.NewGuid(), "Pat Example", "PAT@example.org")] };
        Assert.True(TaskRules.IsMine(t, Pat)); // the staff list's ids can differ (Microsoft List people): email matches
        Assert.False(TaskRules.IsMine(t, Sam));
        var withSub = t with { Subtasks = [new Subtask(Guid.NewGuid(), "Step", AssignedTo: TaskRules.Person(Sam))] };
        Assert.True(TaskRules.IsMine(withSub, Sam));
        Assert.False(TaskRules.IsMine(withSub with { Subtasks = [withSub.Subtasks[0] with { Done = true }] }, Sam));
    }

    [Fact]
    public void Due_dates_read_plainly()
    {
        var today = new DateOnly(2026, 12, 7); // a Monday
        Assert.Equal("Overdue (Dec 5)", TaskRules.DueText(today.AddDays(-2), today));
        Assert.Equal("Due today", TaskRules.DueText(today, today));
        Assert.Equal("Due tomorrow", TaskRules.DueText(today.AddDays(1), today));
        Assert.Equal("Due Fri", TaskRules.DueText(today.AddDays(4), today));
        Assert.Equal("Due Dec 21", TaskRules.DueText(today.AddDays(14), today));
        var t = new WorkTask { Due = today.AddDays(-1) };
        Assert.Equal(TaskDueState.Overdue, TaskRules.DueState(t, today));
        Assert.Equal(TaskDueState.None, TaskRules.DueState(t with { Lane = TaskLane.Done }, today));
        Assert.Equal(TaskDueState.Soon, TaskRules.DueState(t with { Due = today.AddDays(3) }, today));
    }

    [Fact]
    public void Filters_narrow_by_program_person_and_words()
    {
        var other = Guid.NewGuid();
        var t = new WorkTask { Number = 12, Title = "Order coat drive flyers", DepartmentId = Fuel, Assignees = [TaskRules.Person(Pat)] };
        Assert.True(TaskRules.Matches(t, new TaskFilter { DepartmentId = Fuel, Search = "coat FLYERS" }, Sam));
        Assert.True(TaskRules.Matches(t, new TaskFilter { Search = "#12" }, Sam));
        Assert.False(TaskRules.Matches(t, new TaskFilter { DepartmentId = other }, Sam));
        Assert.False(TaskRules.Matches(t, new TaskFilter { Mine = true }, Sam));
        Assert.True(TaskRules.Matches(t, new TaskFilter { AssigneeId = Pat.Id }, Sam));
        // "My departments": the task's program is one of mine
        var fuelStaff = Sam with { GroupIds = new HashSet<Guid> { Fuel } };
        Assert.True(TaskRules.Matches(t, new TaskFilter { MyDepartments = true }, fuelStaff));
        Assert.False(TaskRules.Matches(t, new TaskFilter { MyDepartments = true }, Sam with { GroupIds = new HashSet<Guid> { other } }));
        Assert.False(TaskRules.Matches(t with { DepartmentId = Guid.Empty }, new TaskFilter { MyDepartments = true }, fuelStaff));
    }

    [Fact]
    public void Cards_go_most_urgent_then_soonest_due_and_done_stays_a_month()
    {
        var d = new DateOnly(2026, 12, 7);
        var a = new WorkTask { Number = 1, Due = d.AddDays(5) };
        var b = new WorkTask { Number = 2, Due = d.AddDays(1) };
        var c = new WorkTask { Number = 3, Priority = TaskPriority.Urgent };
        var none = new WorkTask { Number = 4 };
        Assert.Equal([3, 2, 1, 4], TaskRules.Order([a, b, c, none]).Select(t => t.Number));
        var done = new WorkTask { Lane = TaskLane.Done, DoneAt = Start.AddDays(-31) };
        Assert.False(TaskRules.OnBoard(done, Start));
        Assert.True(TaskRules.OnBoard(done with { DoneAt = Start.AddDays(-2) }, Start));
    }

    [Fact]
    public void The_banner_lists_my_overdue_and_due_today_tasks()
    {
        var today = new DateOnly(2026, 12, 7);
        var mine = TaskRules.Person(Pat);
        WorkTask T(int n, int? due, TaskLane lane = TaskLane.ToDo) => new() { Number = n, Assignees = [mine], Due = due is { } x ? today.AddDays(x) : null, Lane = lane };
        var due = TaskRules.DueForMe([T(1, 0), T(2, -2), T(3, 1), T(4, null), T(5, -1, TaskLane.Done)], Pat, today);
        Assert.Equal([2, 1], due.Select(t => t.Number));
    }

    [Fact]
    public async Task A_contacts_tasks_are_found_from_the_contact()
    {
        var (store, _) = New();
        var contact = Guid.NewGuid();
        await store.CreateAsync(Pat, Draft() with { ContactId = contact, ContactName = "Casey Testcaller", CallId = Guid.NewGuid(), CallNumber = 1042 });
        await store.CreateAsync(Pat, Draft("Not linked"));
        var t = Assert.Single(await store.GetForContactAsync(contact));
        Assert.Equal("Casey Testcaller", t.ContactName);
        Assert.Equal(1042, t.CallNumber);
    }

    [Fact]
    public async Task Made_up_tasks_load_for_the_preview()
    {
        var data = FakeCrmData.Generate(Start);
        var store = FakeTasks.Store(data, Start);
        var board = await store.GetBoardAsync(Start.AddDays(-TaskRules.DoneDays));
        Assert.True(board.Count >= 6);
        Assert.Contains(board, t => t.Subtasks.Count > 0);
        var next = await store.CreateAsync(data.Staff[0], Draft());
        Assert.Equal(board.Max(t => t.Number) + 1, next.Number);
    }
}
