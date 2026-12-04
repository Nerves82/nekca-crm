using System.Text.Json;
using NekcaCrm.Core;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

public class CallListTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private sealed record Setup(ListCallStore Store, FakeListClient List, FakeCrmData Data, FixedClock Clock, StaffMember Me);

    private static async Task<Setup> Make(bool inProgressChoice = false, Action<FakeListClient>? change = null)
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        // most tests read the whole List at once; the quick-first-look tests turn CanFilterRecent back on
        var list = new FakeListClient(clock, data, inProgressChoice) { CanFilterRecent = false };
        change?.Invoke(list);
        var inner = new InMemoryCrmStore(clock, data with { Calls = [] });
        var store = new ListCallStore(inner, list, new CallListSettings { UseList = true, ListName = "Phone Log TEST" }, clock);
        var me = await store.GetSignedInAsync();
        return new Setup(store, list, data, clock, me!);
    }

    private static readonly CallFilter All = new() { ClosedDays = 30 };

    [Fact]
    public void Settings_saved_before_my_departments_still_read()
    {
        var old = """{"UseList":true,"ListName":"Phone Log TEST","LaneOrder":["Attention Needed"]}""";
        var s = JsonSerializer.Deserialize<CallListSettings>(old)!;
        Assert.Empty(s.MyDepartments);
        Assert.Equal(["Attention Needed"], s.LaneOrder);
        var mine = Guid.NewGuid().ToString();
        var again = JsonSerializer.Deserialize<CallListSettings>(JsonSerializer.Serialize(s with { MyDepartments = [mine] }))!;
        Assert.Equal([mine], again.MyDepartments);
        Assert.Empty(s.MyLocations);
        Assert.Null(s.BoardFilter);
        var dept = Guid.NewGuid();
        var f = new CallFilter { ForMe = true, MyLocations = true, DepartmentId = dept, ServiceLocationId = Guid.NewGuid(), Search = "not kept" };
        var saved = JsonSerializer.Deserialize<CallListSettings>(JsonSerializer.Serialize(s with { BoardFilter = SavedBoardFilter.From(f) }))!.BoardFilter!;
        var back = saved.ToFilter(d => d == dept, _ => false); // the location was removed since
        Assert.Equal(new CallFilter { ForMe = true, MyLocations = true, DepartmentId = dept }, back);
        var here = JsonSerializer.Deserialize<CallListSettings>(JsonSerializer.Serialize(s with { MyLocations = [mine] }))!;
        Assert.Equal([mine], here.MyLocations);
    }

    [Fact]
    public async Task The_first_look_reads_only_the_last_month_and_the_rest_follows()
    {
        var hold = new TaskCompletionSource();
        var s = await Make(change: l => { l.WithOldRows(Now); l.HoldFullRead = hold; l.CanFilterRecent = true; });
        var first = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500 });
        Assert.Equal(1, s.List.RecentRequests);
        Assert.NotEmpty(first);
        Assert.DoesNotContain(first, v => v.Call.Reason.StartsWith("Old test call"));
        Assert.True(s.Store.LoadingHistory);

        // logging a call while the rest is still loading works, and survives the merge
        var logged = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "(802) 555-0177", CallerName = "Quick Testcaller", DepartmentId = s.Data.Groups.First(g => g.Name == "Fuel").Id,
            Reason = "Needs a call back", StatusLabel = "Attention Needed",
        });

        hold.SetResult();
        await s.Store.HistoryLoaded;
        Assert.False(s.Store.LoadingHistory);
        var all = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500 });
        Assert.Equal(4, all.Count(v => v.Call.Reason.StartsWith("Old test call")));
        Assert.Contains(all, v => v.Call.Id == logged.Call.Id);
        Assert.Equal(s.List.All.Count, all.Count);
    }

    [Fact]
    public async Task A_big_list_that_cant_filter_reads_everything_first()
    {
        var s = await Make(change: l => { l.WithOldRows(Now); l.CanFilterRecent = false; });
        var all = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500 });
        Assert.Equal(s.List.All.Count, all.Count);
        Assert.False(s.Store.LoadingHistory);
    }

    [Fact]
    public async Task Old_rows_keep_their_own_department_and_stay_out_of_the_month_window()
    {
        var s = await Make(change: l => l.WithOldRows(Now));
        await s.Store.GetBoardAsync(s.Me, new CallFilter());
        await s.Store.HistoryLoaded; // older rows arrive after the quick first look
        var all = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500 });
        var groups = await s.Store.GetGroupsAsync();
        // a department that's no longer a choice shows as the List has it (retired, so it isn't offered for new calls)
        var gone = all.Single(v => v.Call.Reason.Contains("75 days")).Call.DepartmentId;
        Assert.Equal("AA Weatherization", groups.Single(g => g.Id == gone).Name);
        Assert.True(groups.Single(g => g.Id == gone).Retired);
        // no department at all stays empty
        Assert.Equal(Guid.Empty, all.Single(v => v.Call.Reason.Contains("200 days")).Call.DepartmentId);

        var month = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500, Since = Now.AddDays(-CallRules.HistoryDays) });
        Assert.DoesNotContain(month, v => v.Call.Reason.StartsWith("Old test call"));
        var twoMonths = await s.Store.GetBoardAsync(s.Me, new CallFilter { ClosedDays = 36500, Since = Now.AddDays(-2 * CallRules.HistoryDays) });
        Assert.Single(twoMonths, v => v.Call.Reason.StartsWith("Old test call"));
    }

    [Fact]
    public async Task The_board_shows_the_lists_calls_with_the_apps_departments()
    {
        var s = await Make();
        Assert.Equal("Robin Frontdesk", s.Me.Name);
        Assert.True(s.Me.SeesAllCalls);
        var board = await s.Store.GetBoardAsync(s.Me, All);
        Assert.Equal(s.List.All.Count, board.Count);
        var fuel = s.Data.Groups.First(g => g.Name == "Fuel").Id;
        var fuelRows = s.List.All.Count(i => (string?)i["Department"] == "AA Fuel");
        Assert.Equal(fuelRows, board.Count(v => v.Call.DepartmentId == fuel));
        Assert.Contains(await s.Store.GetGroupsAsync(), g => g.Id == fuel && !g.Retired);
        // the List's choices, under the app's names where they match ("IP/ Canaan" is the app's IP/Canaan)
        Assert.Equal(["North", "South", "IP/Canaan"], (await s.Store.GetServiceLocationsAsync()).Select(l => l.Name));
        // callers whose number matches a saved contact show as that contact
        Assert.Contains(board, v => v.CallerSaved);
    }

    [Fact]
    public async Task Logging_a_call_adds_a_row_in_the_lists_words()
    {
        var s = await Make();
        var housing = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var south = (await s.Store.GetServiceLocationsAsync()).First(l => l.Name == "South");
        var lee = (await s.Store.GetStaffAsync()).First(x => x.Name == "Lee Sample");
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "802-555-0177", CallerName = "Testy McFakerson", Town = "Newport", DepartmentId = housing.Id,
            Reason = "Rent help question", Details = "Behind two months", RequestedStaffId = lee.Id, Status = CallStatus.AttentionNeeded,
            ServiceLocationId = south.Id, HighImportance = true,
        });
        var row = s.List.Item(v.Call.ListId!.Value);
        Assert.Equal("AA Housing", row["Department"]);
        Assert.Equal("(802) 555-0177", row["Caller_x0020_Phone_x0020_Number"]);
        Assert.Equal("Testy McFakerson", row["Name_x0020_of_x0020_Caller"]);
        Assert.Equal("Rent help question — Behind two months", row["Reason_x0020_for_x0020_Call"]);
        Assert.Equal("Attention Needed", row["Call_x0020_Status"]);
        Assert.Equal("South", row["Service_x0020_Location"]);
        Assert.Equal(true, row["High_x0020_Importance"]);
        Assert.Equal("13", row["Call_x0020_Answered_x0020_ByLookupId"]); // Robin is the 4th site user
        Assert.Equal(s.List.Users.First(u => u.Name == "Lee Sample").LookupId.ToString(), row["NEKCA_x0020_Staff_x0020_Caller_x0020_RequestedLookupId"]);
        Assert.Equal(s.Me.Id, v.Call.AnsweredBy);
        Assert.False(v.CallerSaved);
        Assert.Contains(await s.Store.FindCallersAsync(s.Me, "8025550177"), c => c.DisplayName == "McFakerson, Testy");
    }

    [Fact]
    public async Task Notes_go_in_follow_up_columns_and_leave_the_status_alone()
    {
        var s = await Make();
        var waiting = (await s.Store.GetBoardAsync(s.Me, All)).First(v => v.Call.StatusLabel == "Attention Needed" && v.Call.Notes.Count == 0);

        var after = await s.Store.AddCallNoteAsync(s.Me, waiting.Call.Id, "Left a voicemail");
        // one to one with the List: a note is a note, the status stays what the List says
        Assert.Equal("Attention Needed", after.Call.StatusLabel);
        Assert.Equal(CallStatus.AttentionNeeded, after.Call.Status);
        var row = s.List.Item(waiting.Call.ListId!.Value);
        Assert.Equal("[Robin Frontdesk - 12/02/26 3:00 PM {Left a voicemail}]", row["Follow_x0020_Up_x0020_Note"]);
        Assert.Equal("Left a voicemail", Assert.Single(after.Call.Notes).Text);
        Assert.Equal("Attention Needed", row["Call_x0020_Status"]);
        Assert.Equal("13", row["Followed_x0020_Up_x0020_ByLookupId"]);

        s.Clock.Now = Now.AddMinutes(30);
        await s.Store.AddCallNoteAsync(s.Me, waiting.Call.Id, "Spoke with caller,\nappointment set");
        var again = (await s.Store.GetCallAsync(s.Me, waiting.Call.Id))!;
        Assert.Equal(2, again.Call.Notes.Count);
        Assert.Equal("Spoke with caller, appointment set", again.Call.Notes[1].Text);
        Assert.Equal(s.Me.Id, again.Call.Notes[1].By);
        // newest first, in Follow Up Note; Additional Follow Up is left alone
        Assert.Equal("[Robin Frontdesk - 12/02/26 3:30 PM {Spoke with caller, appointment set}]\n[Robin Frontdesk - 12/02/26 3:00 PM {Left a voicemail}]",
            s.List.Item(waiting.Call.ListId!.Value)["Follow_x0020_Up_x0020_Note"]);
        Assert.Null(s.List.Item(waiting.Call.ListId!.Value)["Additional_x0020_Follow_x0020_Up"]);

        var closed = await s.Store.MoveCallAsync(s.Me, waiting.Call.Id, CallStatus.ClosedFollowUp);
        Assert.True(closed.Call.IsClosed);
        Assert.Equal("Closed on Follow Up", s.List.Item(waiting.Call.ListId!.Value)["Call_x0020_Status"]);
    }

    [Fact]
    public async Task A_requested_column_that_takes_one_person_is_reported_and_gets_only_the_first()
    {
        var several = await Make();
        Assert.False(await ((IListStatuses)several.Store).OnePersonPerCallAsync());

        const string col = "NEKCA_x0020_Staff_x0020_Caller_x0020_Requested";
        var s = await Make(change: l =>
        {
            var i = l.Columns.FindIndex(c => c.Name == col);
            l.Columns[i] = l.Columns[i] with { Multi = false };
        });
        Assert.True(await ((IListStatuses)s.Store).OnePersonPerCallAsync());
        var dept = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var staff = (await s.Store.GetStaffAsync()).Where(x => x.Id != s.Me.Id).Take(2).ToList();
        var view = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "8025550142", CallerName = "Single Testperson", DepartmentId = dept.Id, Reason = "Test",
            RequestedStaffIds = staff.Select(x => x.Id).ToList(),
        });
        // the List keeps one person, so the call shows the one that was saved
        Assert.Equal([staff[0].Id], view.Call.RequestedStaffIds);
    }

    [Fact]
    public async Task Lanes_are_the_Lists_own_status_choices()
    {
        var s = await Make();
        var statuses = (IListStatuses)s.Store;
        Assert.Equal(["Closed on First Contact", "Attention Needed", "Closed on Follow Up"], (await statuses.GetStatusChoicesAsync()).ToArray());

        var waiting = (await s.Store.GetBoardAsync(s.Me, All)).First(v => v.Call.StatusLabel == "Attention Needed" && v.Call.Notes.Count == 0);
        // the List doesn't need a note to close a call, so neither does the board
        var done = await statuses.SetStatusAsync(s.Me, waiting.Call.Id, "closed on follow up");
        Assert.Equal("Closed on Follow Up", done.Call.StatusLabel);
        Assert.True(done.Call.IsClosed);
        Assert.Equal("Closed on Follow Up", s.List.Item(waiting.Call.ListId!.Value)["Call_x0020_Status"]);

        var back = await statuses.SetStatusAsync(s.Me, waiting.Call.Id, "Attention Needed", "Caller rang again");
        Assert.Equal("Attention Needed", back.Call.StatusLabel);
        Assert.StartsWith("[Robin Frontdesk - ", (string)s.List.Item(waiting.Call.ListId!.Value)["Follow_x0020_Up_x0020_Note"]!);
        Assert.Equal("Caller rang again", back.Call.Notes[^1].Text);

        await Assert.ThrowsAsync<CrmException>(() => statuses.SetStatusAsync(s.Me, waiting.Call.Id, "In Progress"));
        // the app's own In progress lane doesn't exist on this List
        await Assert.ThrowsAsync<CrmException>(() => s.Store.MoveCallAsync(s.Me, waiting.Call.Id, CallStatus.InProgress));
    }

    [Fact]
    public async Task New_calls_take_the_Lists_status_and_an_extra_choice_becomes_a_lane()
    {
        var s = await Make(inProgressChoice: true);
        var statuses = (IListStatuses)s.Store;
        Assert.Contains("In Progress", await statuses.GetStatusChoicesAsync());
        var dept = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "8025550123", CallerName = "Fake Person", DepartmentId = dept.Id, Reason = "Question", StatusLabel = "In Progress",
        });
        Assert.Equal("In Progress", v.Call.StatusLabel);
        Assert.Equal("In Progress", s.List.Item(v.Call.ListId!.Value)["Call_x0020_Status"]);
        await Assert.ThrowsAsync<CrmException>(() => s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "8025550124", CallerName = "Fake Person", DepartmentId = dept.Id, Reason = "Question", StatusLabel = "Made up",
        }));
    }

    [Fact]
    public async Task Opening_a_call_uses_the_copy_and_Refresh_reads_the_List_now()
    {
        var s = await Make();
        var board = await s.Store.GetBoardAsync(s.Me, All);
        Assert.Equal(Now, s.Store.LastSynced);
        Assert.False(s.Store.Syncing);

        // opening a call doesn't wait for Microsoft 365, even when its copy is old or the List is slow
        s.Clock.Now = Now + ListCallStore.RefreshAfter + TimeSpan.FromSeconds(5);
        s.List.FailWith = "offline";
        Assert.NotNull(await s.Store.GetCallAsync(s.Me, board[0].Call.Id));
        Assert.Equal(Now, s.Store.LastSynced);
        s.List.FailWith = null;

        s.List.EditInLists(board[0].Call.ListId!.Value, "Reason_x0020_for_x0020_Call", "Changed in Lists");
        await s.Store.RefreshAsync();
        Assert.Equal(s.Clock.Now, s.Store.LastSynced);
        Assert.Equal("Changed in Lists", (await s.Store.GetCallAsync(s.Me, board[0].Call.Id))!.Call.Reason);
    }

    [Fact]
    public async Task Choices_changed_in_Lists_show_without_a_restart()
    {
        var s = await Make();
        var statuses = (IListStatuses)s.Store;
        Assert.DoesNotContain("Waiting on Caller", await statuses.GetStatusChoicesAsync());
        var i = s.List.Columns.FindIndex(c => c.DisplayName == "Call Status");
        s.List.Columns[i] = s.List.Columns[i] with { Choices = [.. FakeListClient.StatusChoices, "Waiting on Caller"] };
        var j = s.List.Columns.FindIndex(c => c.DisplayName == "Service Location");
        s.List.Columns[j] = s.List.Columns[j] with { Choices = ["North", "South", "IP/ Canaan", "Online"] };

        // within a minute the board uses the choices it has
        Assert.DoesNotContain("Waiting on Caller", await statuses.GetStatusChoicesAsync());
        s.Clock.Now = Now + ListCallStore.ChoicesRefreshAfter + TimeSpan.FromSeconds(1);
        Assert.Contains("Waiting on Caller", await statuses.GetStatusChoicesAsync());
        Assert.Contains(await s.Store.GetServiceLocationsAsync(), l => l.Name == "Online");

        // if the List can't be reached, the choices it had stay
        s.List.FailWith = "offline";
        s.Clock.Now += ListCallStore.ChoicesRefreshAfter + TimeSpan.FromSeconds(1);
        Assert.Contains("Waiting on Caller", await statuses.GetStatusChoicesAsync());
    }

    [Fact]
    public async Task Changes_made_in_Lists_show_after_a_refresh()
    {
        var s = await Make();
        var first = (await s.Store.GetBoardAsync(s.Me, All))[0];
        s.List.EditInLists(first.Call.ListId!.Value, "Reason_x0020_for_x0020_Call", "Changed in Lists");
        // within the refresh window the board uses its copy
        Assert.NotEqual("Changed in Lists", (await s.Store.GetCallAsync(s.Me, first.Call.Id))!.Call.Reason);
        // the board's refresh reads the changes; opening the call then shows them
        s.Clock.Now = Now + ListCallStore.RefreshAfter + TimeSpan.FromSeconds(1);
        await s.Store.GetBoardAsync(s.Me, All);
        Assert.Equal("Changed in Lists", (await s.Store.GetCallAsync(s.Me, first.Call.Id))!.Call.Reason);

        await s.List.DeleteItemAsync(first.Call.ListId!.Value);
        s.Clock.Now += ListCallStore.RefreshAfter + TimeSpan.FromSeconds(1);
        await s.Store.GetBoardAsync(s.Me, All);
        Assert.Null(await s.Store.GetCallAsync(s.Me, first.Call.Id));
    }

    [Fact]
    public async Task Rows_are_read_once_and_again_only_when_they_or_the_columns_change()
    {
        var s = await Make();
        // (a call's notes list is made when its row is read, so the same list means it wasn't read again)
        var board = await s.Store.GetBoardAsync(s.Me, All);
        var (first, other) = (board[0], board[1]);
        Assert.Same(first.Call.Notes, (await s.Store.GetCallAsync(s.Me, first.Call.Id))!.Call.Notes);

        // the columns are read again after a minute; the same columns keep the calls already read
        s.Clock.Now = Now + ListCallStore.ChoicesRefreshAfter + TimeSpan.FromSeconds(1);
        await s.Store.GetBoardAsync(s.Me, All);
        Assert.Same(first.Call.Notes, (await s.Store.GetCallAsync(s.Me, first.Call.Id))!.Call.Notes);

        // a row changed in Lists is read again; the others aren't
        s.List.EditInLists(first.Call.ListId!.Value, "Reason_x0020_for_x0020_Call", "Changed in Lists");
        s.Clock.Now += ListCallStore.RefreshAfter + TimeSpan.FromSeconds(1);
        await s.Store.GetBoardAsync(s.Me, All);
        Assert.Equal("Changed in Lists", (await s.Store.GetCallAsync(s.Me, first.Call.Id))!.Call.Reason);
        Assert.Same(other.Call.Notes, (await s.Store.GetCallAsync(s.Me, other.Call.Id))!.Call.Notes);

        // a column change in Lists (a new status choice) reads every row again with the new choices
        var i = s.List.Columns.FindIndex(c => c.Name == "Call_x0020_Status");
        s.List.Columns[i] = s.List.Columns[i] with { Choices = [.. s.List.Columns[i].Choices, "Waiting on Caller"] };
        s.Clock.Now += ListCallStore.ChoicesRefreshAfter + TimeSpan.FromSeconds(1);
        await s.Store.GetBoardAsync(s.Me, All);
        Assert.Contains("Waiting on Caller", await ((IListStatuses)s.Store).GetStatusChoicesAsync());
        Assert.NotSame(other.Call.Notes, (await s.Store.GetCallAsync(s.Me, other.Call.Id))!.Call.Notes);
    }

    [Fact]
    public async Task Undo_deletes_the_row_just_logged()
    {
        var s = await Make();
        var fuel = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Fuel");
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry { Phone = "8025550166", CallerName = "Fakey Testcase", DepartmentId = fuel.Id, Reason = "Test" });
        var count = s.List.All.Count;
        await s.Store.UndoLogCallAsync(s.Me, v.Call.Id);
        Assert.Equal(count - 1, s.List.All.Count);
        var old = (await s.Store.GetBoardAsync(s.Me, All))[0];
        await Assert.ThrowsAsync<CrmException>(() => s.Store.UndoLogCallAsync(s.Me, old.Call.Id));
    }

    [Fact]
    public async Task A_list_missing_columns_or_unreachable_says_so_plainly()
    {
        var s = await Make(change: l => l.Columns.RemoveAll(c => c.DisplayName == "Call Status"));
        Assert.Null(s.Me);
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.GetBoardAsync(new StaffMember { SeesAllCalls = true }, All));
        Assert.Contains("Call Status", ex.Message);
        Assert.Contains("Call Status", s.Store.Problem);

        var down = await Make(change: l => l.FailWith = "Couldn't reach Microsoft 365.");
        Assert.Null(down.Me);
        Assert.Equal("Couldn't reach Microsoft 365.", down.Store.Problem);
        Assert.NotEmpty(await down.Store.GetStaffAsync()); // the app still opens on its own data
    }

    [Fact]
    public async Task Departments_and_locations_are_changed_in_the_list_not_here()
    {
        var s = await Make();
        await Assert.ThrowsAsync<CrmException>(() => s.Store.SaveServiceLocationAsync(s.Me, new ServiceLocation(Guid.NewGuid(), "East")));
        await Assert.ThrowsAsync<CrmException>(() => s.Store.RemoveGroupAsync(s.Me, Guid.NewGuid()));
    }

    [Fact]
    public void Note_lines_read_back()
    {
        var at = new DateTimeOffset(2026, 12, 2, 15, 4, 0, TimeSpan.Zero).ToLocalTime();
        var line = CallListMap.FormatNote(at, "Pat Example", "Called back");
        Assert.EndsWith("· Pat Example: Called back", line);
    }

    [Theory]
    [InlineData("https://contoso.sharepoint.com/sites/FrontDesk", "contoso.sharepoint.com", "/sites/FrontDesk")]
    [InlineData("https://contoso.sharepoint.com/sites/FrontDesk/Lists/Phone%20Log/AllItems.aspx", "contoso.sharepoint.com", "/sites/FrontDesk")]
    [InlineData("https://contoso.sharepoint.com/", "contoso.sharepoint.com", "")]
    [InlineData("https://contoso-my.sharepoint.com/personal/pat_contoso_org/Lists/Phone%20Log%20TEST/AllItems.aspx", "contoso-my.sharepoint.com", "/personal/pat_contoso_org")]
    public void Site_addresses_are_understood(string url, string host, string path)
    {
        Assert.Equal((host, path), new CallListSettings { SiteUrl = url }.Site());
    }

    [Fact]
    public void Settings_problems()
    {
        Assert.Empty(new CallListSettings().Problems());
        var bad = new CallListSettings { UseList = true, UseOwnApp = true, SiteUrl = "http://example.com", ClientId = "nope" }.Problems().ToList();
        Assert.Equal(2, bad.Count);
        Assert.Contains("sharing link", new CallListSettings { UseList = true, SiteUrl = "https://contoso-my.sharepoint.com/:l:/g/personal/pat/abc", ClientId = Guid.NewGuid().ToString() }.Problems().Single());
        Assert.Empty(new CallListSettings { UseList = true, SiteUrl = "https://contoso.sharepoint.com/sites/A", ClientId = Guid.NewGuid().ToString() }.Problems());
        Assert.Contains("https://graph.microsoft.com/Sites.Selected", new CallListSettings { UseOwnApp = true }.Scopes);
    }

    [Fact]
    public void Microsofts_sign_in_app_needs_no_app_registration()
    {
        var s = new CallListSettings { UseList = true, SiteUrl = "https://contoso.sharepoint.com/sites/A" };
        Assert.Empty(s.Problems());
        Assert.Equal(CallListSettings.MicrosoftGraphToolsClientId, s.SignInClientId);
        // there is no site grant without NEKCA's own app, so Sites.Selected would see nothing
        Assert.Contains("https://graph.microsoft.com/Sites.ReadWrite.All", (s with { SitesPermission = "Sites.Selected" }).Scopes);
        var own = s with { UseOwnApp = true, ClientId = " 11111111-2222-3333-4444-555555555555 " };
        Assert.Equal("11111111-2222-3333-4444-555555555555", own.SignInClientId);
        Assert.Contains("app registration", (s with { UseOwnApp = true }).Problems().Single());
    }

    [Theory]
    [InlineData("AADSTS65001: The user or administrator has not consented to use the application", "administrator to approve")]
    [InlineData("AADSTS90094: The grant requires admin permission.", "administrator to approve")]
    [InlineData("AADSTS53003: Access has been blocked by Conditional Access policies.", "sign-in rules")]
    [InlineData("AADSTS700016: Application with identifier 'x' was not found", "app ID")]
    [InlineData("The operation was canceled.", "closed before")]
    [InlineData("The Microsoft sign-in timed out.", "timed out")]
    [InlineData("Something else went wrong", "didn't finish")]
    public void Sign_in_failures_are_explained(string message, string expected)
    {
        var ex = new InvalidOperationException("Authentication failed", new Exception(message));
        Assert.Contains(expected, CallListSettings.SignInProblem(ex));
    }

    [Fact]
    public void Graph_columns_and_rows_are_read()
    {
        using var cols = JsonDocument.Parse("""
            {"value":[
              {"name":"Call_x0020_Status","displayName":"Call Status","choice":{"allowTextEntry":false,"choices":["Attention Needed","Closed on Follow Up"]}},
              {"name":"Reason","displayName":"Reason for Call","text":{"allowMultipleLines":true}},
              {"name":"Who","displayName":"Call Answered By","personOrGroup":{}},
              {"name":"VM","displayName":"Originated From a VM","boolean":{}},
              {"name":"Modified","displayName":"Modified","readOnly":true,"dateTime":{}}
            ]}
            """);
        var c = GraphListClient.ParseColumns(cols.RootElement);
        Assert.Equal(ListColumnType.Choice, c[0].Type);
        Assert.Equal(["Attention Needed", "Closed on Follow Up"], c[0].Choices);
        Assert.Equal(ListColumnType.Note, c[1].Type);
        Assert.Equal(ListColumnType.Person, c[2].Type);
        Assert.Equal(ListColumnType.Boolean, c[3].Type);
        Assert.True(c[4].ReadOnly);

        using var item = JsonDocument.Parse("""
            {"id":"42","lastModifiedDateTime":"2026-12-02T15:00:00Z",
             "fields":{"Title":"1001","WhoLookupId":"13","VM":true,"Count":3,"Tags":["a"]}}
            """);
        var i = GraphListClient.ParseItem(item.RootElement);
        Assert.Equal(42, i.Id);
        Assert.Equal("13", i["WhoLookupId"]);
        Assert.Equal(true, i["VM"]);
        Assert.Equal(3.0, i["Count"]);
        Assert.Equal("a", i["Tags"]);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero), i.Modified);
    }

    [Fact]
    public void Multi_value_columns_are_read_and_written_the_way_SharePoint_needs()
    {
        using var cols = JsonDocument.Parse("""
            {"value":[
              {"name":"Department","displayName":"Department","choice":{"displayAs":"checkBoxes","choices":["AA Housing","AA Fuel"]}},
              {"name":"Who","displayName":"Call Answered By","personOrGroup":{"allowMultipleSelection":true}},
              {"name":"Status","displayName":"Call Status","choice":{"displayAs":"dropDownMenu","choices":["Attention Needed"]}},
              {"name":"Town","displayName":"Town of Caller","location":{}}
            ]}
            """);
        var c = GraphListClient.ParseColumns(cols.RootElement);
        Assert.True(c[0].Multi);
        Assert.True(c[1].Multi);
        Assert.False(c[2].Multi);
        Assert.Equal(ListColumnType.Other, c[3].Type);

        // a single value sent to a multi-value column makes SharePoint answer 500 generalException
        var wire = GraphListClient.Wire(new Dictionary<string, object?>
        {
            ["Department"] = "AA Housing", ["WhoLookupId"] = "13", ["Status"] = "Attention Needed",
            ["When"] = new DateTimeOffset(2026, 12, 3, 9, 30, 0, TimeSpan.FromHours(-5)),
        }, c);
        Assert.Equal("Collection(Edm.String)", wire["Department@odata.type"]);
        Assert.Equal(["AA Housing"], (string[])wire["Department"]!);
        Assert.Equal("Collection(Edm.String)", wire["WhoLookupId@odata.type"]);
        Assert.Equal(["13"], (string[])wire["WhoLookupId"]!);
        Assert.Equal("Attention Needed", wire["Status"]);
        Assert.False(wire.ContainsKey("Status@odata.type"));
        Assert.Equal("2026-12-03T14:30:00Z", wire["When"]);

        using var item = JsonDocument.Parse("""
            {"id":"7","fields":{"Department":["AA Fuel","AA Housing"],"Who":[{"LookupId":14,"LookupValue":"Sam Fuel","Email":"sam@example.org"},{"LookupId":15,"LookupValue":"Lee Sample"}]}}
            """);
        var i = GraphListClient.ParseItem(item.RootElement);
        Assert.Equal("AA Fuel", i["Department"]);
        Assert.Equal("14,15", i["WhoLookupId"]);

        // several people go to a multi-person column as they are
        var many = GraphListClient.Wire(new Dictionary<string, object?> { ["WhoLookupId"] = new[] { "13", "14" } }, c);
        Assert.Equal(["13", "14"], (string[])many["WhoLookupId"]!);
    }

    [Fact]
    public async Task A_call_can_be_for_several_people()
    {
        var s = await Make();
        var dept = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var staff = await s.Store.GetStaffAsync();
        var lee = staff.First(x => x.Name == "Lee Sample");
        var pat = staff.First(x => x.Name != "Lee Sample" && x.Id != s.Me.Id);
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "8025550190", CallerName = "Fake Caller", DepartmentId = dept.Id, Reason = "Question", RequestedStaffIds = [lee.Id, pat.Id],
        });
        Assert.Equal([lee.Id, pat.Id], v.Call.RequestedStaffIds);
        var lookups = $"{s.List.Users.First(u => u.Name == lee.Name).LookupId},{s.List.Users.First(u => u.Name == pat.Name).LookupId}";
        Assert.Equal(lookups, s.List.Item(v.Call.ListId!.Value)["NEKCA_x0020_Staff_x0020_Caller_x0020_RequestedLookupId"]);

        // both see it under "For me"
        Assert.Contains(await s.Store.GetBoardAsync(pat, new CallFilter { ForMe = true, ClosedDays = 30 }), x => x.Call.Id == v.Call.Id);

        var changed = await s.Store.UpdateCallAsync(s.Me, v.Call.Id, [pat.Id], false, false, null);
        Assert.Equal([pat.Id], changed.Call.RequestedStaffIds);
    }

    [Fact]
    public async Task A_column_the_List_refuses_is_named_and_the_call_is_still_saved()
    {
        var s = await Make(change: l => l.RefuseField = "Town_x0020_of_x0020_Caller");
        var dept = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.LogCallAsync(s.Me, new CallEntry
        {
            Phone = "8025550189", CallerName = "Fake Caller", Town = "Newport", DepartmentId = dept.Id, Reason = "Question",
        }));
        Assert.Contains("was saved", ex.Message);
        Assert.Contains("Town of Caller", ex.Message);
        Assert.DoesNotContain("Reason for Call", ex.Message);
        var row = s.List.Items.Last();
        Assert.Equal("Question", row["Reason_x0020_for_x0020_Call"]);
        Assert.False(row.Fields.ContainsKey("Town_x0020_of_x0020_Caller"));
    }

    [Fact]
    public async Task Columns_of_unknown_kinds_are_left_alone_when_logging()
    {
        var s = await Make(change: l =>
        {
            var t = l.Columns.FindIndex(c => c.DisplayName == "Town of Caller");
            l.Columns[t] = l.Columns[t] with { Type = ListColumnType.Other };
        });
        var dept = (await s.Store.GetGroupsAsync()).First(g => g.Name == "Housing");
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry { Phone = "8025550188", CallerName = "Fake Caller", Town = "Newport", DepartmentId = dept.Id, Reason = "Question" });
        Assert.False(s.List.Item(v.Call.ListId!.Value).Fields.ContainsKey("Town_x0020_of_x0020_Caller"));
    }
}

public class CallListCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Test_connection_reports_columns_and_rows()
    {
        var list = new FakeListClient(new FixedClock(Now), FakeCrmData.Generate(Now), calls: 12);
        var check = await CallListCheck.RunAsync(list);
        Assert.True(check.Ok);
        Assert.Equal(12, check.Rows);
        Assert.Equal(16, check.Found.Count);
        Assert.Contains("Robin Frontdesk", check.SignedInAs);

        list.Columns.RemoveAll(c => c.DisplayName is "Department" or "High Importance");
        check = await CallListCheck.RunAsync(list);
        Assert.False(check.Ok);
        Assert.Equal(["Department"], check.Missing);
        Assert.Equal(["High Importance"], check.Optional);

        list.FailWith = "Couldn't reach Microsoft 365.";
        check = await CallListCheck.RunAsync(list);
        Assert.Equal("Couldn't reach Microsoft 365.", check.Problem);
    }
}
