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

    private InteractiveBrowserCredential? credential;
    private string? credentialFor;

    /// <summary>
    /// A browser sign-in the first time on this computer; after that it's silent until Microsoft asks again. Only the
    /// account (no secrets) is remembered in a file; the tokens go in the Windows credential cache.
    /// </summary>
    private InteractiveBrowserCredential SignIn(CallListSettings s)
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
        if (record is null)
        {
            // remember which account this was, so later starts don't open the browser
            _ = Task.Run(async () =>
            {
                try
                {
                    var r = await browser.AuthenticateAsync(new TokenRequestContext(s.Scopes.ToArray()));
                    Directory.CreateDirectory(StartupLog.AppDataFolder);
                    await using var stream = File.Create(accountFile);
                    await r.SerializeAsync(stream);
                }
                catch (Exception ex) { StartupLog.Write("Microsoft sign-in didn't finish", ex); }
            });
        }
        credentialFor = key;
        return credential = browser;
    }
}
