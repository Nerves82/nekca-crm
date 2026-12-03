using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Tests;

public class RecentTests
{
    [Fact]
    public void Newest_picks_go_first_without_repeats_and_only_five_are_kept()
    {
        IReadOnlyList<string> r = [];
        foreach (var x in new[] { "a", "b", "c", "d", "e", "f" }) r = Recent.Push(r, [x]);
        Assert.Equal(["f", "e", "d", "c", "b"], r);
        r = Recent.Push(r, ["c", "z"]);
        Assert.Equal(["c", "z", "f", "e", "d"], r);
    }

    [Fact]
    public void Only_ids_still_offered_are_shown()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var gone = Guid.NewGuid();
        Assert.Equal([b, a], Recent.Ids([b.ToString(), gone.ToString(), "junk", a.ToString()], [a, b]));
    }
}
