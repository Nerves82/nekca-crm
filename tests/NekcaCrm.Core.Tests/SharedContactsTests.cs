using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Lists;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>Contacts in the shared contacts table (crm.Client), and calls linked to them ("Save caller as contact").</summary>
public class SharedContactsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
    private static readonly CallFilter All = new() { ClosedDays = 30 };
    private static readonly CallListSettings Settings = new()
    {
        UseList = true, SiteUrl = "https://example.sharepoint.com/sites/FrontDesk", ListName = "Phone Log TEST",
        ExtrasServer = "nekca-client-server", ExtrasDatabase = "nekca_client",
    };

    private sealed record Setup(ListCallStore Store, StaffMember Me, CallView Call, InMemoryCallExtrasStore Extras, InMemoryContactStore Contacts,
        FakeListClient List, FixedClock Clock, FakeCrmData Data);

    private static async Task<Setup> Make(bool withExtras = true, InMemoryCallExtrasStore? extras = null, InMemoryContactStore? contacts = null)
    {
        var data = FakeCrmData.Generate(Now);
        var clock = new FixedClock(Now);
        var list = new FakeListClient(clock, data) { CanFilterRecent = false };
        extras ??= new InMemoryCallExtrasStore(clock);
        contacts ??= new InMemoryContactStore(clock);
        var store = new ListCallStore(new InMemoryCrmStore(clock, data with { Calls = [] }), list, Settings, clock, null,
            withExtras ? extras : null, contacts);
        var me = (await store.GetSignedInAsync())!;
        var call = (await store.GetBoardAsync(me, All)).First(v => v.Caller.Phone is not null && v.Caller.LastName.Length > 0);
        return new Setup(store, me, call, extras, contacts, list, clock, data);
    }

    private static Contact Fake(string first, string last, string phone, Guid group) => new()
    {
        FirstName = first, LastName = last, Phone = phone, Address = new Address("1 Pretend Rd", "Newport", "VT", "05855"),
        GroupIds = new HashSet<Guid> { group },
    };

    [Fact]
    public async Task Callers_are_not_saved_contacts_until_someone_saves_them()
    {
        var s = await Make();
        // even a contact with the same phone number isn't assumed to be the caller: the call is linked on purpose
        s.Contacts.Add(Fake("Pat", "Phoneshare", s.Call.Caller.Phone!, s.Call.Call.DepartmentId));
        var v = (await s.Store.GetBoardAsync(s.Me, All)).Single(x => x.Call.Id == s.Call.Call.Id);
        Assert.False(v.CallerSaved);
        Assert.False(s.Store.ContactsHoldPrivateDetails);
    }

    [Fact]
    public async Task Saving_a_caller_puts_the_contact_in_the_shared_table_and_links_the_call()
    {
        var s = await Make();
        var draft = s.Call.Caller with
        {
            Id = Guid.NewGuid(), Ssn = "000-12-3456", DateOfBirth = new DateOnly(1980, 1, 1),
            GroupIds = new HashSet<Guid> { s.Call.Call.DepartmentId },
        };
        var saved = await s.Store.SaveContactAsync(s.Me, draft);
        Assert.Null(saved.Ssn);
        Assert.Null(saved.DateOfBirth);
        Assert.Equal(s.Me.Name, s.Contacts.SavedBy[saved.Id]);

        var v = await s.Store.LinkCallerAsync(s.Me, s.Call.Call.Id, saved.Id);
        Assert.True(v.CallerSaved);
        Assert.Equal(saved.Id, v.Caller.Id);
        Assert.Equal(saved.Id, v.Call.ContactId);
        var x = (await s.Extras.GetChangesAsync(Settings.PhoneLogKey, 0)).Changed.Single();
        Assert.Equal(saved.Id, x.ContactId);
        Assert.Contains(await s.Store.GetCallsForContactAsync(s.Me, saved.Id), c => c.Id == s.Call.Call.Id);
        // the contact page works: timeline and follow-ups find the contact
        Assert.NotNull(await s.Store.GetContactAsync(s.Me, saved.Id));
        await s.Store.GetTimelineAsync(s.Me, saved.Id);
    }

    [Fact]
    public async Task Another_computer_sees_the_link_and_edits_to_the_contact()
    {
        var s = await Make();
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Robin", "Testlink", "8025550142", s.Call.Call.DepartmentId));
        await s.Store.LinkCallerAsync(s.Me, s.Call.Call.Id, saved.Id);

        var other = await Make(extras: s.Extras, contacts: s.Contacts);
        Assert.Equal(saved.Id, (await other.Store.GetCallAsync(other.Me, s.Call.Call.Id))!.Caller.Id);

        await s.Contacts.SaveAsync(saved with { Address = saved.Address with { Town = "Barton" } }, "Fuel Intake");
        other.Clock.Now += ListCallStore.ChoicesRefreshAfter;
        await other.Store.RefreshAsync();
        Assert.Equal("Barton", (await other.Store.GetCallAsync(other.Me, s.Call.Call.Id))!.Caller.Address.Town);
    }

    [Fact]
    public async Task Not_this_person_unlinks_the_call()
    {
        var s = await Make();
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Robin", "Testlink", "8025550142", s.Call.Call.DepartmentId));
        await s.Store.LinkCallerAsync(s.Me, s.Call.Call.Id, saved.Id);
        var v = await s.Store.LinkCallerAsync(s.Me, s.Call.Call.Id, null);
        Assert.False(v.CallerSaved);
        Assert.Equal(s.Call.Caller.Phone, v.Caller.Phone);
    }

    [Fact]
    public async Task Duplicate_check_finds_the_same_phone_or_last_name_likely_ones_first()
    {
        var s = await Make();
        var g = s.Call.Call.DepartmentId;
        s.Contacts.Add(Fake("Sam", "Otherperson", "8025550199", g));
        var sameName = Fake("Alex", "Duplicata", "8025550111", g);
        var samePhone = Fake("Jo", "Elsewise", "8025550123", g);
        var both = Fake("Alexis", "Duplicata", "8025550123", g);
        foreach (var c in new[] { sameName, samePhone, both }) s.Contacts.Add(c);

        var found = await s.Store.FindPossibleMatchesAsync(s.Me, Fake("Al", "duplicata", "(802) 555-0123", g));
        Assert.Equal([both.Id, samePhone.Id, sameName.Id], found.Select(c => c.Id));
        Assert.True(ContactMatching.LikelySame(Fake("Al", "Duplicata", "802 555 0123", g), both));
        Assert.False(ContactMatching.LikelySame(Fake("Al", "Duplicata", "802 555 0123", g), samePhone));
    }

    [Fact]
    public async Task Organizations_without_a_person_match_by_organization()
    {
        var vendor = new Contact { Kind = ContactKind.Vendor, Organization = "Pretend Fuel Co", GroupIds = new HashSet<Guid> { Guid.NewGuid() } };
        var draft = new Contact { Kind = ContactKind.Vendor, Organization = "pretend fuel co" };
        Assert.True(ContactMatching.Possible(draft, vendor));
        Assert.False(ContactMatching.Possible(draft with { Organization = "Other Oil" }, vendor));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Logging_a_call_for_a_saved_contact_links_it()
    {
        var s = await Make();
        var fuel = s.Data.Groups.First(g => g.Name == "Fuel").Id;
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Casey", "Testcaller", "8025550188", fuel));
        Assert.Equal(saved.Id, Assert.Single(await s.Store.FindCallersAsync(s.Me, "555-0188")).Id);
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            ContactId = saved.Id, Phone = "8025550188", CallerName = "Casey Testcaller", DepartmentId = fuel,
            Reason = "Fuel application", StatusLabel = "Attention Needed",
        });
        Assert.True(v.CallerSaved);
        Assert.Equal(saved.Id, v.Caller.Id);
    }

    [Fact]
    public async Task Linking_needs_the_call_extras_database()
    {
        var s = await Make(withExtras: false);
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Robin", "Testlink", "8025550142", s.Call.Call.DepartmentId));
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.LinkCallerAsync(s.Me, s.Call.Call.Id, saved.Id));
        Assert.Contains("call extras database", ex.Message);
    }

    [Fact]
    public async Task Contacts_are_checked_before_they_are_saved()
    {
        var s = await Make();
        var ex = await Assert.ThrowsAsync<CrmException>(() => s.Store.SaveContactAsync(s.Me, new Contact { FirstName = "Only", GroupIds = new HashSet<Guid> { Guid.NewGuid() } }));
        Assert.Contains("first and last name", ex.Message);
    }

    [Fact]
    public async Task Search_goes_to_the_shared_table()
    {
        var s = await Make();
        s.Contacts.Add(Fake("Morgan", "Searchable", "8025550155", s.Call.Call.DepartmentId));
        Assert.Equal("Searchable", Assert.Single(await s.Store.SearchContactsAsync(s.Me, "searchable newport")).LastName);
        s.Contacts.FailWith = "The call extras database can't be reached: check the internet connection.";
        await Assert.ThrowsAsync<CrmException>(() => s.Store.SearchContactsAsync(s.Me, "searchable"));
    }

    [Fact]
    public async Task Without_the_shared_table_the_app_keeps_contacts_and_ssns_as_before()
    {
        var store = new InMemoryCrmStore(new FixedClock(Now), FakeCrmData.Generate(Now));
        Assert.True(((ICrmStore)store).ContactsHoldPrivateDetails);
        var data = FakeCrmData.Generate(Now);
        var admin = data.Staff.First(x => x.IsAdmin);
        var existing = data.Contacts.First(c => c.Phone is not null && c.LastName.Length > 0);
        store = new InMemoryCrmStore(new FixedClock(Now), data);
        var found = await store.FindPossibleMatchesAsync(admin, new Contact { FirstName = "X", LastName = existing.LastName.ToUpperInvariant(), Phone = existing.Phone });
        Assert.Equal(existing.Id, found[0].Id);
    }

    [Fact]
    public async Task A_clients_fuel_applications_come_from_the_shared_table()
    {
        var s = await Make();
        Assert.True(s.Store.HasProgramApplications);
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Robin", "Applicant", "8025550142", s.Call.Call.DepartmentId));
        Assert.Empty(await s.Store.GetApplicationsAsync(s.Me, saved.Id));
        s.Contacts.Applications[saved.Id] = [new ProgramApplication(Guid.NewGuid(), FuelIntakeLink.Program, "Approved", "T123", Now, Now, true)];
        var a = Assert.Single(await s.Store.GetApplicationsAsync(s.Me, saved.Id));
        Assert.Equal(("Crisis Fuel", "Approved"), (a.ProgramName, a.Status));
        Assert.Equal($"nekca-fuel-intake://client/{saved.Id:D}", FuelIntakeLink.For(saved.Id));
        await Assert.ThrowsAsync<CrmException>(() => s.Store.GetApplicationsAsync(s.Me, Guid.NewGuid()));
    }

    [Fact]
    public async Task Without_the_shared_table_there_are_no_applications()
    {
        var data = FakeCrmData.Generate(Now);
        ICrmStore store = new InMemoryCrmStore(new FixedClock(Now), data);
        Assert.False(store.HasProgramApplications);
        Assert.Empty(await store.GetApplicationsAsync(data.Staff[0], data.Contacts[0].Id));
    }

    [Fact]
    public void A_new_calls_caller_becomes_a_draft_once_there_is_enough_to_look_for()
    {
        Assert.Null(ContactMatching.CallerDraft("802 555", "C"));
        var byName = ContactMatching.CallerDraft("", " Casey  Testcaller ")!;
        Assert.Equal(("Casey", "Testcaller", (string?)null), (byName.FirstName, byName.LastName, byName.Phone));
        var byPhone = ContactMatching.CallerDraft("(802) 555-0188", "")!;
        Assert.Equal("8025550188", byPhone.Phone);
        Assert.Equal("Testcaller", ContactMatching.CallerDraft("", "Testcaller, Casey")!.LastName);
    }

    [Fact]
    public async Task Logging_a_call_offers_contacts_that_already_exist_by_name_or_phone()
    {
        var s = await Make();
        var fuel = s.Data.Groups.First(g => g.Name == "Fuel").Id;
        var saved = await s.Store.SaveContactAsync(s.Me, Fake("Casey", "Testcaller", "8025550188", fuel));
        // a different number, same last name: still offered
        var found = await s.Store.FindPossibleMatchesAsync(s.Me, ContactMatching.CallerDraft("802-555-0177", "Casey Testcaller")!);
        Assert.Equal(saved.Id, Assert.Single(found).Id);
        // same number, name not typed yet: offered and it's the same person once the name matches
        Assert.Equal(saved.Id, Assert.Single(await s.Store.FindPossibleMatchesAsync(s.Me, ContactMatching.CallerDraft("8025550188", "")!)).Id);
        Assert.True(ContactMatching.LikelySame(ContactMatching.CallerDraft("8025550188", "casey testcaller")!, saved));
        // with several of the same last name, the one whose first name was typed comes first
        var other = await s.Store.SaveContactAsync(s.Me, Fake("Alex", "Testcaller", "8025550166", fuel));
        Assert.Equal([saved.Id, other.Id], (await s.Store.FindPossibleMatchesAsync(s.Me, ContactMatching.CallerDraft("", "Cas Testcaller")!)).Select(c => c.Id));
        Assert.Equal([other.Id, saved.Id], (await s.Store.FindPossibleMatchesAsync(s.Me, ContactMatching.CallerDraft("", "Al Testcaller")!)).Select(c => c.Id));
        // using it links the call
        var v = await s.Store.LogCallAsync(s.Me, new CallEntry
        {
            ContactId = saved.Id, Phone = "802-555-0177", CallerName = "Casey Testcaller", DepartmentId = fuel,
            Reason = "Fuel application", StatusLabel = "Attention Needed",
        });
        Assert.True(v.CallerSaved);
        Assert.Equal(saved.Id, v.Caller.Id);
    }
}
