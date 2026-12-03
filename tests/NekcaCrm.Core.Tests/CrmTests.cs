using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Security;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

/// <summary>A clock fixed at a known time, so tests don't depend on today.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public class PhoneTests
{
    [Theory]
    [InlineData("(802) 555-0142", "8025550142")]
    [InlineData("802.555.0142", "8025550142")]
    [InlineData("1-802-555-0142", "8025550142")]
    [InlineData("555-0142", null)]
    [InlineData("802-555-CALL", null)]
    [InlineData("", null)]
    public void Normalizes(string input, string? expected) => Assert.Equal(expected, Phone.Normalize(input));

    [Fact]
    public void Formats() => Assert.Equal("(802) 555-0142", Phone.Format("8025550142"));

    [Fact]
    public void Teams_call_links()
    {
        Assert.Equal("+18025550142", Phone.E164("(802) 555-0142"));
        // the form Microsoft documents for calling a phone number from Teams
        Assert.Equal("msteams:/l/call/0/0?users=4:+18025550142", Phone.TeamsCallLink("1-802-555-0142"));
        Assert.Null(Phone.TeamsCallLink("555-0142"));
        Assert.Null(Phone.TeamsCallLink(null));
    }
}

public class ContactRuleTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);
    private static readonly Guid Fuel = Guid.NewGuid();

    private static Contact Client() => new()
    {
        FirstName = "Avery", LastName = "Testerson", Phone = "802-555-0101", GroupIds = new HashSet<Guid> { Fuel },
        Ssn = "000-12-3456",
    };

    [Fact]
    public void A_good_client_has_no_problems() => Assert.Empty(ContactRules.Problems(Client(), Today));

    [Fact]
    public void Display_name_is_last_first_or_organization()
    {
        Assert.Equal("Testerson, Avery", Client().DisplayName);
        Assert.Equal("Example Test Fuel Co.", new Contact { Kind = ContactKind.Vendor, Organization = "Example Test Fuel Co." }.DisplayName);
    }

    [Fact]
    public void Finds_each_problem()
    {
        var bad = Client() with { LastName = "", Phone = "555-01", Email = "nope", Ssn = "123", DateOfBirth = Today.AddDays(1), GroupIds = new HashSet<Guid>() };
        var p = ContactRules.Problems(bad, Today);
        Assert.Contains(p, x => x.Contains("first and last"));
        Assert.Contains(p, x => x.Contains("Phone"));
        Assert.Contains(p, x => x.Contains("Email"));
        Assert.Contains(p, x => x.Contains("SSN"));
        Assert.Contains(p, x => x.Contains("birth"));
        Assert.Contains(p, x => x.Contains("group"));
    }

    [Fact]
    public void A_vendor_needs_only_an_organization()
    {
        var v = new Contact { Kind = ContactKind.Vendor, Organization = "Sample Test Fuel Co.", GroupIds = new HashSet<Guid> { Fuel } };
        Assert.Empty(ContactRules.Problems(v, Today));
    }

    [Fact]
    public void Clean_stores_digits_only()
    {
        var c = ContactRules.Clean(Client() with { FirstName = " Avery ", Phone = "(802) 555-0101" });
        Assert.Equal("Avery", c.FirstName);
        Assert.Equal("8025550101", c.Phone);
        Assert.Equal("000123456", c.Ssn);
    }
}

public class SearchAndAccessTests
{
    private static readonly Guid Fuel = Guid.NewGuid(), Housing = Guid.NewGuid();
    private static readonly StaffMember FuelStaff = new() { Name = "Pat Example", GroupIds = new HashSet<Guid> { Fuel } };
    private static readonly StaffMember Admin = new() { Name = "Admin Tester", IsAdmin = true };

    private static readonly Contact Smith = new()
    {
        FirstName = "Jordan", LastName = "Sampleton", Phone = "8025550123", Ssn = "000554321",
        Address = new Address("12 Test Rd", "Barton", "VT", "05822"), GroupIds = new HashSet<Guid> { Fuel },
    };
    private static readonly Contact HousingOnly = Smith with { Id = Guid.NewGuid(), FirstName = "Casey", GroupIds = new HashSet<Guid> { Housing } };

