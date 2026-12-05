using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>Settings > "Make contacts from past callers": contacts for the callers in the call log (made-up data only).</summary>
public class CallerContactsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
    private static readonly CallListSettings Settings = new()
    {
        UseList = true, SiteUrl = "https://example.sharepoint.com/sites/FrontDesk", ListName = "Phone Log TEST",
        ExtrasServer = "nekca-client-server", ExtrasDatabase = "nekca_client", AdminEmails = [],
    };

    private static async Task<(ListCallStore Store, StaffMember Admin, InMemoryContactStore Contacts, FakeCrmData Data)> Make()
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        var contacts = new InMemoryContactStore(clock);
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, Settings, clock, null,
            new InMemoryCallExtrasStore(clock), contacts);
        var me = (await store.GetSignedInAsync())!;
        Assert.True(me.IsAdmin);
        return (store, me, contacts, data);
    }

    [Theory]
    [InlineData("Pretend Fuel Co.", true)]
    [InlineData("Sample Oil", true)]
    [InlineData("Robin Testcaller", false)]
    [InlineData("Cohen Testperson", false)]
    public void Organizations_are_told_from_people(string name, bool org) =>
        Assert.Equal(org, CallerContacts.LooksLikeOrganization(name));

    [Fact]
    public void Drafts_from_what_was_typed_on_the_call()
    {
        var fuel = Guid.NewGuid();
        var person = CallerContacts.DraftFor("Robin  Testcaller", "8025550142", "Newport", [fuel, Guid.Empty])!;
        Assert.Equal((ContactKind.Client, "Robin", "Testcaller", "Newport"), (person.Kind, person.FirstName, person.LastName, person.Address.Town));
        Assert.Equal([fuel], person.GroupIds);
        var company = CallerContacts.DraftFor("Pretend Fuel Co.", "8025550100", null, [fuel])!;
        Assert.Equal((ContactKind.Other, "Pretend Fuel Co."), (company.Kind, company.Organization));
        Assert.Equal(ContactKind.Other, CallerContacts.DraftFor("Testcaller", null, null, [fuel])!.Kind);   // one name: kept, not a client
        Assert.Null(CallerContacts.DraftFor("  ", null, null, [fuel]));
    }

    [Fact]
    public async Task A_dry_run_counts_and_changes_nothing()
    {
        var (store, me, contacts, _) = await Make();
        var plan = await CallerContacts.PlanAsync(store, me);
        Assert.True(plan.Calls > 0);
        Assert.True(plan.NewContacts > 0);
        Assert.Equal(plan.Calls, plan.AlreadyOnAContact + plan.NoPhone + plan.NoName + plan.NoDepartment + plan.CallsToLink);
        Assert.Empty(await contacts.SearchAsync(null));
        Assert.All(await store.GetBoardAsync(me, CallerContacts.AllCalls), v => Assert.False(v.CallerSaved));
        // the same caller (phone + last name) on several calls is one contact
        Assert.Equal(plan.Callers.Count, plan.Callers.Select(c => (c.Draft.Phone, c.Draft.LastName.ToLowerInvariant(), c.Draft.Organization)).Distinct().Count());
    }

    [Fact]
    public async Task A_run_makes_the_contacts_links_the_calls_and_running_again_does_nothing_new()
    {
        var (store, me, contacts, _) = await Make();
        var plan = await CallerContacts.PlanAsync(store, me);
        var report = await CallerContacts.RunAsync(store, me, plan);
        Assert.Empty(report.Problems);
        Assert.Equal(plan.NewContacts, report.ContactsMade);
        Assert.Equal(plan.CallsToLink, report.CallsLinked);
        Assert.Equal(plan.NewContacts, (await contacts.SearchAsync(null, 10_000)).Count);
        var board = await store.GetBoardAsync(me, CallerContacts.AllCalls);
        Assert.Equal(plan.CallsToLink + plan.AlreadyOnAContact, board.Count(v => v.CallerSaved));

        var again = await CallerContacts.PlanAsync(store, me);
        Assert.Equal(0, again.NewContacts);
        Assert.Equal(0, again.CallsToLink);
        Assert.Equal(0, (await CallerContacts.RunAsync(store, me, again)).ContactsMade);
    }

    [Fact]
    public async Task A_caller_already_saved_gets_their_calls_and_no_second_contact()
    {
        var (store, me, contacts, _) = await Make();
        var first = (await CallerContacts.PlanAsync(store, me)).Callers.First(c => c.Draft.Kind == ContactKind.Client);
        var saved = await store.SaveContactAsync(me, first.Draft);   // as if someone saved this caller by hand

        var plan = await CallerContacts.PlanAsync(store, me);
        var same = plan.Callers.Single(c => c.Existing?.Id == saved.Id);
        await CallerContacts.RunAsync(store, me, plan);
        Assert.Single(await contacts.SearchAsync(null, 10_000), c => c.Phone == saved.Phone && c.LastName == saved.LastName);
        Assert.All(same.CallIds, id => Assert.Equal(saved.Id, store.GetCallAsync(me, id).Result!.Caller.Id));
    }

    [Fact]
    public async Task Only_admins()
    {
        var (store, me, _, _) = await Make();
        var notAdmin = me with { IsAdmin = false };
        await Assert.ThrowsAsync<CrmException>(() => CallerContacts.PlanAsync(store, notAdmin));
        await Assert.ThrowsAsync<CrmException>(() => CallerContacts.RunAsync(store, notAdmin, new CallerContactsPlan(0, 0, 0, 0, 0, [])));
    }
}
