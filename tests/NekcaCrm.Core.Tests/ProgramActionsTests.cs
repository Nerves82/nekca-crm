using NekcaCrm.Core.Actions;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Tests;

/// <summary>The "I want to..." menu: program actions on calls and contacts.</summary>
public class ProgramActionsTests
{
    private static readonly Guid Fuel = Guid.NewGuid();
    private static readonly StaffMember Me = new() { Name = "Pat Example", GroupIds = new HashSet<Guid> { Fuel } };
    private static readonly Contact Client = new() { FirstName = "Casey", LastName = "Testcaller", Kind = ContactKind.Client };

    private static OfferedAction Fuel_(ActionContext c) =>
        ProgramActions.Menu(c, []).SelectMany(m => m.Actions).Single(a => a.Id == ProgramActions.StartFuelApplication);

    [Fact]
    public void Start_fuel_application_opens_fuel_intake_for_the_client()
    {
        var a = Fuel_(new ActionContext(ActionPlace.Contact, Me, Client, ContactSaved: true, SharedClients: true, Applications: []));
        Assert.True(a.Available);
        Assert.Equal("Start a fuel application", a.Label);
        Assert.Equal(FuelIntakeLink.For(Client.Id), a.Href);
        Assert.Equal("Crisis Fuel", a.Program);

        var app = new ProgramApplication(Guid.NewGuid(), FuelIntakeLink.Program, "Approved", null, DateTimeOffset.Now, DateTimeOffset.Now, true);
        Assert.Equal("Open their fuel application",
            Fuel_(new ActionContext(ActionPlace.Contact, Me, Client, true, true, [app])).Label);
    }

    [Fact]
    public void Everyone_sees_it_but_it_says_why_when_it_doesnt_fit()
    {
        Assert.Contains("Save the caller", Fuel_(new ActionContext(ActionPlace.Call, Me, Client, ContactSaved: false, SharedClients: true)).NotNowWhy);
        Assert.Contains("only for clients", Fuel_(new ActionContext(ActionPlace.Contact, Me, Client with { Kind = ContactKind.Vendor }, true, true)).NotNowWhy,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("shared client list", Fuel_(new ActionContext(ActionPlace.Contact, Me, Client, true, SharedClients: false)).NotNowWhy);
        // someone in no fuel group sees it too (no role filtering yet)
        var other = Me with { GroupIds = new HashSet<Guid>() };
        Assert.True(Fuel_(new ActionContext(ActionPlace.Contact, other, Client, true, true)).Available);
    }

    [Fact]
    public void Grouped_by_program_with_recent_picks_first_and_room_for_role_filters()
    {
        static ProgramAction Make(string id, string program, IReadOnlySet<Guid>? only = null) =>
            new(id, program, c => new OfferedAction(id, program, id, "", "x://" + id), only);
        var housing = Guid.NewGuid();
        ProgramAction[] actions = [Make("b1", "Housing", new HashSet<Guid> { housing }), Make("a1", "Crisis Fuel"), Make("a2", "Crisis Fuel"),
            Make("c1", "Food Shelf"), Make("c2", "Food Shelf")];
        var ctx = new ActionContext(ActionPlace.Contact, Me, Client, true, true);

        var menu = ProgramActions.Menu(ctx, ["c2", "zz"], actions);
        Assert.Equal(["Recent", "Crisis Fuel", "Food Shelf"], menu.Select(m => m.Heading));   // Housing's only for the housing group
        Assert.Equal(["c2"], menu[0].Actions.Select(a => a.Id));
        Assert.Contains(ProgramActions.Menu(ctx with { Me = Me with { IsAdmin = true } }, [], actions), m => m.Heading == "Housing");
        // a short menu doesn't need a Recent section
        Assert.DoesNotContain(ProgramActions.Menu(ctx, [ProgramActions.StartFuelApplication]), m => m.Heading == "Recent");
    }
}
