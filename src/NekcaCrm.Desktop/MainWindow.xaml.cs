using NekcaCrm.Core.Contacts;
using System.Reflection;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NekcaCrm.Core;
using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;
using NekcaCrm.UI.Services;
using NekcaCrm.Desktop.Hosting;
using NekcaCrm.SqlStore;

namespace NekcaCrm.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        var host = new HostInfo(AppVersion());
        services.AddSingleton(host);
        services.AddSingleton(TimeProvider.System);
        // Until the web API exists, the app runs on made-up data held in memory (nothing is saved) ...
        var lists = new CallListHosting();
        services.AddSingleton<ICallListSettingsStore>(lists);
        // the call extras database (Azure SQL): one remembered Microsoft sign-in, used by Settings' Test and the call log
        SignIn.UseRemembered(System.IO.Path.Combine(StartupLog.AppDataFolder, "database-account.json"), m => StartupLog.Write(m));
        services.AddSingleton<ICallExtrasDatabase>(new SqlCallExtrasDatabase());
        var listSettings = lists.Load();
        var useList = listSettings.UseList && !listSettings.Problems().Any();
        var data = FakeCrmData.Generate(DateTimeOffset.Now);
        var own = new InMemoryCrmStore(TimeProvider.System, useList ? data with { Calls = [] } : data);
        // ... except the call log, which can live on a Microsoft List during the trial (Settings > Call log source)
        var (extras, contacts) = useList ? Database(listSettings) : (null, null);
        ICrmStore store = useList ? new ListCallStore(own, lists.Connect(listSettings), listSettings, TimeProvider.System, lists, extras, contacts) : own;
        StartupLog.Write(useList ? "Call log: Microsoft List (trial)" : "Call log: the app's own data");
        services.AddSingleton(store);
        services.AddSingleton(Tasks(useList, listSettings, data));
        services.AddSingleton<CrmSession>();

        Resources.Add("services", services.BuildServiceProvider());
        InitializeComponent();
        Title = $"NEKCA CRM — v{host.AppVersion.Split(' ', '+')[0]}";
        // "Call" buttons are msteams: links: let Windows open them (Teams), never the app's own view
        Blazor.UrlLoading += (_, e) =>
        {
            if (e.Url.Scheme is "msteams" or "tel" or "sip" or "mailto" or FuelIntakeLink.Scheme)
                e.UrlLoadingStrategy = Microsoft.AspNetCore.Components.WebView.UrlLoadingStrategy.OpenExternally;
        };
        Blazor.BlazorWebViewInitialized += (_, e) =>
        {
            // The built-in browser must not remember what's typed (client names, SSNs) or offer it on another record.
            try
            {
                e.WebView.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
                e.WebView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            }
            catch (Exception ex)
            {
                StartupLog.Write("Couldn't turn off autofill", ex);
            }
        };
    }

    /// <summary>
    /// Later notes, appointments, reminders and saved contacts go to the Azure SQL database in Settings, when one is set
    /// (contacts in Fuel Intake's client table, crm.Client). A bad server name leaves the notes in the phone log and the
    /// contacts in the app, and the startup log says why.
    /// </summary>
    private static (ICallExtrasStore? Extras, IContactStore? Contacts) Database(CallListSettings settings)
    {
        if (!settings.UseExtras) return (null, null);
        try
        {
            var cs = SqlDatabase.ConnectionString(settings.ExtrasServer, settings.ExtrasDatabase);
            StartupLog.Write("Call extras and contacts: Azure SQL database");
            // only the DEV database is allowed for now (ConnectionString refuses PROD), so contacts saved are test data
            return (new SqlCallExtrasStore(cs), new SqlContactStore(cs, testData: !SqlDatabase.IsProd(settings.ExtrasServer, settings.ExtrasDatabase)));
        }
        catch (CrmException ex)
        {
            StartupLog.Write("Call extras database not used: " + ex.Message);
            return (null, null);
        }
    }

    /// <summary>
    /// The task board: in the Azure SQL database set in Settings (tasks schema) when there is one; otherwise kept in memory, with
    /// made-up tasks when the rest of the app is made up too.
    /// </summary>
    private static Core.Tasks.ITaskStore Tasks(bool useList, CallListSettings settings, FakeCrmData data)
    {
        // the database in Settings > "Call extras database", whether or not the call log is on the List
        if (!string.IsNullOrWhiteSpace(settings.ExtrasServer) && !string.IsNullOrWhiteSpace(settings.ExtrasDatabase))
        {
            try { return new SqlTaskStore(SqlDatabase.ConnectionString(settings.ExtrasServer, settings.ExtrasDatabase)); }
            catch (CrmException ex) { StartupLog.Write("Task board database not used: " + ex.Message); }
        }
        return useList ? new Core.Tasks.InMemoryTaskStore() : FakeTasks.Store(data, DateTimeOffset.Now);
    }

    /// <summary>"0.1.12 (abc1234)" from the build; CI sets it.</summary>
    private static string AppVersion() =>
        typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "dev";
}
