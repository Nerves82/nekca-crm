using NekcaCrm.Core.Rules;

namespace NekcaCrm.Core.Tests;

public class LaneOrderTests
{
    private static readonly string[] Natural = ["Closed on First Contact", "Attention Needed", "Closed on Follow Up"];

    [Fact]
    public void No_saved_order_keeps_the_natural_order() => Assert.Equal(Natural, LaneOrder.Apply(Natural, []));

    [Fact]
    public void Saved_order_wins_and_unknown_names_are_ignored()
    {
        var order = LaneOrder.Apply(Natural, ["attention needed", "Gone", "Closed on Follow Up", "Closed on First Contact"]);
        Assert.Equal(["Attention Needed", "Closed on Follow Up", "Closed on First Contact"], order);
    }

    [Fact]
    public void A_new_lane_appears_after_the_lane_it_follows()
    {
        string[] natural = ["Closed on First Contact", "Attention Needed", "Waiting on Caller", "Closed on Follow Up"];
        var order = LaneOrder.Apply(natural, ["Attention Needed", "Closed on Follow Up", "Closed on First Contact"]);
        Assert.Equal(["Attention Needed", "Waiting on Caller", "Closed on Follow Up", "Closed on First Contact"], order);
    }

    [Fact]
    public void Moving_swaps_with_the_neighbour_and_stops_at_the_ends()
    {
        Assert.Equal(["Attention Needed", "Closed on First Contact", "Closed on Follow Up"], LaneOrder.Move(Natural, "Attention Needed", -1));
        Assert.Equal(Natural, LaneOrder.Move(Natural, "Closed on First Contact", -1));
        Assert.Equal(Natural, LaneOrder.Move(Natural, "Closed on Follow Up", 1));
        Assert.Equal(Natural, LaneOrder.Move(Natural, "Nope", 1));
    }

    [Theory]
    [InlineData("Closed on First Contact|Attention Needed|Closed on Follow Up", "Attention Needed")]
    [InlineData("Closed on First Contact|needs ATTENTION|Closed on Follow Up", "needs ATTENTION")]
    [InlineData("Closed on First Contact|Waiting|Closed on Follow Up", "Waiting")]
    [InlineData("Closed on First Contact|Closed on Follow Up", "Closed on First Contact")]
    [InlineData("", null)]
    public void New_calls_start_in_attention_needed(string choices, string? expected) =>
        Assert.Equal(expected, NekcaCrm.Core.Lists.CallListMap.NewCallStatus(choices.Split('|', StringSplitOptions.RemoveEmptyEntries)));
}
