namespace NekcaCrm.Core.Lists;

/// <summary>
/// Where the call log lives during the Microsoft List trial. Kept per computer by the desktop app; nothing in it is
/// secret (the app ID and tenant ID are public identifiers).
/// </summary>
public sealed record CallListSettings
{
    /// <summary>Off: the call log uses the app's own (preview) data.</summary>
    public bool UseList { get; init; }
    /// <summary>The SharePoint site that holds the List, e.g. https://contoso.sharepoint.com/sites/FrontDesk, or a OneDrive
    /// (https://contoso-my.sharepoint.com/personal/name_contoso_org). A sharing link ("/:l:/g/...") isn't a site address.</summary>
    public string SiteUrl { get; init; } = "";
    /// <summary>The List's name as shown in Lists.</summary>
    public string ListName { get; init; } = "Phone Log TEST";
    /// <summary>The Entra app registration's Application (client) ID.</summary>
    public string ClientId { get; init; } = "";
    /// <summary>Directory (tenant) ID, or "organizations" for any work account.</summary>
    public string TenantId { get; init; } = "organizations";
    /// <summary>The SharePoint permission the app registration was given: Sites.Selected (narrowest) or Sites.ReadWrite.All.</summary>
    public string SitesPermission { get; init; } = "Sites.Selected";
    /// <summary>Emails of people who may change Settings in List mode. Empty: everyone (fine for a small trial).</summary>
    public IReadOnlyList<string> AdminEmails { get; init; } = [];

    public static readonly string[] Permissions = ["Sites.Selected", "Sites.ReadWrite.All"];

    /// <summary>Microsoft Graph scopes to sign in for.</summary>
    public IReadOnlyList<string> Scopes =>
        ["https://graph.microsoft.com/User.Read", "https://graph.microsoft.com/" + (Permissions.Contains(SitesPermission) ? SitesPermission : "Sites.Selected")];

    /// <summary>"https://x.sharepoint.com/sites/A/" → ("x.sharepoint.com", "/sites/A"); null if it isn't a SharePoint site address.</summary>
    public (string Host, string Path)? Site()
    {
        if (!Uri.TryCreate(SiteUrl.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        if (!u.Host.EndsWith(".sharepoint.com", StringComparison.OrdinalIgnoreCase)) return null;
        var path = u.AbsolutePath.TrimEnd('/');
        // a link copied from a List page: keep only /sites/<name> or /teams/<name>
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // a team site (/sites, /teams) or someone's OneDrive (/personal/<name>, on <org>-my.sharepoint.com)
        if (parts.Length >= 2 && parts[0] is "sites" or "teams" or "personal") path = $"/{parts[0]}/{parts[1]}";
        else path = "";
        return (u.Host.ToLowerInvariant(), Uri.UnescapeDataString(path));
    }

    public IEnumerable<string> Problems()
    {
        if (!UseList) yield break;
        if (SiteUrl.Contains("/:l:/") || SiteUrl.Contains("/:x:/")) yield return "That's a sharing link. Enter the site address instead: open the List and copy the part up to /Lists/, like https://yourorg.sharepoint.com/sites/FrontDesk.";
        else if (Site() is null) yield return "Enter the SharePoint site address, like https://yourorg.sharepoint.com/sites/FrontDesk.";
        if (string.IsNullOrWhiteSpace(ListName)) yield return "Enter the List's name.";
        if (!Guid.TryParse(ClientId, out _)) yield return "Enter the app registration's Application (client) ID (a GUID).";
        if (TenantId != "organizations" && !Guid.TryParse(TenantId, out _)) yield return "The tenant ID must be a GUID (or leave it as \"organizations\").";
    }

    public bool IsAdmin(string? email) =>
        AdminEmails.Count == 0 || (email is not null && AdminEmails.Any(a => a.Equals(email, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Where the host keeps <see cref="CallListSettings"/> (a file on the desktop, memory in the preview).</summary>
public interface ICallListSettingsStore
{
    CallListSettings Load();
    void Save(CallListSettings settings);
    /// <summary>Connects to the List these settings name, to test them before switching over.</summary>
    IListClient Connect(CallListSettings settings);
}
