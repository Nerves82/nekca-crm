using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NekcaCrm.Core.Lists;

/// <summary>
/// A Microsoft List through Microsoft Graph, as the signed-in person. <paramref name="getToken"/> returns a Graph access
/// token for <see cref="CallListSettings.Scopes"/> (the host does the Microsoft sign-in). Uses the List's change feed
/// (delta) so refreshing the board only downloads what changed. Messages never contain List data.
/// </summary>
public sealed class GraphListClient(HttpClient http, CallListSettings settings, Func<CancellationToken, Task<string>> getToken) : IListClient
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private string? siteId, listId, deltaLink;
    private bool deltaWorks = true;
    /// <summary>The List's columns as last read, so writes can send multi-value columns the way SharePoint needs.</summary>
    private IReadOnlyList<ListColumn> knownColumns = [];

    // ---------- finding the site and the List ----------

    private async Task<string> SiteAsync(CancellationToken ct)
    {
        if (siteId is not null) return siteId;
        var (host, path) = settings.Site() ?? throw new ListException("The SharePoint site address in Settings isn't valid.");
        using var doc = await GetAsync(path.Length == 0 ? $"{Graph}/sites/{host}" : $"{Graph}/sites/{host}:{Uri.EscapeDataString(path).Replace("%2F", "/")}", ct,
            notFound: $"Couldn't find the SharePoint site {settings.SiteUrl}.");
        return siteId = doc.RootElement.GetProperty("id").GetString()!;
    }

    private async Task<string> ListAsync(CancellationToken ct)
    {
        if (listId is not null) return listId;
        listId = await FindListAsync(await SiteAsync(ct), settings.ListName.Trim(), ct)
            ?? throw new ListException($"Couldn't find a List called \"{settings.ListName}\" on that site, or you don't have access to it.");
        return listId;
    }

    private async Task<string?> FindListAsync(string site, string name, CancellationToken ct)
    {
        string? url = $"{Graph}/sites/{site}/lists?$select=id,displayName,name,system&$top=200";
        while (url is not null)
        {
            using var doc = await GetAsync(url, ct);
            foreach (var l in doc.RootElement.GetProperty("value").EnumerateArray())
                if (string.Equals(l.Str("displayName"), name, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Str("name"), name, StringComparison.OrdinalIgnoreCase))
                    return l.Str("id");
            url = doc.RootElement.Str("@odata.nextLink");
        }
        return null;
    }

    private string Items(string site, string list) => $"{Graph}/sites/{site}/lists/{list}/items";

    // ---------- reading ----------

    public async Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        using var doc = await GetAsync($"{Graph}/sites/{site}/lists/{list}/columns", ct);
        return knownColumns = ParseColumns(doc.RootElement);
    }

    public static IReadOnlyList<ListColumn> ParseColumns(JsonElement root)
    {
        var result = new List<ListColumn>();
        foreach (var c in root.GetProperty("value").EnumerateArray())
        {
            var type = ListColumnType.Other;
            IReadOnlyList<string> choices = [];
            var fillIn = false;
            var multi = false;
            int? maxLength = null;
            var appendOnly = false;
            if (c.TryGetProperty("text", out var text))
            {
                type = text.Bool("allowMultipleLines") ? ListColumnType.Note : ListColumnType.Text;
                if (text.TryGetProperty("maxLength", out var max) && max.ValueKind == JsonValueKind.Number) maxLength = max.GetInt32();
                appendOnly = text.Bool("appendChangesToExistingText");
            }
            else if (c.TryGetProperty("choice", out var choice))
            {
                type = ListColumnType.Choice;
                choices = choice.TryGetProperty("choices", out var ch) ? ch.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                fillIn = choice.Bool("allowTextEntry");
                multi = choice.Str("displayAs") == "checkBoxes";
            }
            else if (c.TryGetProperty("personOrGroup", out var person))
            {
                type = ListColumnType.Person;
                multi = person.Bool("allowMultipleSelection");
            }
            else if (c.TryGetProperty("boolean", out _)) type = ListColumnType.Boolean;
            else if (c.TryGetProperty("dateTime", out _)) type = ListColumnType.DateTime;
            else if (c.TryGetProperty("number", out _)) type = ListColumnType.Number;
            result.Add(new ListColumn(c.Str("name") ?? "", c.Str("displayName") ?? "", type, choices, fillIn, c.Bool("readOnly"), multi, maxLength, appendOnly));
        }
        return result;
    }

    public async Task<ListChanges> GetChangesAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        if (deltaWorks)
        {
            try { return await DeltaAsync(site, list, ct); }
            catch (DeltaUnavailable) { deltaWorks = false; deltaLink = null; }
        }
        // no change feed: read everything (fine for a test List)
        var all = new List<ListItem>();
        string? url = $"{Items(site, list)}?$expand=fields&$top=999";
        while (url is not null)
        {
            using var doc = await GetAsync(url, ct);
            all.AddRange(doc.RootElement.GetProperty("value").EnumerateArray().Select(ParseItem));
            url = doc.RootElement.Str("@odata.nextLink");
        }
        return new ListChanges(all, [], Reset: true);
    }

    public async Task<IReadOnlyList<ListItem>?> GetRecentAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        var filter = Uri.EscapeDataString($"fields/Created ge '{since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}'");
        string? url = $"{Items(site, list)}?$expand=fields&$filter={filter}&$top=999";
        var recent = new List<ListItem>();
        while (url is not null)
        {
            // "Created" isn't indexed on most Lists; SharePoint answers anyway for Lists under its 5,000-row limit,
            // or when the List owner indexes Created. Otherwise we fall back to reading everything.
            using var response = await SendAsync(HttpMethod.Get, url, null, ct, prefer: "HonorNonIndexedQueriesWarningMayFailRandomly");
            if (!response.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            recent.AddRange(doc.RootElement.GetProperty("value").EnumerateArray().Select(ParseItem));
            url = doc.RootElement.Str("@odata.nextLink");
        }
        return recent;
    }

    private sealed class DeltaUnavailable : Exception;

    private async Task<ListChanges> DeltaAsync(string site, string list, CancellationToken ct)
    {
        var reset = deltaLink is null;
        string? url = deltaLink ?? $"{Items(site, list)}/delta?$expand=fields";
        var changed = new List<ListItem>();
        var deleted = new List<int>();
        while (url is not null)
        {
            using var response = await SendAsync(HttpMethod.Get, url, null, ct);
            if (response.StatusCode == HttpStatusCode.Gone)
            {
                // the feed was reset on the server: start again from everything
                deltaLink = null;
                return await DeltaAsync(site, list, ct);
            }
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.NotImplemented && reset)
                throw new DeltaUnavailable();
            await EnsureOk(response, ct);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            foreach (var e in doc.RootElement.GetProperty("value").EnumerateArray())
            {
                if (e.TryGetProperty("deleted", out _)) { if (int.TryParse(e.Str("id"), out var d)) deleted.Add(d); }
                else if (e.TryGetProperty("fields", out _)) changed.Add(ParseItem(e));
                else if (int.TryParse(e.Str("id"), out var id)) changed.Add(await GetItemAsync(site, list, id, ct));
            }
            url = doc.RootElement.Str("@odata.nextLink");
            if (url is null) deltaLink = doc.RootElement.Str("@odata.deltaLink");
        }
        return new ListChanges(changed, deleted, reset);
    }

    private async Task<ListItem> GetItemAsync(string site, string list, int id, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Items(site, list)}/{id}?$expand=fields", ct);
        return ParseItem(doc.RootElement);
    }

    public static ListItem ParseItem(JsonElement e)
    {
        var fields = new Dictionary<string, object?>();
        if (e.TryGetProperty("fields", out var f))
            foreach (var p in f.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Array)
                {
                    // multi-value columns: a call has one department, status or person, so use the first value
                    var first = p.Value.EnumerateArray().FirstOrDefault();
                    if (p.Name.EndsWith("LookupId", StringComparison.Ordinal))
                        fields[p.Name] = string.Join(",", p.Value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetRawText() : x.GetString()).OfType<string>());
                    else if (first.ValueKind == JsonValueKind.String) fields[p.Name] = first.GetString();
                    else if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("LookupId", out _))
                    {
                        // several people: keep all their lookup ids, "14,15"
                        fields[p.Name] = first.Str("LookupValue");
                        var ids = p.Value.EnumerateArray()
                            .Select(x => x.TryGetProperty("LookupId", out var l) ? (l.ValueKind == JsonValueKind.Number ? l.GetRawText() : l.GetString()) : null)
                            .OfType<string>();
                        fields[p.Name + "LookupId"] = string.Join(",", ids);
                    }
                    else fields[p.Name] = null;
                    continue;
                }
                fields[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null, // objects (lookups) aren't used by the call log
                };
            }
        var modified = e.Str("lastModifiedDateTime") is { } m && DateTimeOffset.TryParse(m, out var d) ? d : DateTimeOffset.MinValue;
        return new ListItem(int.Parse(e.Str("id") ?? "0"), fields, modified);
    }

    public async Task<IReadOnlyList<ListUser>> GetUsersAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        // person columns point at the site's hidden "User Information List"
        var users = await FindListAsync(site, "User Information List", ct);
        if (users is null) return [];
        var result = new List<ListUser>();
        string? url = $"{Items(site, users)}?$expand=fields($select=Title,EMail)&$top=999";
        while (url is not null)
        {
            using var doc = await GetAsync(url, ct);
            foreach (var u in doc.RootElement.GetProperty("value").EnumerateArray())
                if (int.TryParse(u.Str("id"), out var id) && u.TryGetProperty("fields", out var f))
                    result.Add(new ListUser(id, f.Str("Title") ?? "", f.Str("EMail") is { Length: > 0 } mail ? mail : null));
            url = doc.RootElement.Str("@odata.nextLink");
        }
        return result;
    }

    public async Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default)
    {
        using var doc = await GetAsync($"{Graph}/me?$select=displayName,mail,userPrincipalName", ct);
        var r = doc.RootElement;
        return (r.Str("displayName") ?? "", r.Str("mail") ?? r.Str("userPrincipalName"));
    }

    // ---------- writing ----------

    public async Task<ListItem> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        using var response = await SendAsync(HttpMethod.Post, Items(site, list), new { fields = Wire(fields) }, ct);
        await EnsureOk(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return await GetItemAsync(site, list, int.Parse(doc.RootElement.Str("id") ?? "0"), ct);
    }

    public async Task<ListItem> UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        using (var response = await SendAsync(HttpMethod.Patch, $"{Items(site, list)}/{id}/fields", Wire(fields), ct))
            await EnsureOk(response, ct);
        return await GetItemAsync(site, list, id, ct);
    }

    public async Task DeleteItemAsync(int id, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        using var response = await SendAsync(HttpMethod.Delete, $"{Items(site, list)}/{id}", null, ct);
        await EnsureOk(response, ct);
    }

    /// <summary>Dates go to Graph as UTC ISO strings.</summary>
    private Dictionary<string, object?> Wire(IReadOnlyDictionary<string, object?> fields) => Wire(fields, knownColumns);

    /// <summary>
    /// Field values as Microsoft Graph wants them: dates in UTC, and multi-value columns (several people, choice
    /// checkboxes) as a typed collection; SharePoint answers "500 generalException" to a single value there.
    /// </summary>
    public static Dictionary<string, object?> Wire(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<ListColumn> columns)
    {
        var multi = columns.Where(c => c.Multi)
            .Select(c => c.Type == ListColumnType.Person ? c.Name + "LookupId" : c.Name).ToHashSet(StringComparer.Ordinal);
        var wire = new Dictionary<string, object?>();
        foreach (var (key, value) in fields)
        {
            var v = value switch
            {
                DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                DateTime d => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                var x => x,
            };
            if (multi.Contains(key))
            {
                wire[key + "@odata.type"] = "Collection(Edm.String)";
                v = v switch
                {
                    null => Array.Empty<string>(),
                    string[] many => many,
                    _ => new[] { Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" },
                };
            }
            wire[key] = v;
        }
        return wire;
    }

    // ---------- HTTP ----------

    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct, string? notFound = null)
    {
        using var response = await SendAsync(HttpMethod.Get, url, null, ct);
        await EnsureOk(response, ct, notFound);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct, string? prefer = null)
    {
        string token;
        try { token = await getToken(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ListException(CallListSettings.SignInProblem(ex), ex); }

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (prefer is not null) request.Headers.TryAddWithoutValidation("Prefer", prefer);
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, ct); }
            catch (HttpRequestException ex) { throw new ListException("Couldn't reach Microsoft 365. Check the internet connection.", ex); }
            if (attempt < 4 && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt * 2);
                response.Dispose();
                await Task.Delay(wait < TimeSpan.FromSeconds(30) ? wait : TimeSpan.FromSeconds(30), ct);
                continue;
            }
            return response;
        }
    }

    private async Task EnsureOk(HttpResponseMessage response, CancellationToken ct, string? notFound = null)
    {
        if (response.IsSuccessStatusCode) return;
        var code = "";
        var detail = "";
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("error", out var e))
            {
                code = e.Str("code") ?? "";
                detail = e.Str("message") ?? "";
                if (detail.Length > 300) detail = detail[..300] + "…";
            }
        }
        catch (JsonException) { }
        // Microsoft's own words help find which column it didn't like
        var said = detail.Length > 0 && !detail.Equals(code, StringComparison.OrdinalIgnoreCase) ? $" Microsoft said: \"{detail}\"" : "";
        throw new ListException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                "You don't have access to that List, or the app hasn't been allowed to use that SharePoint site yet (ask IT to grant it).",
            HttpStatusCode.NotFound => notFound ?? $"Couldn't find the List \"{settings.ListName}\" or one of its rows.",
            HttpStatusCode.BadRequest when code.Length > 0 => $"The List refused the change ({code}). A choice or a person may not match the List's columns.{said}",
            HttpStatusCode.InternalServerError when code.Contains("general", StringComparison.OrdinalIgnoreCase) =>
                $"The List couldn't save the change (Microsoft 365 answered {(int)response.StatusCode} {code}). One of the List's columns didn't accept what was sent.{said}",
            _ => $"Microsoft 365 answered {(int)response.StatusCode} {code}. Try again in a minute.{said}",
        });
    }
}

internal static class JsonExtensions
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
