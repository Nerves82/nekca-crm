namespace NekcaCrm.Core.Rules;

/// <summary>
/// The order of the call board's lanes as someone arranged it. Lanes are named by their key (the app's lane names, or a
/// Microsoft List's Call Status choices); a lane the saved order doesn't know (a new List choice) keeps its own place
/// relative to its neighbours, and saved names that no longer exist are ignored.
/// </summary>
public static class LaneOrder
{
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> natural, IReadOnlyList<string>? saved)
    {
        if (saved is not { Count: > 0 }) return natural;
        var rank = saved.Select((k, i) => (k, i)).GroupBy(x => x.k, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        var known = natural.Where(rank.ContainsKey).OrderBy(k => rank[k]).ToList();
        // put each unknown lane right after the lane it followed naturally (or first)
        var result = new List<string>(known);
        for (var i = 0; i < natural.Count; i++)
        {
            if (rank.ContainsKey(natural[i])) continue;
            var before = natural.Take(i).LastOrDefault(k => result.Contains(k));
            result.Insert(before is null ? 0 : result.IndexOf(before) + 1, natural[i]);
        }
        return result;
    }

    /// <summary><paramref name="current"/> with <paramref name="key"/> moved <paramref name="by"/> places (−1 left, +1 right).</summary>
    public static IReadOnlyList<string> Move(IReadOnlyList<string> current, string key, int by)
    {
        var list = current.ToList();
        var i = list.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        var to = i + by;
        if (i < 0 || to < 0 || to >= list.Count) return current;
        (list[i], list[to]) = (list[to], list[i]);
        return list;
    }
}
