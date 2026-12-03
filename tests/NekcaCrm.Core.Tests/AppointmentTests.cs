using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

public class AppointmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly Appointment Appt = new(new DateTime(2026, 12, 5, 10, 0, 0), 60, "North", ["Lee Sample", "Pat Example"]);

    [Fact]
    public void The_tag_round_trips()
    {
        var tag = AppointmentTag.Format(Appt);
        Assert.Equal("[APPT 2026-12-05 10:00 60m | North | with Lee Sample, Pat Example]", tag);
        var back = AppointmentTag.Parse("Dec 1 9:00 AM Pat Example: left a message\n" + tag)!;
        Assert.Equal(Appt.Start, back.Start);
        Assert.Equal(60, back.Minutes);
        Assert.Equal("North", back.Where);
        Assert.Equal(["Lee Sample", "Pat Example"], back.People);
        Assert.Null(AppointmentTag.Parse("no appointment here"));
        // separators typed into a value can't break the tag
        var odd = AppointmentTag.Parse(AppointmentTag.Format(Appt with { Where = "Room [2] | back" }))!;
        Assert.Equal("Room (2) / back", odd.Where);
    }

    [Fact]
    public void Setting_or_clearing_leaves_the_rest_of_the_field()
    {
        const string notes = "Dec 1 9:00 AM Pat Example: left a message\nDec 2 1:00 PM Lee Sample: called back";
        var with = AppointmentTag.Set(notes, Appt);
        Assert.StartsWith("[APPT ", with);
        Assert.EndsWith(notes, with);
        var moved = AppointmentTag.Set(with, Appt with { Minutes = 30 });
        Assert.Single(moved.Split('\n'), l => AppointmentTag.IsTag(l));
        Assert.Equal(30, AppointmentTag.Parse(moved)!.Minutes);
        Assert.Equal(notes, AppointmentTag.Set(moved, null));
        Assert.Equal("", AppointmentTag.Set(AppointmentTag.Format(Appt), null));
    }

    [Fact]
    public void Teams_meeting_link_is_filled_in()
    {
        var link = TeamsLinks.NewMeeting(Appt, "Call #12: Demo Caller", "Phone (802) 555-0100", ["lee@example.org", "LEE@example.org", ""], TimeZoneInfo.Utc);
        Assert.StartsWith("msteams:/l/meeting/new?subject=Call%20%2312%3A%20Demo%20Caller", link);
        Assert.Contains("startTime=2026-12-05T10%3A00%3A00Z", link);
        Assert.Contains("endTime=2026-12-05T11%3A00%3A00Z", link);
        Assert.Contains("attendees=lee%40example.org&", link);
        Assert.Contains("content=Phone%20%28802%29%20555-0100", link);
    }

    [Fact]
    public async Task On_a_List_the_appointment_lives_in_additional_follow_up_beside_the_notes()
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, new CallListSettings { UseList = true, ListName = "Phone Log TEST" }, clock);
        var me = (await store.GetSignedInAsync())!;
        var call = (await store.GetBoardAsync(me, new CallFilter { ClosedDays = 30 })).First(v => !v.Call.IsClosed).Call;

        // two notes so the second goes into Additional Follow Up, then the appointment, then another note
        await store.AddCallNoteAsync(me, call.Id, "First try, no answer");
        await store.AddCallNoteAsync(me, call.Id, "Second try, left voicemail");
        var v = await store.SetAppointmentAsync(me, call.Id, Appt);
        Assert.Equal(Appt.Start, v.Call.Appointment!.Start);
        v = await store.AddCallNoteAsync(me, call.Id, "Confirmed by phone");
        Assert.NotNull(v.Call.Appointment);
        Assert.DoesNotContain(v.Call.Notes, n => n.Text.Contains("APPT"));
        Assert.Contains(v.Call.Notes, n => n.Text == "Second try, left voicemail");
        Assert.Contains(v.Call.Notes, n => n.Text == "Confirmed by phone");

        v = await store.SetAppointmentAsync(me, call.Id, null);
        Assert.Null(v.Call.Appointment);
        Assert.Contains(v.Call.Notes, n => n.Text == "Confirmed by phone");
    }

    [Fact]
    public async Task The_apps_own_store_keeps_appointments_too()
    {
        var data = FakeCrmData.Generate(Now);
        var store = new InMemoryCrmStore(new FixedClock(Now), data);
        var admin = data.Staff.First(s => s.IsAdmin);
        var call = data.Calls[0];
        Assert.Equal(Appt, (await store.SetAppointmentAsync(admin, call.Id, Appt)).Call.Appointment);
        Assert.Null((await store.SetAppointmentAsync(admin, call.Id, null)).Call.Appointment);
    }
}
