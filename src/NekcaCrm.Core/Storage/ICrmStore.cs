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

    // --- call log ---

    Task<IReadOnlyList<ServiceLocation>> GetServiceLocationsAsync();
    /// <summary>Admins only. Adds, renames, retires or brings back a location.</summary>
    Task<ServiceLocation> SaveServiceLocationAsync(StaffMember me, ServiceLocation location);
    /// <summary>Admins only. Deletes a location no call uses; one that is used is retired instead. True if deleted.</summary>
    Task<bool> RemoveServiceLocationAsync(StaffMember me, Guid locationId);

    /// <summary>Admins only. Adds, renames, retires or brings back a department.</summary>
    Task<StaffGroup> SaveGroupAsync(StaffMember me, StaffGroup group);
    /// <summary>Admins only. Deletes a department nothing uses; one used by contacts, calls or staff is retired instead. True if deleted.</summary>
    Task<bool> RemoveGroupAsync(StaffMember me, Guid groupId);

    Task<BoardSettings> GetBoardSettingsAsync();
    /// <summary>Admins only. Which lanes are used and shown, and how long closed calls stay on the board.</summary>
    Task<BoardSettings> SaveBoardSettingsAsync(StaffMember me, BoardSettings settings);

    /// <summary>
    /// Callers whose phone number starts with or contains the digits typed (3 or more). A full 10-digit number also
    /// finds a caller outside <paramref name="me"/>'s departments, so a known caller isn't entered twice.
    /// </summary>
    Task<IReadOnlyList<Contact>> FindCallersAsync(StaffMember me, string phoneTyped);
    /// <summary>
    /// Saves a call: links it to the chosen caller (or the one with that phone number), creating a contact for a new
    /// caller, and makes the caller visible to the call's department.
    /// </summary>
    Task<CallView> LogCallAsync(StaffMember me, CallEntry entry);
    /// <summary>Takes back a call just logged by mistake: only by who logged it, within two minutes, before anyone added a note.</summary>
    Task UndoLogCallAsync(StaffMember me, Guid callId);
    Task<IReadOnlyList<CallView>> GetBoardAsync(StaffMember me, CallFilter filter);
    Task<CallView?> GetCallAsync(StaffMember me, Guid callId);
    /// <summary>Moves a call to another status. Closing on follow-up needs a note unless the call already has one.</summary>
    Task<CallView> MoveCallAsync(StaffMember me, Guid callId, CallStatus status, string? note = null);
    Task<CallView> AddCallNoteAsync(StaffMember me, Guid callId, string text);
    /// <summary>Changes who it's for, importance, voicemail and location (department and caller stay).</summary>
    Task<CallView> UpdateCallAsync(StaffMember me, Guid callId, Guid? requestedStaffId, bool highImportance, bool fromVoicemail, Guid? serviceLocationId);
    /// <summary>The caller's calls, newest first.</summary>
    Task<IReadOnlyList<Call>> GetCallsForContactAsync(StaffMember me, Guid contactId);
}

/// <summary>Who is using the app. Desktop: chosen at start while there's no sign-in; later from Microsoft Entra.</summary>
public interface ICurrentStaff
{
    StaffMember Me { get; }
}
