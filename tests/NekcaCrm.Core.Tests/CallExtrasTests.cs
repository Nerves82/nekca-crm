using System.Text.Json;
using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>Call extras (later notes, appointments, reminders) in the app's database beside a locked phone log.</summary>
public class CallExtrasTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private const string Additional = "Additional_x0020_Follow_x0020_Up";
    private static readonly CallFilter All = new() { ClosedDays = 30 };
    private static readonly CallListSettings Settings = new()
    {
        UseList = true, SiteUrl = "https://example.sharepoint.com/sites/FrontDesk", ListName = "Phone Log TEST",
        ExtrasServer = "nekca-client-server", ExtrasDatabase = "nekca_client",
    };

    private sealed class Prefs : ICallListSettingsStore
    {
        public CallListSettings Saved { get; set; } = new();
        public CallListSettings Load() => Saved;
        public void Save(CallListSettings settings) => Saved = settings;
        public IListClient Connect(CallListSettings settings) => throw new NotSupportedException();
    }

    private sealed record Setup(ListCallStore Store, StaffMember Me, Call Call, FakeListClient List, InMemoryCallExtrasStore Extras, Prefs Prefs, FixedClock Clock, FakeCrmData Data);

    private static async Task<Setup> Make(InMemoryCallExtrasStore? extras = null, Prefs? prefs = null)
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        // the real phone log: Additional Follow Up is one line of 255 characters
        var i = list.Columns.FindIndex(c => c.Name == Additional);
        list.Columns[i] = list.Columns[i] with { Type = ListColumnType.Text, MaxLength = 255 };
        extras ??= new InMemoryCallExtrasStore(clock);
        prefs ??= new Prefs();
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, Settings, clock, prefs, extras);
        var me = (await store.GetSignedInAsync())!;
        var call = (await store.GetBoardAsync(me, All)).First(v => !v.Call.IsClosed && v.Call.Notes.Count == 0).Call;
        return new Setup(store, me, call, list, extras, prefs, clock, data);
    }

    private static int ItemId(Call c) => CallListMap.ItemId(c)!.Value;
    private static string Text(ListItem row, string col) => Convert.ToString(row[col]) ?? "";
    private static async Task<CallExtra> Saved(Setup s) => (await s.Extras.GetChangesAsync(Settings.PhoneLogKey, 0)).Changed.Single(x => x.ItemId == ItemId(s.Call));

    [Fact]
    public async Task Later_notes_go_to_the_database_without_the_255_limit()
    {
        var s = await Make();
        var before = Text(s.List.Item(ItemId(s.Call)), Additional);
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First try");
        Assert.Empty((await s.Extras.GetChangesAsync(Settings.PhoneLogKey, 0)).Changed); // the first note is the phone log's Follow Up Note
        var longNote = "Spoke with caller about the application. " + new string('x', 300);
        s.Clock.Now += TimeSpan.FromMinutes(1);
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, longNote);
        s.Clock.Now += TimeSpan.FromMinutes(1);
        var v = await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "Third");

        var x = await Saved(s);
        Assert.Equal(s.Call.Number, x.CallNumber);
        Assert.Equal([longNote, "Third"], x.Notes.Select(n => n.Text));
        Assert.Equal(s.Me.Email, x.Notes[0].ByEmail);
        Assert.Equal(before, Text(s.List.Item(ItemId(s.Call)), Additional)); // the phone log's line is left alone
        Assert.Equal(["First try", longNote, "Third"], v.Call.Notes.Select(n => n.Text));
        Assert.All(v.Call.Notes, n => Assert.Equal(s.Me.Id, n.By));
        // the phone log still says who followed up last
        Assert.NotNull(s.List.Item(ItemId(s.Call))["Followed_x0020_Up_x0020_ByLookupId"]);
        await s.Store.RefreshAsync();
        Assert.Equal(3, (await s.Store.GetBoardAsync(s.Me, All)).Single(b => b.Call.Id == s.Call.Id).Call.Notes.Count);
    }

    [Fact]
    public async Task A_note_with_a_status_change_goes_to_the_database_and_the_status_to_the_phone_log()
    {
        var s = await Make();
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First try");
        var v = await s.Store.SetStatusAsync(s.Me, s.Call.Id, "Closed on Follow Up", "All sorted");
        Assert.Equal("Closed on Follow Up", s.List.Item(ItemId(s.Call))["Call_x0020_Status"]);
        Assert.Equal("All sorted", Assert.Single((await Saved(s)).Notes).Text);
        Assert.Equal("All sorted", v.Call.Notes[^1].Text);
    }

    [Fact]
    public async Task Appointments_go_to_the_database_and_an_old_phone_log_line_is_taken_out()
    {
        var s = await Make();
        s.List.EditInLists(ItemId(s.Call), Additional, AppointmentTag.Format(new Appointment(new DateTime(2026, 12, 6, 9, 0, 0), 30)));
        await s.Store.RefreshAsync();
        var appt = new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 60, "North", ["Sam Placeholder"]);
        var v = await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, appt);
        Assert.Equal(appt.Start, v.Call.Appointment!.Start);
        Assert.Equal(appt, (await Saved(s)).Appointment);
        Assert.DoesNotContain("APPT", Text(s.List.Item(ItemId(s.Call)), Additional));
        v = await s.Store.SetAppointmentAsync(s.Me, s.Call.Id, null);
        Assert.Null(v.Call.Appointment);
    }

    [Fact]
    public async Task Reminders_are_shared_through_the_database()
    {
        var prefs = new Prefs();
        var s = await Make(prefs: prefs);
        // one kept on this computer from before
        prefs.Saved = prefs.Saved with { Reminders = [new SavedReminder(ItemId(s.Call), new DateTime(2026, 12, 5, 8, 0, 0), s.Me.Name, "Old")] };
        var v = await s.Store.SetReminderAsync(s.Me, s.Call.Id, new Reminder(new DateTime(2026, 12, 5, 9, 0, 0), "x", "Check in"));
        Assert.Equal("Check in", Assert.Single(v.Call.Reminders).Note);
        Assert.Empty(prefs.Saved.Reminders); // the shared one replaces it
        Assert.Equal(s.Me.Name, Assert.Single((await Saved(s)).Reminders).For);

        // someone else, on another computer, sees it
        var list2 = new FakeListClient(s.Clock, s.Data) { CanFilterRecent = false };
        list2.Me = (list2.Users[0].Name, list2.Users[0].Email);
        var other = new ListCallStore(new InMemoryCrmStore(s.Clock, s.Data with { Calls = [] }), list2, Settings, s.Clock, new Prefs(), s.Extras);
        var them = (await other.GetSignedInAsync())!;
        var seen = (await other.GetBoardAsync(them, All)).Single(x => x.Call.Id == s.Call.Id).Call.Reminders;
        Assert.Equal(s.Me.Name, Assert.Single(seen).For);
        Assert.False(seen[0].IsFor(them));

        v = await s.Store.SetReminderAsync(s.Me, s.Call.Id, null);
        Assert.Empty(v.Call.Reminders);
    }

    [Fact]
    public async Task Changes_made_on_another_computer_show_after_a_refresh()
    {
        var s = await Make();
        await s.Extras.AddNoteAsync(Settings.PhoneLogKey, ItemId(s.Call), s.Call.Number, new CallExtraNote(Guid.NewGuid(), Now, "Pat Example", null, "From another computer"));
        await s.Store.RefreshAsync();
        var v = (await s.Store.GetBoardAsync(s.Me, All)).Single(x => x.Call.Id == s.Call.Id);
        Assert.Equal("From another computer", Assert.Single(v.Call.Notes).Text);
        // a test List and the real one never mix
        await s.Extras.AddNoteAsync("example.sharepoint.com/sites/frontdesk/phone log", ItemId(s.Call), 1, new CallExtraNote(Guid.NewGuid(), Now, "Pat Example", null, "Real List"));
        await s.Store.RefreshAsync();
        Assert.Single((await s.Store.GetBoardAsync(s.Me, All)).Single(x => x.Call.Id == s.Call.Id).Call.Notes);
    }

    [Fact]
    public async Task A_database_that_cant_be_reached_doesnt_stop_the_board()
    {
        var down = new InMemoryCallExtrasStore { FailWith = "The call extras database can't be reached: check the internet connection." };
        var s = await Make(down);
        Assert.Contains("can't be reached", s.Store.ExtrasProblem);
        Assert.Null(s.Store.Problem);
        Assert.NotEmpty(await s.Store.GetBoardAsync(s.Me, All));
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "First note still goes to the phone log");
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "Second"));
        Assert.Contains("can't be reached", ex.Message);
        // back again
        down.FailWith = null;
        await s.Store.AddCallNoteAsync(s.Me, s.Call.Id, "Second");
        Assert.Null(s.Store.ExtrasProblem);
    }

    [Fact]
    public void Settings_key_the_phone_log_and_old_files_still_load()
    {
        Assert.Equal("example.sharepoint.com/sites/frontdesk/phone log test", Settings.PhoneLogKey);
        Assert.NotEqual(Settings.PhoneLogKey, (Settings with { ListName = "Phone Log" }).PhoneLogKey);
        Assert.True(Settings.UseExtras);
        Assert.False((Settings with { ExtrasDatabase = "" }).UseExtras);
        Assert.Contains((Settings with { ExtrasDatabase = "" }).Problems(), p => p.Contains("both the server and the database"));

        // a settings file from the extras-List trial
        var old = JsonSerializer.Deserialize<CallListSettings>("""
            {"UseList":true,"SiteUrl":"https://example.sharepoint.com/sites/FrontDesk","ListName":"Phone Log TEST",
             "ExtrasListName":"Phone Log Extras","ExtrasSiteUrl":"","MyLocations":["x"]}
            """)!;
        Assert.Equal("Phone Log TEST", old.ListName);
        Assert.False(old.UseExtras);
        Assert.Equal(["x"], old.MyLocations);
    }
}
