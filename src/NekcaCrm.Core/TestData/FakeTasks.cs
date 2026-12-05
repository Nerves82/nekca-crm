using NekcaCrm.Core.Model;
using NekcaCrm.Core.Tasks;

namespace NekcaCrm.Core.TestData;

/// <summary>Made-up tasks for the preview and the app's in-memory mode (no real people or clients).</summary>
public static class FakeTasks
{
    public static InMemoryTaskStore Store(FakeCrmData data, DateTimeOffset now, TimeProvider? clock = null)
    {
        var store = new InMemoryTaskStore(clock);
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        StaffMember S(string name) => data.Staff.First(s => s.Name == name);
        TaskPerson P(string name) => TaskRules.Person(S(name));
        StaffGroup G(string name) => data.Groups.First(g => g.Name == name);
        var client = data.Contacts.FirstOrDefault(c => c.Kind == ContactKind.Client);

        WorkTask T(int daysAgo, string title, string dept, TaskLane lane, string by, TaskPerson[] who, int? dueIn = null,
            TaskPriority priority = TaskPriority.Normal, string description = "", (string Title, bool Done, string? Who)[]? subtasks = null, bool linked = false)
        {
            var at = now.AddDays(-daysAgo).AddHours(-2);
            var g = G(dept);
            return store.Add(new WorkTask
            {
                Title = title, Description = description, Lane = lane, Priority = priority, DepartmentId = g.Id, DepartmentName = g.Name,
                Assignees = who, Due = dueIn is { } d ? today.AddDays(d) : null,
                ContactId = linked ? client?.Id : null, ContactName = linked ? client?.DisplayName : null,
                Subtasks = (subtasks ?? []).Select(s => new Subtask(Guid.NewGuid(), s.Title, s.Done, s.Who is null ? null : P(s.Who), s.Done ? at.AddHours(5) : null)).ToList(),
                Notes = lane == TaskLane.ToDo ? [] : [new TaskNote(Guid.NewGuid(), at.AddHours(3), by, $"Moved to {TaskRules.Text(lane)}", true)],
                CreatedAt = at, CreatedBy = by, CreatedByEmail = S(by).Email, ModifiedAt = at.AddHours(3),
                DoneAt = lane == TaskLane.Done ? at.AddHours(3) : null,
            });
        }

        T(6, "Order winter coat drive flyers", "Admin", TaskLane.InProgress, "Robin Frontdesk", [P("Robin Frontdesk")], 2,
            description: "200 flyers for the North and South offices.",
            subtasks: [("Get the printer quote", true, "Robin Frontdesk"), ("Proof the flyer", false, "Admin Tester"), ("Drop off at both offices", false, null)]);
        T(3, "Call back about the fuel delivery date", "Fuel", TaskLane.ToDo, "Robin Frontdesk", [P("Pat Example")], 0, TaskPriority.High, linked: true);
        T(9, "Renew the vendor list for the fuel season", "Fuel", TaskLane.Waiting, "Pat Example", [P("Pat Example"), P("Sam Placeholder")], -1,
            description: "Waiting on two vendors to send their updated price sheets.",
            subtasks: [("Email the vendors", true, "Sam Placeholder"), ("Update the price sheet", false, "Pat Example")]);
        T(2, "Set up the new laptop for the Housing office", "IT", TaskLane.ToDo, "Lee Sample", [P("Admin Tester")], 5);
        T(1, "Plan the family night at Head Start", "HS", TaskLane.ToDo, "Kai Headstart", [P("Kai Headstart")], 12,
            subtasks: [("Book the room", false, "Kai Headstart"), ("Order food", false, null), ("Send invites home", false, null)]);
        T(4, "Inspect the apartment for the housing application", "Housing", TaskLane.InProgress, "Lee Sample", [P("Lee Sample")], 1, TaskPriority.Urgent);
        T(10, "Restock the food shelf", "Food", TaskLane.Done, "Sam Placeholder", [P("Sam Placeholder")], -3);
        T(0, "Update the front desk phone list", "Admin", TaskLane.ToDo, "Admin Tester", []);
        return store;
    }
}
