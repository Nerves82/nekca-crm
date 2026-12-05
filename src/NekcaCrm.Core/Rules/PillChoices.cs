namespace NekcaCrm.Core.Rules;

/// <summary>One thing that can be picked in a pill picker ("+" opens a list; picks show as pills with an ×).</summary>
/// <param name="Section">The heading it's listed under ("Recent", "Everyone"...); null for no heading.</param>
/// <param name="Locked">Can't be added or taken out by this person (shown, but without the ×).</param>
public sealed record PillOption(Guid Id, string Name, string? Section = null, bool Locked = false);

/// <summary>
/// What a pill picker's list offers (Steve, Dec 2026: the "+" button that opens a list and adds the pick as a removable
/// pill is the standard control for choosing several things, across the apps).
/// </summary>
public static class PillChoices
{
    /// <summary>
    /// The options not picked yet whose name has every typed word in it, in sections in the order the options first
    /// name them; each option once (the first section it's in wins). Locked options aren't offered.
    /// </summary>
    public static IReadOnlyList<(string? Section, IReadOnlyList<PillOption> Options)> Offer(
        IEnumerable<PillOption> options, IReadOnlyCollection<Guid> selected, string? search)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new HashSet<Guid>(selected);
        var sections = new List<(string? Section, List<PillOption> Options)>();
        foreach (var o in options)
        {
            if (o.Locked || !seen.Add(o.Id)) continue;
            if (!words.All(w => o.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            var i = sections.FindIndex(s => s.Section == o.Section);
            if (i < 0) sections.Add((o.Section, [o])); else sections[i].Options.Add(o);
        }
        return sections.Select(s => (s.Section, (IReadOnlyList<PillOption>)s.Options)).ToList();
    }

    /// <summary>The first option offered, picked by Enter (only once something is typed).</summary>
    public static PillOption? First(IEnumerable<PillOption> options, IReadOnlyCollection<Guid> selected, string? search) =>
        string.IsNullOrWhiteSpace(search) ? null : Offer(options, selected, search).SelectMany(s => s.Options).FirstOrDefault();

    /// <summary>
    /// The typed name, when the picker may make a new one with it: something typed that isn't already an option's name
    /// (picked or not, ignoring case).
    /// </summary>
    public static string? NewName(IEnumerable<PillOption> options, string? search)
    {
        var name = (search ?? "").Trim();
        if (name.Length == 0) return null;
        return options.Any(o => string.Equals(o.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) ? null : name;
    }
}
