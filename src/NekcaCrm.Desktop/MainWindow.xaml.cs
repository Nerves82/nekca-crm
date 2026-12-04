using System.Reflection;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NekcaCrm.Core;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;
using NekcaCrm.UI.Services;
using NekcaCrm.Desktop.Hosting;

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
        var listSettings = lists.Load();
        var useList = listSettings.UseList && !listSettings.Problems().Any();
        var data = FakeCrmData.Generate(DateTimeOffset.Now);
        var own = new InMemoryCrmStore(TimeProvider.System, useList ? data with { Calls = [] } : data);
        // ... except the call log, which can live on a Microsoft List during the trial (Settings > Call log source)
        ICrmStore store = useList ? new ListCallStore(own, lists.Connect(listSettings), listSettings, TimeProvider.System, lists,
            listSettings.UseExtras ? lists.Connect(listSettings.ForExtras()) : null) : own;
        StartupLog.Write(useList ? "Call log: Microsoft List (trial)" : "Call log: the app's own data");
        services.AddSingleton(store);
        services.AddSingleton<CrmSession>();

        Resources.Add("services", services.BuildServiceProvider());
        InitializeComponent();
        Title = $"NEKCA CRM — v{host.AppVersion.Split(' ', '+')[0]}";
        // "Call" buttons are msteams: links: let Windows open them (Teams), never the app's own view
        Blazor.UrlLoading += (_, e) =>
        {
            if (e.Url.Scheme is "msteams" or "tel" or "sip" or "mailto")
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

    /// <summary>"0.1.12 (abc1234)" from the build; CI sets it.</summary>
    private static string AppVersion() =>
        typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "dev";
}
