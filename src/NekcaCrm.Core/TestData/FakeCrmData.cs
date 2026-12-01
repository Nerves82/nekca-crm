using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.TestData;

/// <summary>
/// Made-up people for previews, tests and the DEV database. Obviously fake: SSNs start with 000 (never issued),
/// phone numbers are 802-555-01xx (reserved for fiction), emails use example.org.
/// </summary>
public sealed record FakeCrmData(
    IReadOnlyList<StaffGroup> Groups,
    IReadOnlyList<StaffMember> Staff,
    IReadOnlyList<Contact> Contacts,
    IReadOnlyList<Activity> Activities,
    IReadOnlyList<FollowUp> FollowUps)
{
    private static readonly string[] First = ["Avery", "Jordan", "Casey", "Riley", "Morgan", "Quinn", "Rowan", "Sage", "Taylor", "Emerson",
        "Harper", "Reese", "Skyler", "Dakota", "Finley", "Hayden", "Jamie", "Kendall", "Logan", "Parker"];
    private static readonly string[] Last = ["Testerson", "Sampleton", "Example", "Placeholder", "Mockridge", "Fakename", "Demo",
        "Trialworth", "Dummyfield", "Specimen"];
    private static readonly string[] Towns = ["Newport", "St. Johnsbury", "Barton", "Derby", "Lyndonville", "Island Pond", "Orleans", "Hardwick"];
    private static readonly string[] Streets = ["Test Rd", "Sample St", "Example Ave", "Placeholder Ln", "Mock Hill Rd"];
    private static readonly string[] Summaries = ["Asked when the fuel delivery is coming", "Called back about missing pay stub",
        "Dropped off proof of income", "Left voicemail about appointment", "Confirmed delivery with vendor",
        "Asked about electric disconnect notice", "Scheduled intake appointment", "Explained what documents to bring"];
    private static readonly string[] PartnerSummaries = ["Confirmed delivery for a client", "Sent purchase order", "Asked about payment status",
        "Discussed rent arrears for a tenant", "Updated price per gallon"];
    private static readonly string[] FollowUpNotes = ["Call back about the delivery date", "Check that the pay stub came in",
        "Confirm the appointment", "Ask the vendor for the delivery ticket", "Send the application packet"];

    /// <summary>The same data every time for a given seed. Dates are relative to <paramref name="now"/>.</summary>
    public static FakeCrmData Generate(DateTimeOffset now, int seed = 1, int contactCount = 40)
    {
        var r = new Random(seed);
        Guid Id() { var b = new byte[16]; r.NextBytes(b); b[7] = (byte)((b[7] & 0x0F) | 0x40); b[8] = (byte)((b[8] & 0x3F) | 0x80); return new Guid(b); }

        var fuel = new StaffGroup(Id(), "Crisis Fuel");
        var weather = new StaffGroup(Id(), "Weatherization");
        var housing = new StaffGroup(Id(), "Housing");
        StaffGroup[] groups = [fuel, weather, housing];
        StaffMember[] staff =
        [
            new() { Id = Id(), Name = "Pat Example", Email = "pat@example.org", GroupIds = new HashSet<Guid> { fuel.Id } },
            new() { Id = Id(), Name = "Sam Placeholder", Email = "sam@example.org", GroupIds = new HashSet<Guid> { fuel.Id, weather.Id } },
            new() { Id = Id(), Name = "Lee Sample", Email = "lee@example.org", GroupIds = new HashSet<Guid> { housing.Id } },
            new() { Id = Id(), Name = "Admin Tester", Email = "admin@example.org", IsAdmin = true },
        ];

        var contacts = new List<Contact>();
        for (var i = 0; i < contactCount; i++)
        {
            var kind = i % 10 == 9 ? ContactKind.Landlord : i % 10 == 8 ? ContactKind.Vendor : ContactKind.Client;
            var inGroups = new HashSet<Guid> { groups[r.Next(groups.Length)].Id };
            if (r.Next(4) == 0) inGroups.Add(fuel.Id);
            var first = First[r.Next(First.Length)];
            var last = Last[r.Next(Last.Length)];
            var created = now.AddDays(-r.Next(30, 400));
            contacts.Add(new Contact
            {
                Id = Id(),
                Kind = kind,
                FirstName = kind == ContactKind.Vendor ? "" : first,
                LastName = kind == ContactKind.Vendor ? "" : last,
                Organization = kind switch { ContactKind.Vendor => $"{last} Test Fuel Co.", ContactKind.Landlord => $"{last} Sample Properties", _ => null },
                Phone = $"802555{(100 + i % 100):D4}"[..10],
                Email = r.Next(3) == 0 ? null : $"{first}.{last}{i}@example.org".ToLowerInvariant(),
                Address = new Address($"{r.Next(1, 999)} {Streets[r.Next(Streets.Length)]}", Towns[r.Next(Towns.Length)], "VT", "05" + r.Next(800, 899)),
                DateOfBirth = kind == ContactKind.Client ? DateOnly.FromDateTime(now.Date).AddDays(-r.Next(18 * 365, 90 * 365)) : null,
                Ssn = kind == ContactKind.Client ? $"000{r.Next(10, 99)}{r.Next(1000, 9999)}" : null,
                GroupIds = inGroups,
                CreatedAt = created,
                UpdatedAt = created,
            });
        }

        var activities = new List<Activity>();
        var followUps = new List<FollowUp>();
        foreach (var c in contacts)
        {
            var who = staff.Where(s => s.GroupIds.Overlaps(c.GroupIds)).DefaultIfEmpty(staff[^1]).ToList();
            for (var j = r.Next(0, 6); j > 0; j--)
            {
                var type = (ActivityType)r.Next(0, 6);
                var at = now.AddDays(-r.Next(0, 60)).AddMinutes(-r.Next(0, 600));
                activities.Add(new Activity
                {
                    Id = Id(), ContactId = c.Id, Type = type,
                    Direction = type is ActivityType.PhoneCall or ActivityType.Email ? (Direction)r.Next(1, 3) : Direction.None,
                    OccurredAt = at, LoggedAt = at.AddMinutes(r.Next(0, 30)), LoggedBy = who[r.Next(who.Count)].Id,
                    Summary = c.Kind == ContactKind.Client ? Summaries[r.Next(Summaries.Length)] : PartnerSummaries[r.Next(PartnerSummaries.Length)],
                    Outcome = r.Next(3) == 0 ? "Resolved" : null,
                });
            }
            if (r.Next(3) == 0)
            {
                var by = who[r.Next(who.Count)];
                followUps.Add(new FollowUp
                {
                    Id = Id(), ContactId = c.Id, AssignedTo = by.Id, CreatedBy = by.Id,
                    Due = DateOnly.FromDateTime(now.Date).AddDays(r.Next(-5, 10)),
                    Note = FollowUpNotes[r.Next(FollowUpNotes.Length)],
                    CreatedAt = now.AddDays(-r.Next(1, 10)),
                });
            }
        }
        return new FakeCrmData(groups, staff, contacts, activities, followUps);
    }
}
