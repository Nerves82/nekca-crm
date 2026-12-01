namespace NekcaCrm.Core.Model;

/// <summary>What sort of contact a profile is. Clients are people NEKCA serves; the rest are people NEKCA works with.</summary>
public enum ContactKind { Client, Landlord, Vendor, Partner, Other }

public sealed record Address(string Street = "", string Town = "", string State = "VT", string Zip = "")
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Street) && string.IsNullOrWhiteSpace(Town) && string.IsNullOrWhiteSpace(Zip);
    public override string ToString() =>
        string.Join(", ", new[] { Street, Town, $"{State} {Zip}".Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// One profile per person (or organization) NEKCA deals with. Shared by every program; what a program records about
/// a client lives on that program's enrollment, not here.
/// </summary>
public sealed record Contact
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ContactKind Kind { get; init; } = ContactKind.Client;
    public string FirstName { get; init; } = "";
    public string LastName { get; init; } = "";
    /// <summary>Company or agency, e.g. a fuel vendor or a landlord's management company. May be the only name.</summary>
    public string? Organization { get; init; }
    /// <summary>Ten digits, no punctuation (see <see cref="Rules.Phone"/>).</summary>
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public Address Address { get; init; } = new();
    public DateOnly? DateOfBirth { get; init; }
    /// <summary>Nine digits. Never shown in full on a list; the database encrypts it (see PROJECT_NOTES.md).</summary>
    public string? Ssn { get; init; }
    /// <summary>The staff groups that can see this contact (usually the programs serving them). At least one.</summary>
    public IReadOnlySet<Guid> GroupIds { get; init; } = new HashSet<Guid>();
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>"Last, First", or the organization when there's no person's name.</summary>
    public string DisplayName
    {
        get
        {
            var person = (LastName.Trim(), FirstName.Trim()) switch
            {
                ("", "") => "",
                (var l, "") => l,
                ("", var f) => f,
                (var l, var f) => $"{l}, {f}",
            };
            return person.Length > 0 ? person : Organization?.Trim() ?? "";
        }
    }
}
