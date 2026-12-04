namespace NekcaCrm.Core.Model;

/// <summary>A NEKCA department (e.g. Fuel, Housing): a group of staff. Contacts and calls belong to departments; staff see their departments' ones.</summary>
/// <remarks>A removed department that is still used by contacts, calls or staff is retired instead: it keeps its name on
/// old records but isn't offered for new ones.</remarks>
public sealed record StaffGroup(Guid Id, string Name, bool Retired = false);

/// <summary>A NEKCA staff member. Later this comes from Microsoft Entra sign-in and group membership.</summary>
public sealed record StaffMember
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public IReadOnlySet<Guid> GroupIds { get; init; } = new HashSet<Guid>();
    /// <summary>The service locations this person works at (North, South…), for "My location" on the call board.</summary>
    public IReadOnlySet<Guid> LocationIds { get; init; } = new HashSet<Guid>();
    /// <summary>Admins see every contact and call, manage lists, and may reveal SSNs.</summary>
    public bool IsAdmin { get; init; }
    /// <summary>Front desk: answers the phone for every department, so sees every call and caller.</summary>
    public bool SeesAllCalls { get; init; }
}
