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
    public async Task A_limit_takes_the_newest_callers_and_the_next_run_carries_on()
    {
        var (store, me, contacts, _) = await Make();
        var all = await CallerContacts.PlanAsync(store, me);
        Assert.Equal(0, all.CallersLeft);
        Assert.True(all.Callers.Count > 5);

        var first = await CallerContacts.PlanAsync(store, me, limit: 2);
        Assert.Equal(2, first.Callers.Count);
        Assert.Equal(all.Callers.Count - 2, first.CallersLeft);
        var newest = all.Callers.OrderByDescending(c => c.CallIds.Max(id => store.GetCallAsync(me, id).Result!.Call.ReceivedAt)).Take(2)
            .Select(c => c.Draft.DisplayName).Order();
        Assert.Equal(newest, first.Callers.Select(c => c.Draft.DisplayName).Order());
        await CallerContacts.RunAsync(store, me, first);

        var next = await CallerContacts.PlanAsync(store, me, limit: 2);
        Assert.Equal(all.Callers.Count - 4, next.CallersLeft);
        Assert.Empty(next.Callers.Select(c => c.Draft.DisplayName).Intersect(first.Callers.Select(c => c.Draft.DisplayName)));

        // keep going until done: the same total as one run without a limit
        var plan = next;
        while (plan.Callers.Count > 0) { await CallerContacts.RunAsync(store, me, plan); plan = await CallerContacts.PlanAsync(store, me, limit: 2); }
        Assert.Equal(0, plan.CallersLeft);
        Assert.Equal(all.NewContacts, (await contacts.SearchAsync(null, 10_000)).Count);
    }

    [Fact]
    public async Task Cancel_stops_a_run_part_way_and_says_so()
    {
        var (store, me, contacts, _) = await Make();
        var plan = await CallerContacts.PlanAsync(store, me);
        using var stop = new CancellationTokenSource();
        var steps = 0;
        var report = await CallerContacts.RunAsync(store, me, plan, new SyncProgress(_ => { if (++steps == 3) stop.Cancel(); }), stop.Token);
        Assert.True(report.Stopped);
        Assert.True(report.ContactsMade <= 3);
        Assert.Equal(report.ContactsMade, (await contacts.SearchAsync(null, 10_000)).Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CallerContacts.PlanAsync(store, me, null, stop.Token));
    }

    [Fact]
    public async Task Progress_counts_every_caller_up_to_the_total()
    {
        var (store, me, _, _) = await Make();
        var seen = new List<CallerContactsProgress>();
        var plan = await CallerContacts.PlanAsync(store, me, new SyncProgress(seen.Add), limit: 5);
        Assert.Equal(0, seen[0].Total);   // reading the call log: no count yet
        var checks = seen.Skip(1).ToList();
        Assert.Equal(Enumerable.Range(0, 6), checks.Select(x => x.Done));
        Assert.All(checks, x => Assert.Equal(5, x.Total));
        Assert.Equal(100, checks[^1].Percent);

        seen.Clear();
        await CallerContacts.RunAsync(store, me, plan, new SyncProgress(seen.Add));
        Assert.Equal(Enumerable.Range(0, plan.Callers.Count + 1), seen.Select(x => x.Done));
        Assert.All(seen, x => Assert.Equal("Making contacts", x.Step));
    }

    private sealed class SyncProgress(Action<CallerContactsProgress> report) : IProgress<CallerContactsProgress>
    {
        public void Report(CallerContactsProgress value) => report(value);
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
