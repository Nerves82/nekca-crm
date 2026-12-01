using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Storage;

/// <summary>Refused: the staff member may not see or change this, or the data has problems.</summary>
public sealed class CrmException(string message) : Exception(message);

/// <summary>
/// Everything the screens read and write. Every call names the staff member acting, and the store applies
/// <see cref="Rules.Access"/>. Today: <see cref="InMemoryCrmStore"/> with fake data. Next: a client for the web API.
/// </summary>
public interface ICrmStore
{
    Task<IReadOnlyList<StaffGroup>> GetGroupsAsync();
    Task<IReadOnlyList<StaffMember>> GetStaffAsync();

    Task<IReadOnlyList<Contact>> SearchContactsAsync(StaffMember me, string? query);
    /// <summary>Null when it doesn't exist or <paramref name="me"/> may not see it.</summary>
    Task<Contact?> GetContactAsync(StaffMember me, Guid id);
    /// <summary>Adds or updates; returns the stored copy.</summary>
    Task<Contact> SaveContactAsync(StaffMember me, Contact contact);

    Task<IReadOnlyList<Activity>> GetTimelineAsync(StaffMember me, Guid contactId);
    Task<Activity> LogActivityAsync(StaffMember me, Activity activity);

    Task<IReadOnlyList<FollowUp>> GetFollowUpsAsync(StaffMember me, Guid contactId);
    /// <summary>Open follow-ups assigned to <paramref name="me"/>, with their contacts.</summary>
    Task<IReadOnlyList<(FollowUp FollowUp, Contact Contact)>> GetMyFollowUpsAsync(StaffMember me);
    Task<FollowUp> AddFollowUpAsync(StaffMember me, FollowUp followUp);
    Task<FollowUp> CompleteFollowUpAsync(StaffMember me, Guid followUpId);
}

/// <summary>Who is using the app. Desktop: chosen at start while there's no sign-in; later from Microsoft Entra.</summary>
public interface ICurrentStaff
{
    StaffMember Me { get; }
}
