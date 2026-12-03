using System.IO;
using System.Net.Http;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using NekcaCrm.Core.Lists;

namespace NekcaCrm.Desktop.Hosting;

/// <summary>
/// The Microsoft List trial on this computer: settings in %LOCALAPPDATA%\NekcaCrm\call-list.json (shared by all versions,
/// nothing secret in it) and each person's own Microsoft sign-in, remembered in the Windows credential cache like Office's.
/// </summary>
public sealed class CallListHosting : ICallListSettingsStore
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string file = Path.Combine(StartupLog.AppDataFolder, "call-list.json");
    private readonly string accountFile = Path.Combine(StartupLog.AppDataFolder, "microsoft-account.json");

    public CallListSettings Load()
    {
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<CallListSettings>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception ex) { StartupLog.Write("call-list.json couldn't be read; using the app's own call log", ex); }
        return new();
    }

    public void Save(CallListSettings settings)
    {
        Directory.CreateDirectory(StartupLog.AppDataFolder);
        File.WriteAllText(file, JsonSerializer.Serialize(settings, Json));
    }

    public IListClient Connect(CallListSettings settings)
    {
        var credential = SignIn(settings);
        var scopes = settings.Scopes.ToArray();
        return new GraphListClient(Http, settings, async ct => (await credential.GetTokenAsync(new TokenRequestContext(scopes), ct)).Token);
    }

    private SignInGate? credential;
    private string? credentialFor;

    /// <summary>
    /// A browser sign-in the first time on this computer; after that it's silent until Microsoft asks again. Only the
    /// account (no secrets) is remembered in a file; the tokens go in the Windows credential cache.
    /// </summary>
    private SignInGate SignIn(CallListSettings s)
    {
        var key = $"{s.SignInClientId}|{s.TenantId}";
        if (credential is not null && credentialFor == key) return credential;
        AuthenticationRecord? record = null;
        try
        {
            if (File.Exists(accountFile))
            {
                using var stream = File.OpenRead(accountFile);
                record = AuthenticationRecord.Deserialize(stream);
                if (!string.Equals(record.ClientId, s.SignInClientId, StringComparison.OrdinalIgnoreCase)) record = null;
            }
        }
        catch (Exception ex) { StartupLog.Write("The remembered Microsoft account couldn't be read; signing in again", ex); }

        var browser = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
        {
            ClientId = s.SignInClientId,
            TenantId = s.TenantId,
            RedirectUri = new Uri("http://localhost"),
            TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "NekcaCrm" },
            AuthenticationRecord = record,
        });
        credentialFor = key;
        return credential = new SignInGate(browser, record is not null, accountFile);
    }

    /// <summary>
    /// One token request at a time. Without this, the board, the staff list and "who am I" all asked at once, each
    /// opened its own browser sign-in, and the ones nobody finished waited forever. The first request on this computer
    /// does the browser sign-in, remembers the account, and brings NEKCA CRM back to the front; a sign-in nobody
    /// finishes gives up after a few minutes instead of hanging.
    /// </summary>
    private sealed class SignInGate(InteractiveBrowserCredential browser, bool remembered, string accountFile)
    {
        private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(3);
        private readonly SemaphoreSlim gate = new(1, 1);
        private bool signedIn = remembered;

        public async Task<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(SignInTimeout);
                try
                {
                    if (!signedIn)
                    {
                        var r = await browser.AuthenticateAsync(context, timeout.Token).ConfigureAwait(false);
                        signedIn = true;
                        Remember(r);
                        BringAppToFront();
                    }
                    return await browser.GetTokenAsync(context, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("The Microsoft sign-in timed out.");
                }
            }
            finally { gate.Release(); }
        }

        private void Remember(AuthenticationRecord r)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(accountFile)!);
                using var stream = File.Create(accountFile);
                r.Serialize(stream);
            }
            catch (Exception ex) { StartupLog.Write("Couldn't remember the Microsoft account", ex); }
        }

        private static void BringAppToFront() =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (System.Windows.Application.Current.MainWindow is not { } w) return;
                if (w.WindowState == System.Windows.WindowState.Minimized) w.WindowState = System.Windows.WindowState.Normal;
                w.Activate();
            });
    }
}
