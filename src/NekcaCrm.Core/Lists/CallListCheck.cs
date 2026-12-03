namespace NekcaCrm.Core.Lists;

/// <summary>What "Test connection" found: who signed in, which call log columns the List has, and how many rows.</summary>
public sealed record CallListCheck(string? SignedInAs, IReadOnlyList<string> Found, IReadOnlyList<string> Missing, IReadOnlyList<string> Optional, int Rows, string? Problem)
{
    /// <summary>Columns of a kind worth knowing about (several values, or a kind the app leaves empty). Names only, no data.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public bool Ok => Problem is null && Missing.Count == 0;

    /// <summary>Signs in, reads the List's columns and counts its rows. Never throws; never returns List data.</summary>
    public static async Task<CallListCheck> RunAsync(IListClient list, CancellationToken ct = default)
    {
        string? me = null;
        try
        {
            var (name, email) = await list.GetMeAsync(ct);
            me = email is null ? name : $"{name} ({email})";
            var map = new CallListMap(await list.GetColumnsAsync(ct), await list.GetUsersAsync(ct));
            var found = CallListMap.DisplayNames.Where(kv => map.Has(kv.Key)).Select(kv => kv.Value).ToList();
            var optional = CallListMap.DisplayNames.Where(kv => !map.Has(kv.Key) && !CallListMap.Required.Contains(kv.Key)).Select(kv => kv.Value).ToList();
            var rows = (await list.GetChangesAsync(ct)).Changed.Count;
            var notes = new List<string>();
            foreach (var (c, label) in CallListMap.DisplayNames)
            {
                if (map.Column(c) is not { } col) continue;
                if (col.Multi) notes.Add($"{label} allows several values; the app writes one.");
                if (col.Type == ListColumnType.Other) notes.Add($"{label} is a kind of column the app can't fill; it's left empty on new calls.");
                if (col.ReadOnly) notes.Add($"{label} is read-only (filled in by SharePoint).");
            }
            return new CallListCheck(me, found, map.Missing, optional, rows, null) { Notes = notes };
        }
        catch (ListException ex) { return new CallListCheck(me, [], [], [], 0, ex.Message); }
    }
}
