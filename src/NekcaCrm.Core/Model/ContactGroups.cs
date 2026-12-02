namespace NekcaCrm.Core.Model;

/// <summary>
/// A named list of contacts that any staff member can make, e.g. "Winter coat drive" or "Landlords in Newport".
/// Unlike departments (<see cref="StaffGroup"/>), contact groups never decide who can see a contact: everyone sees every
/// group, but only the contacts in it that they're allowed to see. Private groups may come later.
/// </summary>
public sealed record ContactGroup
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>A group with how many of its contacts the viewer can see.</summary>
public sealed record ContactGroupView(ContactGroup Group, int Members);
