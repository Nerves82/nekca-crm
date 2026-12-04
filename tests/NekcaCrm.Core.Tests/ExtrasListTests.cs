using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>The extras List beside a phone log whose columns can't be changed.</summary>
public class ExtrasListTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private const string Additional = "Additional_x0020_Follow_x0020_Up";
    private static readonly CallFilter All = new() { ClosedDays = 30 };

    private sealed class Prefs : ICallListSettingsStore
    {
        public CallListSettings Saved { get; set; } = new();
        public CallListSettings Load() => Saved;
        public void Save(CallListSettings settings) => Saved = settings;
        public IListClient Connect(CallListSettings settings) => throw new NotSupportedException();
    }

    private sealed record Setup(ListCallStore Store, StaffMember Me, Call Call, FakeListClient List, FakeListClient Extras, Prefs Prefs, FixedClock Clock, FakeCrmData Data);

    private static async Task<Setup> Make(Action<FakeListClient>? changeExtras = null, Prefs? prefs = null)
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        // the real phone log: Additional Follow Up is one line of 255 characters
        var i = list.Columns.FindIndex(c => c.Name == Additional);
        list.Columns[i] = list.Columns[i] with { Type = ListColumnType.Text, MaxLength = 255 };
        var extras = FakeListClient.Extras(clock, data);
        changeExtras?.Invoke(extras);
        prefs ??= new Prefs();
        var settings = new CallListSettings { UseList = true, ListName = "Phone Log TEST", ExtrasListName = "Phone Log Extras" };
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, settings, clock, prefs, extras);
        var me = (await store.GetSignedInAsync())!;
        var call = (await store.GetBoardAsync(me, All)).First(v => !v.Call.IsClosed && v.Call.Notes.Count == 0).Call;
        return new Setup(store, me, call, list, extras, prefs, clock, data);
    }

    private static int ItemId(Call c) => CallListMap.ItemId(c)!.Value;
    private static string Text(ListItem row, string col) => Convert.ToString(row[col]) ?? "";

    [Fact]
    public async Task Later_notes_go_to_the_extras_List_without_the_255_limit()
    {
        var s = await Make();
        var before = Text(s.List.Item(ItemId(s.Call)), Additional);
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First try");
        Assert.Empty(s.Extras.Items); // the first note is the phone log's Follow Up Note, as always
        var longNote = "Spoke with caller about the application. " + new string('x', 300);
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, longNote);
        var v = await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "Third");

        var row = Assert.Single(s.Extras.Items);
        Assert.Equal(ItemId(s.Call), Convert.ToInt32(row["CallItemId"]));
        Assert.Equal($"Call #{s.Call.Number}", row["Title"]);
        Assert.Equal(2, Text(row, "FollowUpNotes").Split('\n').Length);
        Assert.Equal(before, Text(s.List.Item(ItemId(s.Call)), Additional)); // the phone log's line is left alone
        Assert.Equal(["First try", longNote, "Third"], v.Call.Notes.Select(n => n.Text));
        Assert.Equal(3, v.Call.Notes.Select(n => n.Id).Distinct().Count());
        // the board shows the same after a refresh
        await s.Store.RefreshAsync();
        var board = (await s.Store.GetBoardAsync(s.Me, All)).Single(x => x.Call.Id == s.Call.Id);
        Assert.Equal(3, board.Call.Notes.Count);
    }

    [Fact]
    public async Task A_note_with_a_status_change_goes_to_the_extras_List_and_the_status_to_the_phone_log()
    {
        var s = await Make();
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First try");
        var v = await s.Store.SetStatusAsync(s.Me, s.Call.Id, "Closed on Follow Up", "All sorted");
        Assert.Equal("Closed on Follow Up", s.List.Item(ItemId(s.Call))["Call_x0020_Status"]);
        Assert.Contains("All sorted", Text(Assert.Single(s.Extras.Items), "FollowUpNotes"));
        Assert.Equal("All sorted", v.Call.Notes[^1].Text);
    }

    [Fact]
    public async Task Appointments_go_to_the_extras_List()
    {
        var s = await Make();
        var appt = new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 60);
        var v = await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, appt);
        Assert.Equal(appt.Start, v.Call.Appointment!.Start);
        Assert.StartsWith("[APPT", Text(Assert.Single(s.Extras.Items), "Appointment"));
        Assert.DoesNotContain("APPT", Text(s.List.Item(ItemId(s.Call)), Additional));
        v = await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, null);
        Assert.Null(v.Call.Appointment);
        Assert.Single(s.Extras.Items); // the row stays, emptied
    }

    [Fact]
    public async Task An_old_appointment_line_in_the_phone_log_is_taken_out_when_the_extras_List_takes_over()
    {
        var s = await Make();
        s.List.EditInLists(ItemId(s.Call), Additional, AppointmentTag.Format(new Appointment(new DateTime(2026, 12, 6, 9, 0, 0), 30)));
        await s.Store.RefreshAsync();
        await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 60));
        Assert.DoesNotContain("APPT", Text(s.List.Item(ItemId(s.Call)), Additional));
        var v = await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, null);
        Assert.Null(v.Call.Appointment);
    }

    [Fact]
    public async Task Reminders_are_shared_through_the_extras_List()
    {
        var prefs = new Prefs();
        var s = await Make(prefs: prefs);
        // one kept on this computer from before the extras List
        prefs.Saved = prefs.Saved with { Reminders = [new SavedReminder(ItemId(s.Call), new DateTime(2026, 12, 5, 8, 0, 0), s.Me.Name, "Old")] };
        var v = await s.Store.SetReminderAsync(s.Me, s.Call.Id, new Reminder(new DateTime(2026, 12, 5, 9, 0, 0), "x", "Check in"));
        Assert.Equal("Check in", Assert.Single(v.Call.Reminders).Note);
        Assert.Empty(prefs.Saved.Reminders); // the shared one replaces it
        Assert.Contains(s.Me.Name, Text(Assert.Single(s.Extras.Items), "Reminders"));

        // someone else, on another computer, sees it
        var list2 = new FakeListClient(s.Clock, s.Data) { CanFilterRecent = false };
        list2.Me = (list2.Users[0].Name, list2.Users[0].Email);
        s.Extras.ReadFromStart();
        var other = new ListCallStore(new InMemoryCrmStore(s.Clock, s.Data with { Calls = [] }), list2,
            new CallListSettings { UseList = true, ListName = "Phone Log TEST", ExtrasListName = "Phone Log Extras" }, s.Clock, new Prefs(), s.Extras);
        var them = (await other.GetSignedInAsync())!;
        var seen = (await other.GetBoardAsync(them, All)).Single(x => x.Call.Id == s.Call.Id).Call.Reminders;
        Assert.Equal(s.Me.Name, Assert.Single(seen).For);
        Assert.False(seen[0].IsFor(them));

        v = await s.Store.SetReminderAsync(s.Me, s.Call.Id, null);
        Assert.Empty(v.Call.Reminders);
    }

    [Fact]
    public async Task An_extras_List_missing_columns_says_which_and_the_board_still_works()
    {
        var s = await Make(x => x.Columns.RemoveAll(c => c.Name == "Appointment"));
        Assert.Contains("Appointment", s.Store.ExtrasProblem);
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.SetAppointmentAsync(s.Me, s.Call.Id, new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 60)));
        Assert.Contains("extras List isn't set up", ex.Message);
        Assert.Null(s.Store.Problem);
        Assert.NotEmpty(await s.Store.GetBoardAsync(s.Me, All));
    }

    [Fact]
    public async Task An_extras_List_that_cant_be_reached_doesnt_stop_the_board()
    {
        var s = await Make(x => x.FailWith = "Couldn't find a List called \"Phone Log Extras\" on that site, or you don't have access to it.");
        Assert.Contains("Phone Log Extras", s.Store.ExtrasProblem);
        Assert.NotEmpty(await s.Store.GetBoardAsync(s.Me, All));
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First note still goes to the phone log");
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "Second"));
        Assert.Contains("Phone Log Extras", ex.Message);
    }

    [Fact]
    public void Columns_are_found_by_internal_or_shown_name_and_checked()
    {
        var ok = new CallExtrasMap(
        [
            new("field_1", "CallItemId", ListColumnType.Number),
            new("FollowUpNotes", "Notes", ListColumnType.Note),
            new("Appointment", "Appointment", ListColumnType.Text),
            new("Reminders", "Reminders", ListColumnType.Note),
        ]);
        Assert.Empty(ok.Problems);
        Assert.Equal(42, ok.CallItemIdOf(new ListItem(1, new Dictionary<string, object?> { ["field_1"] = 42.0 }, Now))); // Graph gives numbers as double
        Assert.Null(ok.CallItemIdOf(new ListItem(1, new Dictionary<string, object?>(), Now)));

        var bad = new CallExtrasMap(
        [
            new("CallItemId", "CallItemId", ListColumnType.Number),
            new("FollowUpNotes", "FollowUpNotes", ListColumnType.Text),
            new("Reminders", "Reminders", ListColumnType.Note, [], AppendOnly: true),
        ]);
        Assert.Equal(3, bad.Problems.Count);
        Assert.Contains(bad.Problems, p => p.Contains("Multiple lines of text"));
        Assert.Contains(bad.Problems, p => p.Contains("no Appointment column"));
        Assert.Contains(bad.Problems, p => p.Contains("Append changes"));
    }

    [Fact]
    public async Task Two_rows_for_one_call_use_the_first()
    {
        var s = await Make();
        var id = ItemId(s.Call);
        await s.Extras.CreateItemAsync(new Dictionary<string, object?> { ["CallItemId"] = id, ["FollowUpNotes"] = CallListMap.FormatNote(Now, "Pat Example", "From the first row") });
        await s.Extras.CreateItemAsync(new Dictionary<string, object?> { ["CallItemId"] = id, ["FollowUpNotes"] = CallListMap.FormatNote(Now, "Pat Example", "From a second row") });
        await s.Store.RefreshAsync();
        var v = (await s.Store.GetBoardAsync(s.Me, All)).Single(x => x.Call.Id == s.Call.Id);
        Assert.Equal("From the first row", Assert.Single(v.Call.Notes).Text);
    }

    [Fact]
    public void Settings_point_at_the_extras_List_with_the_same_sign_in()
    {
        var s = new CallListSettings { UseList = true, SiteUrl = "https://example.sharepoint.com/sites/FrontDesk", ListName = "Phone Log", ExtrasListName = " Phone Log Extras " };
        Assert.True(s.UseExtras);
        var x = s.ForExtras();
        Assert.Equal("Phone Log Extras", x.ListName);
        Assert.Equal(s.SiteUrl, x.SiteUrl);
        Assert.Equal(s.SignInClientId, x.SignInClientId);
        Assert.Equal("https://example.sharepoint.com/sites/Steve", (s with { ExtrasSiteUrl = "https://example.sharepoint.com/sites/Steve" }).ForExtras().SiteUrl);
        Assert.Contains((s with { ExtrasListName = "phone log" }).Problems(), p => p.Contains("different List"));
        Assert.Contains((s with { ExtrasSiteUrl = "not a site" }).Problems(), p => p.Contains("extras List's site"));
        Assert.False((s with { ExtrasListName = "" }).UseExtras);
    }
}
