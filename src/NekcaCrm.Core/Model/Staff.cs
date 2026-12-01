namespace NekcaCrm.Core.Model;

/// <summary>A group of staff, usually one program (e.g. Crisis Fuel). Contacts belong to groups; staff see their groups' contacts.</summary>
public sealed record StaffGroup(Guid Id, string Name);

/// <summary>A NEKCA staff member. Later this comes from Microsoft Entra sign-in and group membership.</summary>
public sealed record StaffMember
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public IReadOnlySet<Guid> GroupIds { get; init; } = new HashSet<Guid>();
    /// <summary>Admins see every contact and may reveal SSNs.</summary>
    public bool IsAdmin { get; init; }
}
