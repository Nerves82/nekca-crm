using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Tests;

/// <summary>The "+" pill picker's list: what it offers, what Enter picks, and when it can make a new one.</summary>
public class PillChoicesTests
{
    private static readonly PillOption Pat = new(Guid.NewGuid(), "Pat Testperson", "Recent");
    private static readonly PillOption Robin = new(Guid.NewGuid(), "Robin Madeupson", "Everyone");
    private static readonly PillOption Casey = new(Guid.NewGuid(), "Casey Testwell", "Everyone");
    private static readonly PillOption Locked = new(Guid.NewGuid(), "Locked Program", "Everyone", Locked: true);

    [Fact]
    public void Offers_what_isnt_picked_in_sections_each_once()
    {
        var all = new[] { Pat, Robin, Casey, Pat with { Section = "Everyone" }, Locked };
        var offer = PillChoices.Offer(all, [Robin.Id], null);
        Assert.Equal(["Recent", "Everyone"], offer.Select(s => s.Section));
        Assert.Equal([Pat.Id], offer[0].Options.Select(o => o.Id));
        Assert.Equal([Casey.Id], offer[1].Options.Select(o => o.Id));   // Robin picked, Pat already under Recent, Locked never offered
    }

    [Fact]
    public void Typing_narrows_by_every_word_and_enter_picks_the_first()
    {
        var all = new[] { Pat, Robin, Casey };
        Assert.Equal([Pat.Id, Casey.Id], PillChoices.Offer(all, [], "test").SelectMany(s => s.Options).Select(o => o.Id));
        Assert.Equal([Casey.Id], PillChoices.Offer(all, [], " casey  TEST ").SelectMany(s => s.Options).Select(o => o.Id));
        Assert.Empty(PillChoices.Offer(all, [], "nobody"));
        Assert.Equal(Pat.Id, PillChoices.First(all, [], "t")!.Id);
        Assert.Null(PillChoices.First(all, [], "  "));   // Enter with nothing typed picks nothing
        Assert.Null(PillChoices.First(all, [Pat.Id, Casey.Id], "test"));
    }

    [Fact]
    public void A_new_name_only_when_nothing_has_it()
    {
        var all = new[] { Pat, Robin };
        Assert.Equal("Winter outreach", PillChoices.NewName(all, "  Winter outreach "));
        Assert.Null(PillChoices.NewName(all, "pat testperson"));
        Assert.Null(PillChoices.NewName(all, ""));
    }
}
