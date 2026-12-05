using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.Tasks;

namespace NekcaCrm.SqlStore.Tests;

/// <summary>The task board's tables, against a throwaway SQL Server database (made-up people only).</summary>
public class SqlTaskStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly StaffMember Pat = new() { Name = "Pat Example", Email = "pat@example.org" };
    private static readonly StaffMember Sam = new() { Name = "Sam Placeholder", Email = "sam@example.org" };
    private static readonly Guid Fuel = Guid.NewGuid();

    private async Task<SqlTaskStore> Store()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "NEKCACRM_TEST_SQL isn't set (no SQL Server to test against).");
        await SqlSchema.ApplyAsync(db.ConnectionString);
        return new SqlTaskStore(db.ConnectionString);
    }

    private static TaskDraft Draft(string title = "Order coat drive flyers") => new()
    {
        Title = title, Description = "200 flyers", DepartmentId = Fuel, DepartmentName = "Fuel",
        Assignees = [TaskRules.Person(Pat), TaskRules.Person(Sam)], Due = new DateOnly(2026, 12, 9), Priority = TaskPriority.High,
        ContactId = Guid.NewGuid(), ContactName = "Casey Testcaller", CallId = Guid.NewGuid(), CallNumber = 1042,
        Subtasks = ["Get a quote", "Proof it"],
    };

    [SkippableFact]
    public async Task A_task_round_trips_with_its_people_subtasks_and_history()
    {
        var store = await Store();
        var d = Draft();
        var t = await store.CreateAsync(Pat, d);
        Assert.True(t.Number > 0);
        var read = await store.GetAsync(t.Id);
        Assert.NotNull(read);
        Assert.Equal(d.Title, read.Title);
        Assert.Equal("200 flyers", read.Description);
        Assert.Equal(Fuel, read.DepartmentId);
        Assert.Equal("Fuel", read.DepartmentName);
        Assert.Equal(["Pat Example", "Sam Placeholder"], read.Assignees.Select(a => a.Name));
        Assert.Equal("sam@example.org", read.Assignees[1].Email);
        Assert.Equal(new DateOnly(2026, 12, 9), read.Due);
        Assert.Equal(TaskPriority.High, read.Priority);
        Assert.Equal(d.ContactId, read.ContactId);
        Assert.Equal(1042, read.CallNumber);
        Assert.Equal(["Get a quote", "Proof it"], read.Subtasks.Select(s => s.Title));
        Assert.Equal("pat@example.org", read.CreatedByEmail);

        var sub = read.Subtasks[0];
        await store.SetSubtaskDoneAsync(Sam, t.Id, sub.Id, true);
        await store.AddSubtaskAsync(Sam, t.Id, "Drop off", TaskRules.Person(Pat));
        await store.AddNoteAsync(Pat, t.Id, "Printer says Friday");
        var moved = await store.MoveAsync(Pat, t.Id, TaskLane.Done);
        Assert.NotNull(moved.DoneAt);
        Assert.True(moved.Subtasks[0].Done);
        Assert.Equal("Pat Example", moved.Subtasks[2].AssignedTo?.Name);
        Assert.Equal(["Ticked off \"Get a quote\"", "Added subtask \"Drop off\" for Pat Example", "Printer says Friday", "Moved to Done (2 subtasks not ticked off)"],
            moved.Notes.Select(n => n.Text));
        Assert.False(moved.Notes[2].IsChange);

        Assert.Contains(await store.GetForContactAsync(d.ContactId!.Value), x => x.Id == t.Id);
        Assert.Contains(await store.GetBoardAsync(DateTimeOffset.UtcNow.AddDays(-30)), x => x.Id == t.Id);
        Assert.DoesNotContain(await store.GetBoardAsync(DateTimeOffset.UtcNow.AddDays(1)), x => x.Id == t.Id);
    }

    [SkippableFact]
    public async Task Numbers_go_up_and_deleting_takes_everything_with_it()
    {
        var store = await Store();
        var a = await store.CreateAsync(Pat, Draft("First"));
        var b = await store.CreateAsync(Pat, Draft("Second"));
        Assert.True(b.Number > a.Number);
        await Assert.ThrowsAsync<CrmException>(() => store.DeleteAsync(Sam, a.Id));
        await store.DeleteAsync(Pat, a.Id);
        Assert.Null(await store.GetAsync(a.Id));
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM tasks.Subtask WHERE TaskId = '{a.Id}'"));
        await Assert.ThrowsAsync<CrmException>(() => store.MoveAsync(Pat, a.Id, TaskLane.Done));
    }

    [SkippableFact]
    public async Task Changes_at_the_same_time_both_land()
    {
        var store = await Store();
        var t = await store.CreateAsync(Pat, Draft());
        await Task.WhenAll(Enumerable.Range(1, 6).Select(i => store.AddNoteAsync(i % 2 == 0 ? Pat : Sam, t.Id, $"Note {i}")));
        Assert.Equal(6, (await store.GetAsync(t.Id))!.Notes.Count);
    }
}