    [Theory]
    [InlineData("sampleton")]
    [InlineData("jordan barton")]
    [InlineData("(802) 555-0123")]
    [InlineData("4321")]
    [InlineData("0123")]
    [InlineData("05822")]
    [InlineData("")]
    public void Matches(string query) => Assert.True(ContactSearch.Matches(Smith, query));

    [Theory]
    [InlineData("jordan newport")]
    [InlineData("802-555-0199")]
    [InlineData("9999")]
    public void Does_not_match(string query) => Assert.False(ContactSearch.Matches(Smith, query));

    [Fact]
    public void Staff_see_only_their_groups()
    {
        Assert.True(Access.CanSee(FuelStaff, Smith));
        Assert.False(Access.CanSee(FuelStaff, HousingOnly));
        Assert.True(Access.CanSee(Admin, HousingOnly));
        Assert.Equal([Smith], ContactSearch.Find([Smith, HousingOnly], FuelStaff, "sampleton"));
    }

    [Fact]
    public void Only_admins_reveal_ssns()
    {
        Assert.False(Access.CanRevealSsn(FuelStaff, Smith));
        Assert.True(Access.CanRevealSsn(Admin, Smith));
    }
}

public class TimelineAndFollowUpTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Fact]
    public void Timeline_is_newest_first_for_one_contact()
    {
        var id = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var a = new Activity { ContactId = id, OccurredAt = t0, Summary = "old" };
        var b = new Activity { ContactId = id, OccurredAt = t0.AddDays(2), Summary = "new" };
        var other = new Activity { ContactId = Guid.NewGuid(), OccurredAt = t0.AddDays(5), Summary = "someone else" };
        Assert.Equal(["new", "old"], ActivityRules.Timeline([a, other, b], id).Select(x => x.Summary));
    }

    [Fact]
    public void Calls_need_a_direction_and_a_summary()
    {
        var now = DateTimeOffset.Now;
        var p = ActivityRules.Problems(new Activity { Type = ActivityType.PhoneCall, OccurredAt = now }, now);
        Assert.Contains(p, x => x.Contains("summary"));
        Assert.Contains(p, x => x.Contains("reached"));
        Assert.Empty(ActivityRules.Problems(new Activity { Type = ActivityType.Note, Summary = "ok", OccurredAt = now }, now));
        Assert.NotEmpty(ActivityRules.Problems(new Activity { Type = ActivityType.Note, Summary = "ok", OccurredAt = now.AddHours(2) }, now));
    }

    [Theory]
    [InlineData(-1, FollowUpStatus.Overdue)]
    [InlineData(0, FollowUpStatus.DueToday)]
    [InlineData(3, FollowUpStatus.Upcoming)]
    public void Follow_up_status(int days, FollowUpStatus expected) =>
        Assert.Equal(expected, FollowUpRules.Status(new FollowUp { Due = Today.AddDays(days) }, Today));

    [Fact]
    public void Done_wins_over_overdue() =>
        Assert.Equal(FollowUpStatus.Done, FollowUpRules.Status(new FollowUp { Due = Today.AddDays(-9), CompletedAt = DateTimeOffset.Now }, Today));
}

