using System.Reflection;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NekcaCrm.Core;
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
        // Until the web API exists, the app runs on made-up data held in memory (nothing is saved).
        var store = new InMemoryCrmStore(TimeProvider.System, FakeCrmData.Generate(DateTimeOffset.Now));
        services.AddSingleton<ICrmStore>(store);
        services.AddSingleton<CrmSession>();

        Resources.Add("services", services.BuildServiceProvider());
        InitializeComponent();
        Title = $"NEKCA CRM — v{host.AppVersion.Split(' ', '+')[0]}";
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
