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
    IReadOnlyList<FollowUp> FollowUps,
    IReadOnlyList<ServiceLocation> ServiceLocations,
    IReadOnlyList<Call> Calls,
    IReadOnlyList<ContactGroup> ContactGroups,
    IReadOnlyList<(Guid Group, Guid Contact)> ContactGroupMembers)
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
    private static readonly string[] CallReasons = ["Delivery hasn't come yet", "Needs a call back", "Asked about Head Start spots",
        "Waiting on landlord letter", "Tax help appointment", "Food shelf hours", "Question about application status",
        "Disconnect notice from electric company", "Wants to drop off documents", "Asked for case manager",
        "Youth program sign-up", "Rent help question"];
    /// <summary>Reasons that fit a department, so the made-up board reads sensibly.</summary>
    private static readonly Dictionary<string, string[]> ReasonsByDepartment = new()
    {
        ["Fuel"] = ["Delivery hasn't come yet", "Question about application status", "Disconnect notice from electric company", "Needs a call back"],
        ["Housing"] = ["Waiting on landlord letter", "Rent help question", "Wants to drop off documents", "Asked for case manager"],
        ["Economic"] = ["Tax help appointment", "Asked for case manager", "Needs a call back"],
        ["Food"] = ["Food shelf hours", "Needs a call back"],
        ["Youth"] = ["Youth program sign-up", "Needs a call back"],
        ["HS"] = ["Asked about Head Start spots", "Wants to drop off documents"],
        ["HSCen"] = ["Asked about Head Start spots"],
        ["HSLyn"] = ["Asked about Head Start spots"],
    };
    private static readonly string[] CallNotes = ["Called back, left voicemail", "Spoke with caller, appointment set",
        "Sent application by mail", "Vendor confirmed delivery for Friday", "Referred to Housing"];
    private static readonly string[] FollowUpNotes = ["Call back about the delivery date", "Check that the pay stub came in",
        "Confirm the appointment", "Ask the vendor for the delivery ticket", "Send the application packet"];

    /// <summary>The same data every time for a given seed. Dates are relative to <paramref name="now"/>.</summary>
    public static FakeCrmData Generate(DateTimeOffset now, int seed = 1, int contactCount = 40, int callCount = 60)
    {
        var r = new Random(seed);
        Guid Id() { var b = new byte[16]; r.NextBytes(b); b[7] = (byte)((b[7] & 0x0F) | 0x40); b[8] = (byte)((b[8] & 0x3F) | 0x80); return new Guid(b); }

        var groups = Departments.All.Select(d => new StaffGroup(Id(), d)).ToArray();
        StaffGroup G(string name) => groups.First(g => g.Name == name);
        var fuel = G("Fuel");
        var housing = G("Housing");
        StaffMember[] staff =
        [
            new() { Id = Id(), Name = "Pat Example", Email = "pat@example.org", GroupIds = new HashSet<Guid> { fuel.Id } },
            new() { Id = Id(), Name = "Sam Placeholder", Email = "sam@example.org", GroupIds = new HashSet<Guid> { fuel.Id, G("Economic").Id } },
            new() { Id = Id(), Name = "Lee Sample", Email = "lee@example.org", GroupIds = new HashSet<Guid> { housing.Id } },
            new() { Id = Id(), Name = "Robin Frontdesk", Email = "robin@example.org", GroupIds = new HashSet<Guid> { G("Admin").Id }, SeesAllCalls = true },
            new() { Id = Id(), Name = "Kai Headstart", Email = "kai@example.org", GroupIds = new HashSet<Guid> { G("HS").Id, G("HSCen").Id, G("HSLyn").Id } },
            new() { Id = Id(), Name = "Admin Tester", Email = "admin@example.org", IsAdmin = true },
        ];
        // departments callers mostly ask for
        StaffGroup[] busy = [fuel, fuel, fuel, housing, housing, G("Food"), G("Economic"), G("HS"), G("Outreach"), G("Youth")];

        var contacts = new List<Contact>();
        for (var i = 0; i < contactCount; i++)
        {
            var kind = i % 10 == 9 ? ContactKind.Landlord : i % 10 == 8 ? ContactKind.Vendor : ContactKind.Client;
            var inGroups = new HashSet<Guid> { busy[r.Next(busy.Length)].Id };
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
        ServiceLocation[] locations = [new(Id(), "North"), new(Id(), "South"), new(Id(), "IP/Canaan")];
        var calls = new List<Call>();
        var number = 1001;
        var callers = contacts.Where(c => c.Phone is not null).ToList();
        for (var i = 0; i < callCount; i++)
        {
            var caller = callers[r.Next(callers.Count)];
            var dept = groups.First(g => g.Id == caller.GroupIds.First());
            var at = now.AddMinutes(-r.Next(5, 7 * 24 * 60));
            var answered = staff[r.Next(staff.Length)];
            var inDept = staff.Where(s => s.GroupIds.Contains(dept.Id)).ToList();
            var requested = inDept.Count > 0 && r.Next(3) > 0 ? inDept[r.Next(inDept.Count)].Id : (Guid?)null;
            var age = now - at;
            // recent calls are often still open; a few older ones are still waiting (overdue)
            var status = age < TimeSpan.FromDays(1) ? (CallStatus)r.Next(0, 3)
                : r.Next(8) == 0 ? CallStatus.AttentionNeeded
                : r.Next(5) == 0 ? CallStatus.InProgress : (CallStatus)r.Next(2, 4);
            var notes = new List<CallNote>();
            if (status is CallStatus.InProgress or CallStatus.ClosedFollowUp)
                notes.Add(new CallNote(Id(), requested ?? answered.Id, at.AddMinutes(r.Next(10, 120)), CallNotes[r.Next(CallNotes.Length)]));
            var closedAt = status switch
            {
                CallStatus.ClosedFirstContact => at.AddMinutes(r.Next(1, 5)),
                CallStatus.ClosedFollowUp => notes[0].At,
                _ => (DateTimeOffset?)null,
            };
            calls.Add(new Call
            {
                Id = Id(), Number = number++, ContactId = caller.Id, DepartmentId = dept.Id, AnsweredBy = answered.Id,
                ReceivedAt = at, LoggedAt = at.AddMinutes(1), UpdatedAt = closedAt ?? at.AddMinutes(1),
                Reason = ReasonsByDepartment.TryGetValue(dept.Name, out var fit) ? fit[r.Next(fit.Length)] : CallReasons[r.Next(CallReasons.Length)], RequestedStaffId = requested, Status = status,
                ServiceLocationId = locations[r.Next(locations.Length)].Id, HighImportance = r.Next(8) == 0,
                FromVoicemail = r.Next(5) == 0, Notes = notes,
                ClosedAt = closedAt, ClosedBy = closedAt is null ? null : (requested ?? answered.Id),
            });
        }
        calls.Sort((a, b) => a.ReceivedAt.CompareTo(b.ReceivedAt));
        calls = calls.Select((c, i) => c with { Number = 1001 + i }).ToList();

        // a few made-up contact groups (lists anyone can make)
        var contactGroups = new[] { "Holiday baskets 2026", "Winter coat drive", "Landlords to call back" }
            .Select((name, i) => new ContactGroup { Id = Id(), Name = name, CreatedBy = staff[i % staff.Length].Id, CreatedAt = now.AddDays(-10 + i) })
            .ToList();
        var memberships = new List<(Guid, Guid)>();
        foreach (var c in contacts)
            foreach (var g in contactGroups)
                if (g.Name.StartsWith("Landlords") ? c.Kind == ContactKind.Landlord : c.Kind == ContactKind.Client && r.Next(4) == 0)
                    memberships.Add((g.Id, c.Id));
        return new FakeCrmData(groups, staff, contacts, activities, followUps, locations, calls, contactGroups, memberships);
    }
}
