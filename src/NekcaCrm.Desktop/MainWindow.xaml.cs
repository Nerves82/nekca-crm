using System.Reflection;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NekcaCrm.Core;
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
