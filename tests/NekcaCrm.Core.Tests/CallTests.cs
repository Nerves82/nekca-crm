using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

public class DepartmentTests
{
    [Theory]
    [InlineData("AA Fuel", "Fuel")]
    [InlineData("aa housing", "Housing")]
    [InlineData("HS", "HS")]
    [InlineData(" AA FRCLake ", "FRCLake")]
    [InlineData("AA Weatherization", null)]
    [InlineData("", null)]
    public void List_choices_drop_the_AA_prefix(string choice, string? expected) => Assert.Equal(expected, Departments.FromListChoice(choice));

    [Fact]
    public void There_are_sixteen() => Assert.Equal(16, Departments.All.Distinct().Count());
}

public class CallRuleTests
{
    [Fact]
    public void In_progress_lane_is_hidden_when_not_used()
    {
        var b = new BoardSettings { UseInProgress = false, ShowInProgress = true };
        Assert.False(b.Shows(CallLane.InProgress));
        Assert.True(b.Shows(CallLane.AttentionNeeded));
        Assert.Contains("lane", CallRules.Problems(b with { ShowAttentionNeeded = false, ShowClosed = false }).Single());
        Assert.Empty(CallRules.Problems(new BoardSettings()));
        Assert.Equal(CallStatus.InProgress, CallRules.StatusFor(CallLane.InProgress));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Riley Testerson", "Riley", "Testerson")]
    [InlineData("Testerson, Riley", "Riley", "Testerson")]
    [InlineData("  Mary  Ann  Sampleton ", "Mary Ann", "Sampleton")]
    [InlineData("Testerson", "", "Testerson")]
    public void Splits_caller_names(string typed, string first, string last) => Assert.Equal((first, last), CallRules.SplitName(typed));

    [Fact]
    public void A_new_call_needs_caller_department_and_reason()
    {
        var p = CallRules.Problems(new CallEntry { Phone = "555" }, Now);
        Assert.Contains(p, x => x.Contains("10-digit"));
        Assert.Contains(p, x => x.Contains("name"));
        Assert.Contains(p, x => x.Contains("department"));
        Assert.Contains(p, x => x.Contains("why"));
        Assert.Empty(CallRules.Problems(new CallEntry { ContactId = Guid.NewGuid(), DepartmentId = Guid.NewGuid(), Reason = "Rent help" }, Now));
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(12, "12m")]
    [InlineData(180, "3h")]
    [InlineData(60 * 24, "Yesterday")]
    [InlineData(60 * 24 * 380, "Nov 17, 2025")]
    public void Ages(int minutesAgo, string expected) => Assert.Equal(expected, CallRules.Age(Now.AddMinutes(-minutesAgo), Now));

    [Fact]
    public void Lanes_and_order()
    {
        Assert.Equal(CallLane.Closed, CallRules.Lane(CallStatus.ClosedFollowUp));
        Assert.Equal(CallLane.Closed, CallRules.Lane(CallStatus.ClosedFirstContact));
        var caller = new Contact();
        var old = new CallView(new Call { ReceivedAt = Now.AddHours(-3) }, caller);
        var recent = new CallView(new Call { ReceivedAt = Now.AddHours(-1) }, caller);
        var urgent = new CallView(new Call { ReceivedAt = Now.AddMinutes(-5), HighImportance = true }, caller);
        // newest first, in every lane (Steve, Dec 3)
        Assert.Equal([urgent, recent, old], CallRules.Order([recent, old, urgent]));
        Assert.True(CallRules.InWindow(recent.Call, Now.AddDays(-CallRules.HistoryDays)));
        Assert.False(CallRules.InWindow(new Call { ReceivedAt = Now.AddDays(-31) }, Now.AddDays(-CallRules.HistoryDays)));
        Assert.True(CallRules.InWindow(new Call { ReceivedAt = Now.AddDays(-400) }, null));
        var me = new StaffMember();
        var yearOld = new CallView(new Call { ReceivedAt = Now.AddDays(-365), Status = CallStatus.AttentionNeeded }, caller);
        Assert.False(CallRules.Matches(yearOld, new CallFilter { Since = Now.AddDays(-30) }, me, Now));
        Assert.True(CallRules.Matches(yearOld, new CallFilter { Since = Now.AddDays(-400) }, me, Now));
    }

    [Fact]
    public void Who_sees_a_call()
    {
        var fuel = Guid.NewGuid();
        var lee = new StaffMember { GroupIds = new HashSet<Guid> { Guid.NewGuid() } };
        var call = new Call { DepartmentId = fuel };
        Assert.False(CallRules.CanSee(lee, call));
        Assert.True(CallRules.CanSee(lee, call with { RequestedStaffId = lee.Id }));
        Assert.True(CallRules.CanSee(lee, call with { AnsweredBy = lee.Id }));
        Assert.True(CallRules.CanSee(lee with { SeesAllCalls = true }, call));
        Assert.True(CallRules.CanSee(new StaffMember { GroupIds = new HashSet<Guid> { fuel } }, call));
    }
}

public class CallStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static (InMemoryCrmStore Store, FakeCrmData Data, FixedClock Clock) Make()
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        return (new InMemoryCrmStore(clock, data), data, clock);
    }

    private static StaffMember Named(FakeCrmData d, string name) => d.Staff.First(s => s.Name.StartsWith(name));
    private static Guid Dept(FakeCrmData d, string name) => d.Groups.First(g => g.Name == name).Id;

    [Fact]
    public void Fake_calls_are_valid()
    {
        var d = FakeCrmData.Generate(Now);
        Assert.Equal(60, d.Calls.Count);
        Assert.All(d.Calls, c => Assert.Contains(d.Contacts, x => x.Id == c.ContactId));
        Assert.All(d.Calls.Where(c => c.Status == CallStatus.ClosedFollowUp), c => Assert.NotEmpty(c.Notes));
        Assert.Equal(d.Calls.Count, d.Calls.Select(c => c.Number).Distinct().Count());
        Assert.Equal(["North", "South", "IP/Canaan"], d.ServiceLocations.Select(l => l.Name));
    }

    [Fact]
    public async Task A_new_caller_becomes_a_contact_in_the_calls_department()
    {
        var (store, d, _) = Make();
        var robin = Named(d, "Robin");
        var view = await store.LogCallAsync(robin, new CallEntry
        {
            Phone = "(802) 555-0199", CallerName = "Rowan Newcaller", Town = "Derby", DepartmentId = Dept(d, "Housing"),
            Reason = "Rent help question", Status = CallStatus.AttentionNeeded, RequestedStaffId = Named(d, "Lee").Id,
        });
        Assert.Equal(("Rowan", "Newcaller", "8025550199", "Derby"), (view.Caller.FirstName, view.Caller.LastName, view.Caller.Phone, view.Caller.Address.Town));
        Assert.Contains(Dept(d, "Housing"), view.Caller.GroupIds);
        Assert.Equal(robin.Id, view.Call.AnsweredBy);
        Assert.Equal(Now, view.Call.ReceivedAt);
        Assert.Equal(d.Calls.Max(c => c.Number) + 1, view.Call.Number);
        // Lee (Housing) sees it on the board, For me
        var lee = Named(d, "Lee");
        Assert.Contains(await store.GetBoardAsync(lee, new CallFilter { ForMe = true }), v => v.Call.Id == view.Call.Id);
        // and it's on the caller's timeline
        Assert.Contains(await store.GetTimelineAsync(lee, view.Caller.Id), a => a.Id == view.Call.Id);
    }

    [Fact]
    public async Task The_banner_counts_my_open_calls_and_they_leave_when_closed()
    {
        var (store, d, _) = Make();
        var robin = Named(d, "Robin");
        var lee = Named(d, "Lee");
        var view = await store.LogCallAsync(robin, new CallEntry
        {
            Phone = "(802) 555-0198", CallerName = "Banner Testcaller", DepartmentId = Dept(d, "Housing"),
            Reason = "Needs a call back", Status = CallStatus.AttentionNeeded, RequestedStaffIds = [Named(d, "Pat").Id, lee.Id],
        });
        Assert.True(CallRules.NeedsMe(view.Call, lee));
        Assert.False(CallRules.NeedsMe(view.Call, robin));
        Assert.Contains(await store.GetBoardAsync(lee, CallRules.NeedsMeFilter), v => v.Call.Id == view.Call.Id);
        Assert.All(await store.GetBoardAsync(lee, CallRules.NeedsMeFilter), v => Assert.True(CallRules.NeedsMe(v.Call, lee)));

        await store.MoveCallAsync(lee, view.Call.Id, CallStatus.ClosedFollowUp, "Called back");
        var after = await store.GetBoardAsync(lee, CallRules.NeedsMeFilter);
        Assert.DoesNotContain(after, v => v.Call.Id == view.Call.Id);
        // still there with the plain For me filter, in the closed lane
        Assert.Contains(await store.GetBoardAsync(lee, new CallFilter { ForMe = true }), v => v.Call.Id == view.Call.Id);
    }

    [Fact]
    public async Task A_known_phone_number_reuses_the_caller_and_adds_the_department()
    {
        var (store, d, _) = Make();
        var robin = Named(d, "Robin");
        var known = d.Contacts.First(c => !c.GroupIds.Contains(Dept(d, "Youth")));
        var view = await store.LogCallAsync(robin, new CallEntry
        {
            Phone = Phone.Format(known.Phone), CallerName = "typed differently", DepartmentId = Dept(d, "Youth"), Reason = "Youth program sign-up",
        });
        Assert.Equal(known.Id, view.Caller.Id);
        Assert.Contains(Dept(d, "Youth"), view.Caller.GroupIds);
        Assert.Equal(known.FirstName, view.Caller.FirstName);
    }

    [Fact]
    public async Task Phone_lookup_shows_partial_matches_only_from_my_departments_but_a_full_number_finds_anyone()
    {
        var (store, d, _) = Make();
        var lee = Named(d, "Lee");
        var hidden = d.Contacts.First(c => !Access.CanSee(lee, c));
        Assert.DoesNotContain(await store.FindCallersAsync(lee, hidden.Phone![..7]), c => c.Id == hidden.Id);
        Assert.Contains(await store.FindCallersAsync(lee, hidden.Phone), c => c.Id == hidden.Id);
        Assert.Empty(await store.FindCallersAsync(lee, "80"));
    }

    [Fact]
    public async Task Closing_on_follow_up_needs_a_note_and_a_note_picks_the_call_up()
    {
        var (store, d, _) = Make();
        var pat = Named(d, "Pat");
        var call = (await store.LogCallAsync(pat, new CallEntry { Phone = "8025550198", CallerName = "Avery New", DepartmentId = Dept(d, "Fuel"), Reason = "Delivery hasn't come yet", Status = CallStatus.AttentionNeeded })).Call;
        await Assert.ThrowsAsync<CrmException>(() => store.MoveCallAsync(pat, call.Id, CallStatus.ClosedFollowUp));
        var noted = await store.AddCallNoteAsync(pat, call.Id, "Called vendor; delivery Friday");
        Assert.Equal(CallStatus.InProgress, noted.Call.Status);
        var closed = await store.MoveCallAsync(pat, call.Id, CallStatus.ClosedFollowUp);
        Assert.Equal(Now, closed.Call.ClosedAt);
        Assert.Equal(pat.Id, closed.Call.ClosedBy);
        var reopened = await store.MoveCallAsync(pat, call.Id, CallStatus.AttentionNeeded);
        Assert.Null(reopened.Call.ClosedAt);
    }

    [Fact]
    public async Task Undo_only_right_after_logging_and_only_by_the_logger()
    {
        var (store, d, clock) = Make();
        var pat = Named(d, "Pat");
        var sam = Named(d, "Sam");
        var a = (await store.LogCallAsync(pat, new CallEntry { Phone = "8025550197", CallerName = "Quinn New", DepartmentId = Dept(d, "Fuel"), Reason = "Oops" })).Call;
        await Assert.ThrowsAsync<CrmException>(() => store.UndoLogCallAsync(sam, a.Id));
        await store.UndoLogCallAsync(pat, a.Id);
        Assert.Null(await store.GetCallAsync(pat, a.Id));
        var b = (await store.LogCallAsync(pat, new CallEntry { Phone = "8025550197", CallerName = "Quinn New", DepartmentId = Dept(d, "Fuel"), Reason = "Real" })).Call;
        clock.Now = Now.AddMinutes(3);
        await Assert.ThrowsAsync<CrmException>(() => store.UndoLogCallAsync(pat, b.Id));
    }

    [Fact]
    public async Task Staff_only_see_calls_they_should()
    {
        var (store, d, _) = Make();
        var lee = Named(d, "Lee");
        var board = await store.GetBoardAsync(lee, new CallFilter { ClosedDays = 30 });
        Assert.All(board, v => Assert.True(CallRules.CanSee(lee, v.Call)));
        var other = d.Calls.First(c => !CallRules.CanSee(lee, c));
        Assert.Null(await store.GetCallAsync(lee, other.Id));
        await Assert.ThrowsAsync<CrmException>(() => store.AddCallNoteAsync(lee, other.Id, "x"));
        var all = await store.GetBoardAsync(Named(d, "Robin"), new CallFilter { ClosedDays = 30 });
        Assert.Equal(d.Calls.Count, all.Count);
    }

    [Fact]
    public async Task Closed_calls_leave_the_board_after_a_week()
    {
        var (store, d, _) = Make();
        var robin = Named(d, "Robin");
        var board = await store.GetBoardAsync(robin, new CallFilter { ClosedDays = 2 });
        Assert.All(board.Where(v => v.Call.IsClosed), v => Assert.True(v.Call.ClosedAt >= Now.AddDays(-2)));
        Assert.All(d.Calls.Where(c => !c.IsClosed), c => Assert.Contains(board, v => v.Call.Id == c.Id));
    }

    [Fact]
    public async Task Search_by_phone_name_reason_or_number()
    {
        var (store, d, _) = Make();
        var robin = Named(d, "Robin");
        var c = d.Calls[^1];
        var caller = d.Contacts.First(x => x.Id == c.ContactId);
        foreach (var q in new[] { c.Number.ToString(), caller.Phone![6..], caller.LastName.Length > 0 ? caller.LastName : caller.Organization!, c.Reason[..8] })
            Assert.Contains(await store.GetBoardAsync(robin, new CallFilter { Search = q, ClosedDays = 30 }), v => v.Call.Id == c.Id);
    }

    [Fact]
    public async Task My_location_shows_only_calls_at_my_locations()
    {
        var (store, d, _) = Make();
        var admin = Named(d, "Admin");
        var north = d.ServiceLocations[0];
        var south = d.ServiceLocations[1];
        var me = admin with { LocationIds = new HashSet<Guid> { north.Id } };
        var all = await store.GetBoardAsync(me, new CallFilter { ClosedDays = 3650 });
        Assert.Contains(all, v => v.Call.ServiceLocationId == south.Id);
        var mine = await store.GetBoardAsync(me, new CallFilter { ClosedDays = 3650, MyLocations = true });
        Assert.NotEmpty(mine);
        Assert.All(mine, v => Assert.Equal(north.Id, v.Call.ServiceLocationId));
        Assert.Equal(all.Count(v => v.Call.ServiceLocationId == north.Id), mine.Count);
        // nobody picked yet: nothing matches rather than everything
        Assert.Empty(await store.GetBoardAsync(admin, new CallFilter { ClosedDays = 3650, MyLocations = true }));
    }

    [Fact]
    public async Task Only_admins_change_service_locations()
    {
        var (store, d, _) = Make();
        await Assert.ThrowsAsync<CrmException>(() => store.SaveServiceLocationAsync(Named(d, "Pat"), new ServiceLocation(Guid.NewGuid(), "East")));
        var admin = Named(d, "Admin");
        await store.SaveServiceLocationAsync(admin, new ServiceLocation(Guid.NewGuid(), "East"));
        await Assert.ThrowsAsync<CrmException>(() => store.SaveServiceLocationAsync(admin, new ServiceLocation(Guid.NewGuid(), "east")));
        var north = d.ServiceLocations[0];
        await store.SaveServiceLocationAsync(admin, north with { Retired = true });
        Assert.Contains(await store.GetServiceLocationsAsync(), l => l.Id == north.Id && l.Retired);
        Assert.Equal(4, (await store.GetServiceLocationsAsync()).Count);
    }

    [Fact]
    public async Task Removing_a_location_deletes_it_only_when_no_call_uses_it()
    {
        var (store, d, _) = Make();
        var admin = Named(d, "Admin");
        var east = await store.SaveServiceLocationAsync(admin, new ServiceLocation(Guid.NewGuid(), "East"));
        Assert.True(await store.RemoveServiceLocationAsync(admin, east.Id));
        var used = d.ServiceLocations.First(l => d.Calls.Any(c => c.ServiceLocationId == l.Id));
        Assert.False(await store.RemoveServiceLocationAsync(admin, used.Id));
        var all = await store.GetServiceLocationsAsync();
        Assert.DoesNotContain(all, l => l.Id == east.Id);
        Assert.Contains(all, l => l.Id == used.Id && l.Retired);
        await Assert.ThrowsAsync<CrmException>(() => store.RemoveServiceLocationAsync(Named(d, "Pat"), used.Id));
        // a retired location can't go on a new call
        var ex = await Assert.ThrowsAsync<CrmException>(() => store.LogCallAsync(admin, new CallEntry
        {
            Phone = "8025550123", CallerName = "Fakey Testcase", DepartmentId = Dept(d, "Fuel"), Reason = "Test", ServiceLocationId = used.Id,
        }));
        Assert.Contains("location", ex.Message);
    }

    [Fact]
    public async Task Admins_add_rename_and_remove_departments()
    {
        var (store, d, _) = Make();
        var admin = Named(d, "Admin");
        await Assert.ThrowsAsync<CrmException>(() => store.SaveGroupAsync(Named(d, "Pat"), new StaffGroup(Guid.NewGuid(), "Weatherization")));
        var wx = await store.SaveGroupAsync(admin, new StaffGroup(Guid.NewGuid(), " Weatherization "));
        Assert.Equal("Weatherization", wx.Name);
        await Assert.ThrowsAsync<CrmException>(() => store.SaveGroupAsync(admin, new StaffGroup(Guid.NewGuid(), "fuel")));
        await store.SaveGroupAsync(admin, wx with { Name = "Wx" });
        Assert.Contains(await store.GetGroupsAsync(), g => g.Name == "Wx");
        Assert.True(await store.RemoveGroupAsync(admin, wx.Id));
        Assert.DoesNotContain(await store.GetGroupsAsync(), g => g.Id == wx.Id);

        var fuel = Dept(d, "Fuel");
        Assert.False(await store.RemoveGroupAsync(admin, fuel));
        Assert.Contains(await store.GetGroupsAsync(), g => g.Id == fuel && g.Retired);
        await Assert.ThrowsAsync<CrmException>(() => store.LogCallAsync(admin, new CallEntry
        {
            Phone = "8025550123", CallerName = "Fakey Testcase", DepartmentId = fuel, Reason = "Test",
        }));
        // old calls keep their department
        Assert.Contains(await store.GetBoardAsync(admin, new CallFilter { ClosedDays = 30 }), v => v.Call.DepartmentId == fuel);
    }

    [Fact]
    public async Task Board_settings_control_the_in_progress_lane()
    {
        var (store, d, _) = Make();
        var admin = Named(d, "Admin");
        Assert.True((await store.GetBoardSettingsAsync()).UseInProgress);
        await Assert.ThrowsAsync<CrmException>(() => store.SaveBoardSettingsAsync(Named(d, "Pat"), new BoardSettings { UseInProgress = false }));
        await Assert.ThrowsAsync<CrmException>(() => store.SaveBoardSettingsAsync(admin,
            new BoardSettings { ShowAttentionNeeded = false, ShowInProgress = false, ShowClosed = false }));
        await Assert.ThrowsAsync<CrmException>(() => store.SaveBoardSettingsAsync(admin, new BoardSettings { ClosedDays = 0 }));
        await store.SaveBoardSettingsAsync(admin, new BoardSettings { UseInProgress = false, ClosedDays = 14 });

        var waiting = d.Calls.First(c => c.Status == CallStatus.AttentionNeeded);
        var after = await store.AddCallNoteAsync(admin, waiting.Id, "Left a voicemail");
        Assert.Equal(CallStatus.AttentionNeeded, after.Call.Status);
        await Assert.ThrowsAsync<CrmException>(() => store.MoveCallAsync(admin, waiting.Id, CallStatus.InProgress));
        Assert.Equal(CallLane.AttentionNeeded, CallRules.Lane(CallStatus.InProgress, await store.GetBoardSettingsAsync()));
    }
}
