using NekcaCrm.Core.Model;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core;
using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;
using NekcaCrm.DevHost;
using NekcaCrm.UI.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
// One shared fake data set for the preview; each browser tab gets its own session (screen, acting staff member).
// NEKCA_CRM_FAKE_LIST=1 shows the Microsoft List trial against a pretend List (made-up rows, signed in as the front desk).
var data = FakeCrmData.Generate(DateTimeOffset.Now);
var fakeList = Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_LIST") == "1";
var listSettings = new PreviewListSettings(data, fakeList);
builder.Services.AddSingleton<ICallListSettingsStore>(listSettings);
builder.Services.AddSingleton<ICrmStore>(fakeList
    ? new ListCallStore(new InMemoryCrmStore(TimeProvider.System, data with { Calls = [] }), listSettings.Connect(listSettings.Load()), listSettings.Load(), TimeProvider.System, listSettings,
        listSettings.Load().UseExtras ? new InMemoryCallExtrasStore { Delay = TimeSpan.FromSeconds(0.5) } : null,
        listSettings.Load().UseExtras ? PreviewContacts(data) : null)
    : new InMemoryCrmStore(TimeProvider.System, data));
builder.Services.AddSingleton<ICallExtrasDatabase>(new PreviewCallExtrasDatabase());
// made-up tasks for the task board (in memory)
builder.Services.AddSingleton<NekcaCrm.Core.Tasks.ITaskStore>(FakeTasks.Store(data, DateTimeOffset.Now));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new HostInfo("preview"));
builder.Services.AddScoped<CrmSession>();

var app = builder.Build();
app.UseStaticFiles();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<HostPage>().AddInteractiveServerRenderMode();
app.Run();

// the shared contacts table for the preview (in memory), with made-up contacts already in it, as Fuel Intake would have saved them
static InMemoryContactStore PreviewContacts(FakeCrmData data)
{
    var store = new InMemoryContactStore { Delay = TimeSpan.FromSeconds(0.3) };
    // NEKCA_CRM_FAKE_CONTACTS_FAIL=1: the database's client tables are out of date (shows how the screens cope)
    if (Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_CONTACTS_FAIL") == "1")
        store.FailWith = "Contacts can't be saved in this database yet: its client tables need Fuel Intake's update that adds contact kinds (update 4). Ask Steve to run it.";
    foreach (var c in data.Contacts.Take(40)) store.Add(c);
    // two made-up clients already have a Crisis Fuel application
    var now = DateTimeOffset.Now;
    foreach (var (c, status) in data.Contacts.Where(c => c.Kind == ContactKind.Client).Take(2).Zip(new[] { "Approved", (string?)null }))
        store.Applications[c.Id] = [new ProgramApplication(Guid.NewGuid(), FuelIntakeLink.Program, status, null, now.AddDays(-12), now.AddDays(-2), true)];
    return store;
}

/// <summary>Call list settings for the preview: kept in memory, and "connecting" gives a pretend List.</summary>
sealed class PreviewListSettings(FakeCrmData data, bool useList) : ICallListSettingsStore
{
    private CallListSettings settings = new()
    {
        UseList = useList, SiteUrl = "https://example.sharepoint.com/sites/FrontDesk", ListName = "Phone Log TEST",
        // NEKCA_CRM_FAKE_EXTRAS=1: later notes, appointments and reminders in a pretend database (in memory)
        ExtrasServer = Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_EXTRAS") == "1" ? "example-dev-server" : "",
        ExtrasDatabase = Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_EXTRAS") == "1" ? "example_dev" : "",
    };

    public CallListSettings Load() => settings;
    public void Save(CallListSettings s) => settings = s;
    // writes take as long as Microsoft 365's do, so the preview shows what staff will feel
    public IListClient Connect(CallListSettings s)
    {
        var list = new FakeListClient(TimeProvider.System, data) { WriteDelay = TimeSpan.FromSeconds(1.5), FullReadDelay = TimeSpan.FromSeconds(6) }.WithOldRows(TimeProvider.System.GetLocalNow());
        // NEKCA_CRM_FAKE_ROWS=15000: a long-running phone log (made-up rows over the last 400 days), to check speed
        if (int.TryParse(Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_ROWS"), out var rows) && rows > 0)
            list.WithManyRows(TimeProvider.System.GetLocalNow(), rows, 400);
        // made-up reminders for the front desk: one due, one later, one on a 45-day-old call (stays on the board)
        var now = TimeProvider.System.GetLocalNow().DateTime;
        string Remind(DateTime at, string note) => $"[REMIND {at:yyyy-MM-dd HH:mm} | Robin Frontdesk | {note}]";
        var open = list.Items.Where(i => Equals(i.Fields.GetValueOrDefault("Call_x0020_Status"), "Attention Needed")).Select(i => i.Id).ToList();
        if (open.Count > 1)
        {
            list.EditInLists(open[0], "Additional_x0020_Follow_x0020_Up", Remind(now.AddMinutes(-20), "Check the deposit came in"));
            list.EditInLists(open[1], "Additional_x0020_Follow_x0020_Up", Remind(now.Date.AddDays(1).AddHours(9), ""));
        }
        var old45 = list.Items.FirstOrDefault(i => Equals(i.Fields.GetValueOrDefault("Reason_x0020_for_x0020_Call"), "Old test call from 45 days ago"));
        if (old45 is not null) list.EditInLists(old45.Id, "Additional_x0020_Follow_x0020_Up", Remind(now.AddHours(-3), "Still waiting on paperwork"));
        // NEKCA_CRM_FAKE_ONE_PERSON=1: "Staff Caller Requested" with "Allow multiple selections" turned off in Lists
        if (Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_ONE_PERSON") == "1")
        {
            var i = list.Columns.FindIndex(c => c.Name == "NEKCA_x0020_Staff_x0020_Caller_x0020_Requested");
            list.Columns[i] = list.Columns[i] with { Multi = false };
        }
        // NEKCA_CRM_FAKE_ONE_LINE=1: "Additional Follow Up" as a single line of text (255 characters), like NEKCA's phone log
        if (Environment.GetEnvironmentVariable("NEKCA_CRM_FAKE_ONE_LINE") == "1")
        {
            var i = list.Columns.FindIndex(c => c.Name == "Additional_x0020_Follow_x0020_Up");
            list.Columns[i] = list.Columns[i] with { Type = ListColumnType.Text, MaxLength = 255 };
            foreach (var item in list.Items.ToList())
                if (item.Fields.GetValueOrDefault("Additional_x0020_Follow_x0020_Up") is string t && t.Contains('\n'))
                    list.EditInLists(item.Id, "Additional_x0020_Follow_x0020_Up", t.ReplaceLineEndings(" ¦ ") is var one && one.Length > 255 ? one[..255] : one);
        }
        return list;
    }
}

/// <summary>The preview has no database: Test and Set up answer as a ready one would.</summary>
sealed class PreviewCallExtrasDatabase : ICallExtrasDatabase
{
    public Task<CallExtrasDatabaseCheck> CheckAsync(string server, string database, CancellationToken ct = default) =>
        Task.FromResult(new CallExtrasDatabaseCheck(true, 1, 1, "Preview: there's no real database here; the call extras and contacts are kept in memory.", "Robin Frontdesk (preview)", ContactsReady: true));
    public Task<CallExtrasDatabaseCheck> SetUpAsync(string server, string database, CancellationToken ct = default) => CheckAsync(server, database, ct);
}