public class InMemoryStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private static (InMemoryCrmStore Store, FakeCrmData Data) Make()
    {
        var data = FakeCrmData.Generate(Now);
        return (new InMemoryCrmStore(new FixedClock(Now), data), data);
    }

    [Fact]
    public void Fake_data_is_obviously_fake_and_repeatable()
    {
        var data = FakeCrmData.Generate(Now);
        Assert.All(data.Contacts.Where(c => c.Ssn is not null), c => Assert.True(Ssn.IsTestNumber(c.Ssn)));
        Assert.All(data.Contacts, c => Assert.StartsWith("802555", c.Phone));
        Assert.All(data.Contacts.Where(c => c.Email is not null), c => Assert.EndsWith("@example.org", c.Email));
        Assert.All(data.Contacts, c => Assert.Empty(ContactRules.Problems(c, DateOnly.FromDateTime(Now.Date))));
        Assert.Equal(data.Contacts.Select(c => c.Id), FakeCrmData.Generate(Now).Contacts.Select(c => c.Id));
    }

    [Fact]
    public async Task Staff_cannot_open_contacts_outside_their_groups()
    {
        var (store, data) = Make();
        var pat = data.Staff[0];
        var hidden = data.Contacts.First(c => !Access.CanSee(pat, c));
        Assert.Null(await store.GetContactAsync(pat, hidden.Id));
        await Assert.ThrowsAsync<CrmException>(() => store.GetTimelineAsync(pat, hidden.Id));
        await Assert.ThrowsAsync<CrmException>(() => store.LogActivityAsync(pat, new Activity { ContactId = hidden.Id, Type = ActivityType.Note, Summary = "x", OccurredAt = Now }));
        Assert.DoesNotContain(await store.SearchContactsAsync(pat, null), c => c.Id == hidden.Id);
    }

    [Fact]
    public async Task Logging_a_call_puts_it_on_top_of_the_timeline_as_me()
    {
        var (store, data) = Make();
        var pat = data.Staff[0];
        var c = data.Contacts.First(x => Access.CanSee(pat, x));
        var logged = await store.LogActivityAsync(pat, new Activity
        {
            ContactId = c.Id, Type = ActivityType.PhoneCall, Direction = Direction.Inbound, OccurredAt = Now, Summary = "  Asked about delivery  ",
            LoggedBy = Guid.NewGuid(),
        });
        Assert.Equal(pat.Id, logged.LoggedBy);
        Assert.Equal("Asked about delivery", logged.Summary);
        Assert.Equal(logged.Id, (await store.GetTimelineAsync(pat, c.Id))[0].Id);
    }

    [Fact]
    public async Task Follow_ups_show_in_my_list_until_done()
    {
        var (store, data) = Make();
        var pat = data.Staff[0];
        var c = data.Contacts.First(x => Access.CanSee(pat, x));
        var f = await store.AddFollowUpAsync(pat, new FollowUp { ContactId = c.Id, AssignedTo = pat.Id, Due = DateOnly.FromDateTime(Now.Date), Note = "Call back" });
        Assert.Contains(await store.GetMyFollowUpsAsync(pat), x => x.FollowUp.Id == f.Id);
        await store.CompleteFollowUpAsync(pat, f.Id);
        Assert.DoesNotContain(await store.GetMyFollowUpsAsync(pat), x => x.FollowUp.Id == f.Id);
    }

    [Fact]
    public async Task A_follow_up_cannot_go_to_someone_who_cannot_see_the_contact()
    {
        var (store, data) = Make();
        var pat = data.Staff[0];
        var lee = data.Staff.First(s => s.Name == "Lee Sample");
        var c = data.Contacts.First(x => Access.CanSee(pat, x) && !Access.CanSee(lee, x));
        await Assert.ThrowsAsync<CrmException>(() => store.AddFollowUpAsync(pat, new FollowUp { ContactId = c.Id, AssignedTo = lee.Id, Due = DateOnly.FromDateTime(Now.Date), Note = "x" }));
    }

    [Fact]
    public async Task Saving_checks_rules_and_group_rights()
    {
        var (store, data) = Make();
        var pat = data.Staff[0];
        var fuel = data.Groups.First(g => g.Name == "Fuel");
        var housing = data.Groups.First(g => g.Name == "Housing");
        var saved = await store.SaveContactAsync(pat, new Contact { FirstName = "Riley", LastName = "Mockridge", Phone = "(802) 555-0177", GroupIds = new HashSet<Guid> { fuel.Id } });
        Assert.Equal("8025550177", saved.Phone);
        Assert.Equal(Now, saved.CreatedAt);
        await Assert.ThrowsAsync<CrmException>(() => store.SaveContactAsync(pat, saved with { LastName = "" }));
        await Assert.ThrowsAsync<CrmException>(() => store.SaveContactAsync(pat, saved with { GroupIds = new HashSet<Guid> { fuel.Id, housing.Id } }));
    }
}
