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
    /// <summary>
    /// The Azure SQL server for call extras (later notes, appointments, reminders), e.g. nekca-client-server or
    /// nekca-client-server.database.windows.net. Empty: no database, and those go in the phone log's "Additional Follow Up".
    /// (Settings files from the extras-List trial have ExtrasListName/ExtrasSiteUrl; they're ignored.)
    /// </summary>
    public string ExtrasServer { get; init; } = "";
    /// <summary>The database on <see cref="ExtrasServer"/>, e.g. nekca_client (the same one Fuel Intake uses).</summary>
    public string ExtrasDatabase { get; init; } = "";
    public bool UseExtras => UseList && !string.IsNullOrWhiteSpace(ExtrasServer) && !string.IsNullOrWhiteSpace(ExtrasDatabase);

    /// <summary>
    /// Which phone log this is, for keying call extras: "host/sites/name/list name", lower case. A test List and the real
    /// one get different keys, so their extras never mix.
    /// </summary>
    public string PhoneLogKey => (Site() is { } s ? $"{s.Host}{s.Path}" : SiteUrl.Trim()).ToLowerInvariant() + "/" + ListName.Trim().ToLowerInvariant();
    /// <summary>
    /// True: sign in through NEKCA's own Entra app registration (<see cref="ClientId"/>, made by IT). False (the default):
    /// sign in through Microsoft's own "Microsoft Graph Command Line Tools" app, which needs no app registration but only
    /// works if the organization lets people approve Sites.ReadWrite.All for themselves.
    /// </summary>
    public bool UseOwnApp { get; init; }
    /// <summary>The Entra app registration's Application (client) ID (only with <see cref="UseOwnApp"/>).</summary>
    public string ClientId { get; init; } = "";

    /// <summary>Microsoft's public "Microsoft Graph Command Line Tools" app (what Graph PowerShell signs in with).</summary>
    public const string MicrosoftGraphToolsClientId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

    /// <summary>The app the Microsoft sign-in is done through.</summary>
    public string SignInClientId => UseOwnApp ? ClientId.Trim() : MicrosoftGraphToolsClientId;
    /// <summary>Directory (tenant) ID, or "organizations" for any work account.</summary>
    public string TenantId { get; init; } = "organizations";
    /// <summary>The SharePoint permission the app registration was given: Sites.Selected (narrowest) or Sites.ReadWrite.All.</summary>
    public string SitesPermission { get; init; } = "Sites.Selected";
    /// <summary>Emails of people who may change Settings in List mode. Empty: everyone (fine for a small trial).</summary>
    public IReadOnlyList<string> AdminEmails { get; init; } = [];
    /// <summary>The order this computer shows the board's lanes in, when the call log is on the List (its statuses).</summary>
    public IReadOnlyList<string> LaneOrder { get; init; } = [];
    /// <summary>The order this computer shows the app's own lanes in (when the List isn't used).</summary>
    public IReadOnlyList<string> AppLaneOrder { get; init; } = [];
    /// <summary>Departments last picked on "Log a call" on this computer (ids, newest first).</summary>
    public IReadOnlyList<string> RecentDepartments { get; init; } = [];
    /// <summary>People last picked as "Asked for" on this computer (ids, newest first).</summary>
    public IReadOnlyList<string> RecentStaff { get; init; } = [];
    /// <summary>"I want to..." actions last used on this computer (action ids, newest first).</summary>
    public IReadOnlyList<string> RecentActions { get; init; } = [];
    /// <summary>
    /// The departments the person on this computer works in (ids), for "My departments" on the board. The List doesn't
    /// know who is in which department, so each person picks theirs.
    /// </summary>
    public IReadOnlyList<string> MyDepartments { get; init; } = [];
    /// <summary>The service locations the person on this computer works at (ids), for "My location" on the board.</summary>
    public IReadOnlyList<string> MyLocations { get; init; } = [];
    /// <summary>The board's filters as last left on this computer, put back when the app starts (null: never saved).</summary>
    public SavedBoardFilter? BoardFilter { get; init; }
    /// <summary>
    /// Reminders set on this computer, by List row: the phone log's "Additional Follow Up" is a single line of text with
    /// no room for them, and they're personal anyway.
    /// </summary>
    public IReadOnlyList<SavedReminder> Reminders { get; init; } = [];

    public static readonly string[] Permissions = ["Sites.Selected", "Sites.ReadWrite.All"];

    /// <summary>Microsoft Graph scopes to sign in for. Without NEKCA's own app there's no site grant, so Sites.Selected can't work.</summary>
    public IReadOnlyList<string> Scopes =>
        ["https://graph.microsoft.com/User.Read", "https://graph.microsoft.com/" + (!UseOwnApp ? "Sites.ReadWrite.All" : Permissions.Contains(SitesPermission) ? SitesPermission : "Sites.Selected")];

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
        if (string.IsNullOrWhiteSpace(ExtrasServer) != string.IsNullOrWhiteSpace(ExtrasDatabase))
            yield return "For the call extras database, enter both the server and the database (or neither).";
        if (UseOwnApp && !Guid.TryParse(ClientId, out _)) yield return "Enter the app registration's Application (client) ID (a GUID).";
        if (TenantId != "organizations" && !Guid.TryParse(TenantId, out _)) yield return "The tenant ID must be a GUID (or leave it as \"organizations\").";
    }

    /// <summary>A failed Microsoft sign-in, in plain words (Entra puts an AADSTS code in its messages).</summary>
    public static string SignInProblem(Exception ex)
    {
        var text = "";
        for (var e = ex; e is not null; e = e.InnerException) text += " " + e.Message;
        bool Has(params string[] codes) => codes.Any(c => text.Contains(c, StringComparison.OrdinalIgnoreCase));
        if (Has("AADSTS65001", "AADSTS90094", "AADSTS90095", "AADSTS900941", "admin approval", "need admin approval"))
            return "NEKCA's Microsoft settings need an administrator to approve this sign-in, so it can't be done without IT. Keep the call log on the app's own data for now.";
        if (Has("AADSTS53003", "AADSTS53000", "AADSTS50105", "AADSTS530"))
            return "NEKCA's sign-in rules blocked this sign-in (for example, only certain apps or devices are allowed). It needs IT to allow it.";
        if (Has("AADSTS700016", "AADSTS7000215", "AADSTS50011"))
            return "Microsoft doesn't recognise the app ID or its redirect address. Check the Application (client) ID, and that IT added http://localhost as a mobile and desktop redirect.";
        if (Has("AADSTS50020", "AADSTS90072", "AADSTS50034"))
            return "That account isn't in the NEKCA directory. Sign in with your NEKCA work account.";
        if (Has("timed out"))
            return "The Microsoft sign-in timed out. Press Test connection again and finish the sign-in in the browser within 3 minutes.";
        if (Has("canceled", "cancelled", "AADSTS50058", "AADSTS65004"))
            return "The Microsoft sign-in was closed before it finished. Press Test connection again and finish the sign-in.";
        return "Microsoft sign-in didn't finish, so the List can't be reached. Try again, or check the app ID in Settings.";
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

/// <summary>
/// The call board's filter chips and dropdowns as saved on this computer (not the search box or how far back the board
/// reads: those start fresh each time).
/// </summary>
public sealed record SavedBoardFilter
{
    public bool ForMe { get; init; }
    public bool OpenOnly { get; init; }
    public bool MyDepartments { get; init; }
    public bool MyLocations { get; init; }
    public bool MyReminders { get; init; }
    public string? DepartmentId { get; init; }
    public string? ServiceLocationId { get; init; }

    public static SavedBoardFilter From(NekcaCrm.Core.Model.CallFilter f) => new()
    {
        ForMe = f.ForMe, OpenOnly = f.OpenOnly, MyDepartments = f.MyDepartments, MyLocations = f.MyLocations, MyReminders = f.MyReminders,
        DepartmentId = f.DepartmentId?.ToString(), ServiceLocationId = f.ServiceLocationId?.ToString(),
    };

    /// <summary>The saved filter on a fresh board; a department or location that no longer exists is dropped.</summary>
    public NekcaCrm.Core.Model.CallFilter ToFilter(Func<Guid, bool> departmentExists, Func<Guid, bool> locationExists) => new()
    {
        ForMe = ForMe, OpenOnly = OpenOnly, MyDepartments = MyDepartments, MyLocations = MyLocations, MyReminders = MyReminders,
        DepartmentId = Guid.TryParse(DepartmentId, out var d) && departmentExists(d) ? d : null,
        ServiceLocationId = Guid.TryParse(ServiceLocationId, out var l) && locationExists(l) ? l : null,
    };
}

/// <summary>A reminder kept on this computer for a List row (see <see cref="CallListSettings.Reminders"/>).</summary>
public sealed record SavedReminder(int ItemId, DateTime Due, string For, string Note = "");
