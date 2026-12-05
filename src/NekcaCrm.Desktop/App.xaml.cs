using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NekcaCrm.Desktop.Hosting;

namespace NekcaCrm.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Catch every kind of unhandled error so the app never just disappears.
        DispatcherUnhandledException += OnDispatcherError;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ReportFatal("Unhandled error", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            StartupLog.Write("Background task error", args.Exception);
            args.SetObserved();
        };

        StartupLog.Write($"Starting from {AppContext.BaseDirectory}");

        try
        {
            // Keep WebView2's working files in LocalAppData, outside the versioned app folder NEKCA Apps manages.
            var webViewData = Path.Combine(StartupLog.AppDataFolder, "WebView2");
            Directory.CreateDirectory(webViewData);
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", webViewData);

            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            StartupLog.Write("Main window shown");
        }
        catch (Exception ex)
        {
            ReportFatal("The app could not start", ex);
        }
    }

    private void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        // the CRM's own errors (database not reachable, tables out of date, ...) are meant for staff: say it, keep the app open
        for (Exception? x = e.Exception; x is not null; x = x.InnerException)
            if (x is NekcaCrm.Core.Storage.CrmException crm)
            {
                StartupLog.Write("Error shown to staff (app kept open)", e.Exception);
                MessageBox.Show(crm.Message + $"\n\nDetails were saved to:\n{StartupLog.LogFile}", "NEKCA CRM", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        ReportFatal("Unexpected error", e.Exception);
    }

    private void ReportFatal(string title, Exception? ex)
    {
        StartupLog.Write(title, ex);
        MessageBox.Show(
            $"{title}.\n\n{ex?.GetType().Name}: {ex?.Message}\n\nDetails were saved to:\n{StartupLog.LogFile}",
            "NEKCA CRM", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
