namespace NekcaCrm.Core.Rules;

/// <summary>The last few things picked (departments, people), newest first, offered at the top of a picker.</summary>
public static class Recent
{
    public const int Keep = 5;

    /// <summary><paramref name="picked"/> moved to the front of <paramref name="recent"/>, keeping <see cref="Keep"/>.</summary>
    public static IReadOnlyList<string> Push(IReadOnlyList<string> recent, IEnumerable<string> picked)
    {
        var first = picked.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return first.Concat(recent.Where(r => !first.Contains(r, StringComparer.OrdinalIgnoreCase))).Take(Keep).ToList();
    }

    /// <summary>The recent ids that are still offered, in recent order.</summary>
    public static IReadOnlyList<Guid> Ids(IReadOnlyList<string> recent, IEnumerable<Guid> offered)
    {
        var set = offered.ToHashSet();
        return recent.Select(r => Guid.TryParse(r, out var g) ? g : Guid.Empty).Where(set.Contains).Distinct().Take(Keep).ToList();
    }
}
