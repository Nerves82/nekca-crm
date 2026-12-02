namespace NekcaCrm.Core.Model;

/// <summary>A NEKCA department (e.g. Fuel, Housing): a group of staff. Contacts and calls belong to departments; staff see their departments' ones.</summary>
public sealed record StaffGroup(Guid Id, string Name);

/// <summary>A NEKCA staff member. Later this comes from Microsoft Entra sign-in and group membership.</summary>
public sealed record StaffMember
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public IReadOnlySet<Guid> GroupIds { get; init; } = new HashSet<Guid>();
    /// <summary>Admins see every contact and call, manage lists, and may reveal SSNs.</summary>
    public bool IsAdmin { get; init; }
    /// <summary>Front desk: answers the phone for every department, so sees every call and caller.</summary>
    public bool SeesAllCalls { get; init; }
}
