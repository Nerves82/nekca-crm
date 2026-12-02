using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Rules;

/// <summary>
/// Who may see what. The web API enforces this (and the database's row-level security backs it up); the screens use
/// the same rules so they never offer what the API would refuse.
/// </summary>
public static class Access
{
    /// <summary>Admins and front desk (who answer for every department) see every contact; others their departments'.</summary>
    public static bool CanSee(StaffMember staff, Contact contact) =>
        staff.IsAdmin || staff.SeesAllCalls || contact.GroupIds.Overlaps(staff.GroupIds);

    /// <summary>Full SSNs: admins only for now (open question #30). Every reveal is audited.</summary>
    public static bool CanRevealSsn(StaffMember staff, Contact contact) => staff.IsAdmin && CanSee(staff, contact);

    /// <summary>Staff may only put a contact in groups they belong to (admins: any).</summary>
    public static bool CanAssignGroups(StaffMember staff, IEnumerable<Guid> groupIds) =>
        staff.IsAdmin || groupIds.All(staff.GroupIds.Contains);
}
