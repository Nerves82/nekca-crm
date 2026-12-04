using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

public class ReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private static readonly Reminder Lee = new(new DateTime(2026, 12, 5, 9, 0, 0), "Lee Sample", "Check the deposit came in");

    [Fact]
    public void The_tag_round_trips_one_per_person()
    {
        var tag = ReminderTag.Format(Lee);
        Assert.Equal("[REMIND 2026-12-05 09:00 | Lee Sample | Check the deposit came in]", tag);
        var pat = new Reminder(new DateTime(2026, 12, 6, 14, 30, 0), "Pat Example");
        Assert.Equal("[REMIND 2026-12-06 14:30 | Pat Example]", ReminderTag.Format(pat));
        var both = ReminderTag.Parse(tag + "\n" + ReminderTag.Format(pat) + "\n" + ReminderTag.Format(Lee with { Note = "typed twice" }));
        Assert.Equal([Lee, pat], both);
        Assert.Empty(ReminderTag.Parse("Dec 1 9:00 AM Pat Example: left a message"));
        // separators typed into the note can't break the tag
        Assert.Equal("Room (2) / back", ReminderTag.Parse(ReminderTag.Format(Lee with { Note = "Room [2] | back" }))[0].Note);
    }

    [Fact]
    public void Setting_one_persons_reminder_leaves_everything_else()
    {
        var appt = AppointmentTag.Format(new Appointment(new DateTime(2026, 12, 8, 10, 0, 0), 30));
        var pat = ReminderTag.Format(new Reminder(new DateTime(2026, 12, 6, 14, 30, 0), "Pat Example"));
        const string notes = "Dec 1 9:00 AM Pat Example: left a message";
        var text = $"{appt}\n{pat}\n{notes}";

        var set = ReminderTag.Set(text, "Lee Sample", Lee);
        Assert.Equal([appt, pat, ReminderTag.Format(Lee), notes], set.Split('\n'));
        var moved = ReminderTag.Set(set, "lee sample", Lee with { Due = Lee.Due.AddDays(1) });
        Assert.Equal(2, ReminderTag.Parse(moved).Count);
        Assert.Equal(Lee.Due.AddDays(1), ReminderTag.Parse(moved).Single(r => r.For == "lee sample").Due);
        Assert.Equal(text, ReminderTag.Set(moved, "Lee Sample", null));
        Assert.Equal(notes, ReminderTag.Set(ReminderTag.Format(Lee) + "\n" + notes, "Lee Sample", null));
    }

    [Fact]
    public void My_reminder_keeps_the_call_on_my_board_and_first_when_due_until_it_closes()
    {
        var lee = new StaffMember { Name = "Lee Sample" };
        var pat = new StaffMember { Name = "Pat Example" };
        var contact = new Contact { FirstName = "Demo", LastName = "Caller" };
        CallView View(Call c) => new(c, contact);
        var nowLocal = new DateTime(2026, 12, 5, 10, 0, 0);
        var old = new Call { Number = 1, ReceivedAt = Now.AddDays(-90), Status = CallStatus.AttentionNeeded, Reminders = [Lee] };
        var newer = new Call { Number = 2, ReceivedAt = Now, Status = CallStatus.AttentionNeeded };
        var later = new Call { Number = 3, ReceivedAt = Now.AddDays(-1), Status = CallStatus.AttentionNeeded, Reminders = [Lee with { Due = nowLocal.AddDays(3) }] };

        var window = new CallFilter { Since = Now.AddDays(-30) };
        Assert.True(CallRules.Matches(View(old), window, lee, Now));
        Assert.False(CallRules.Matches(View(old), window, pat, Now));
        Assert.True(CallRules.Matches(View(old), CallRules.MyRemindersFilter, lee, Now));
        Assert.False(CallRules.Matches(View(newer), CallRules.MyRemindersFilter, lee, Now));

        Assert.True(CallRules.ReminderDue(old, lee, nowLocal));
        Assert.False(CallRules.ReminderDue(later, lee, nowLocal));
        Assert.False(CallRules.ReminderDue(old, pat, nowLocal));
        Assert.Equal([1, 2, 3], CallRules.Order([View(newer), View(later), View(old)], lee, nowLocal).Select(v => v.Call.Number));
        Assert.Equal([2, 3, 1], CallRules.Order([View(newer), View(later), View(old)], pat, nowLocal).Select(v => v.Call.Number));

        // closed: resolved, so the reminder stops asking for attention
        var closed = old with { Status = CallStatus.ClosedFollowUp };
        Assert.Null(CallRules.MyReminder(closed, lee));
        Assert.False(CallRules.Matches(View(closed), window, lee, Now));
    }

    [Fact]
    public async Task On_a_List_reminders_live_in_additional_follow_up_beside_notes_and_the_appointment()
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, new CallListSettings { UseList = true, ListName = "Phone Log TEST" }, clock);
        var me = (await store.GetSignedInAsync())!;
        var call = (await store.GetBoardAsync(me, new CallFilter { ClosedDays = 30 })).First(v => !v.Call.IsClosed).Call;

        await store.AddCallNoteAsync(me, call.Id, "First try, no answer");
        await store.AddCallNoteAsync(me, call.Id, "Second try, left voicemail");
        await store.SetAppointmentAsync(me, call.Id, new Appointment(new DateTime(2026, 12, 8, 10, 0, 0), 30));
        var v = await store.SetReminderAsync(me, call.Id, Lee);
        var mine = Assert.Single(v.Call.Reminders);
        Assert.Equal(me.Name, mine.For); // always the person setting it
        Assert.Equal(Lee.Due, mine.Due);
        Assert.Equal(Lee.Note, mine.Note);

        v = await store.AddCallNoteAsync(me, call.Id, "Caller says next week");
        Assert.Single(v.Call.Reminders);
        Assert.NotNull(v.Call.Appointment);
        Assert.DoesNotContain(v.Call.Notes, n => n.Text.Contains("REMIND") || n.Text.Contains("APPT"));
        Assert.Contains(v.Call.Notes, n => n.Text == "Caller says next week");
        Assert.Contains("[REMIND 2026-12-05 09:00 | ", (string)list.Item(call.ListId!.Value)["Additional_x0020_Follow_x0020_Up"]!);

        v = await store.SetReminderAsync(me, call.Id, null);
        Assert.Empty(v.Call.Reminders);
        Assert.NotNull(v.Call.Appointment);
        Assert.Contains(v.Call.Notes, n => n.Text == "Caller says next week");
    }

    [Fact]
    public async Task The_apps_own_store_keeps_one_reminder_per_person()
    {
        var data = FakeCrmData.Generate(Now);
        var store = new InMemoryCrmStore(new FixedClock(Now), data);
        var admin = data.Staff.First(s => s.IsAdmin);
        var call = data.Calls[0];
        await store.SetReminderAsync(admin, call.Id, Lee);
        var v = await store.SetReminderAsync(admin, call.Id, Lee with { Note = "moved" });
        Assert.Equal("moved", Assert.Single(v.Call.Reminders).Note);
        Assert.Equal(admin.Name, v.Call.Reminders[0].For);
        Assert.Empty((await store.SetReminderAsync(admin, call.Id, null)).Call.Reminders);
    }
}
