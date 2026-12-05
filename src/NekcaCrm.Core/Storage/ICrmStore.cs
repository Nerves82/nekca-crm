using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Storage;

/// <summary>A store that knows who is signed in (the Microsoft List trial), instead of the preview's "Using as" picker.</summary>
/// <summary>
/// A call log on a Microsoft List, wrapped one to one: the board's lanes are the List's own Call Status choices, in the
/// List's order and with its wording, and a call's status is set to exactly one of them.
/// </summary>
public interface IListStatuses
{
    /// <summary>The List's Call Status choices; empty if the column has no choices (then the board uses its own lanes).</summary>
    Task<IReadOnlyList<string>> GetStatusChoicesAsync();
    /// <summary>Sets the call's Call Status to <paramref name="status"/> (one of the choices), adding a follow-up note if given.</summary>
    Task<CallView> SetStatusAsync(StaffMember me, Guid callId, string status, string? note = null);
    /// <summary>True when the List's "Staff Caller Requested" column takes only one person (multiple selections turned off).</summary>
    Task<bool> OnePersonPerCallAsync();
}

public interface ISignedInStore
{
    /// <summary>The signed-in person, or null when signing in or connecting failed (see <see cref="Problem"/>).</summary>
    Task<StaffMember?> GetSignedInAsync();
    /// <summary>Why the store can't reach its data right now, in words staff can act on; null when all is well.</summary>
    string? Problem { get; }
    /// <summary>Where the calls come from, e.g. "Microsoft List: Phone Log TEST".</summary>
    string Source { get; }
    /// <summary>When the calls were last read from their source; null if never.</summary>
    DateTimeOffset? LastSynced { get; }
    /// <summary>True while the calls are being read from their source.</summary>
    bool Syncing { get; }
    /// <summary>The last month is showing; older calls are still being read in the background.</summary>
    bool LoadingHistory { get; }
    /// <summary>Reads the calls (and the source's choices and people) again now.</summary>
    Task RefreshAsync();
}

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

    /// <summary>Contacts <paramref name="me"/> can see that match the search, optionally only those in a contact group.</summary>
    Task<IReadOnlyList<Contact>> SearchContactsAsync(StaffMember me, string? query, Guid? contactGroupId = null);
    /// <summary>Null when it doesn't exist or <paramref name="me"/> may not see it.</summary>
    Task<Contact?> GetContactAsync(StaffMember me, Guid id);
    /// <summary>Adds or updates; returns the stored copy.</summary>
    Task<Contact> SaveContactAsync(StaffMember me, Contact contact);
    /// <summary>
    /// Saved contacts that may be the same as <paramref name="draft"/> (same phone number or same last name), likely
    /// ones first: asked before a caller is saved, so nobody is entered twice.
    /// </summary>
    Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(StaffMember me, Contact draft);
    /// <summary>
    /// False when contacts are kept in the shared contacts table, which never holds SSNs or dates of birth (Fuel Intake
    /// keeps those): the contact screens then don't ask for them.
    /// </summary>
    bool ContactsHoldPrivateDetails => true;
    /// <summary>True when contacts are in the shared client table, so a client's Fuel Intake application can be started or opened.</summary>
    bool HasProgramApplications => false;
    /// <summary>The contact's program applications (Fuel Intake), most recent first; none without the shared client table.</summary>
    Task<IReadOnlyList<Contacts.ProgramApplication>> GetApplicationsAsync(StaffMember me, Guid contactId) =>
        Task.FromResult<IReadOnlyList<Contacts.ProgramApplication>>([]);

    Task<IReadOnlyList<Activity>> GetTimelineAsync(StaffMember me, Guid contactId);
    Task<Activity> LogActivityAsync(StaffMember me, Activity activity);

    Task<IReadOnlyList<FollowUp>> GetFollowUpsAsync(StaffMember me, Guid contactId);
    /// <summary>Open follow-ups assigned to <paramref name="me"/>, with their contacts.</summary>
    Task<IReadOnlyList<(FollowUp FollowUp, Contact Contact)>> GetMyFollowUpsAsync(StaffMember me);
    Task<FollowUp> AddFollowUpAsync(StaffMember me, FollowUp followUp);
    Task<FollowUp> CompleteFollowUpAsync(StaffMember me, Guid followUpId);

    // --- contact groups (lists anyone can make; they never change who sees a contact) ---

    /// <summary>All groups, by name, each with the number of its contacts <paramref name="me"/> can see.</summary>
    Task<IReadOnlyList<ContactGroupView>> GetContactGroupsAsync(StaffMember me);
    /// <summary>Anyone can create a group. Names are unique (ignoring case).</summary>
    Task<ContactGroup> CreateContactGroupAsync(StaffMember me, string name);
    /// <summary>The person who made the group, or an admin.</summary>
    Task<ContactGroup> RenameContactGroupAsync(StaffMember me, Guid groupId, string name);
    /// <summary>The person who made the group, or an admin. Contacts stay; only the list goes.</summary>
    Task DeleteContactGroupAsync(StaffMember me, Guid groupId);
    /// <summary>Ids of the groups a contact <paramref name="me"/> can see is in.</summary>
    Task<IReadOnlySet<Guid>> GetContactGroupIdsAsync(StaffMember me, Guid contactId);
    /// <summary>Adds contacts <paramref name="me"/> can see to a group; ones already in it are skipped. Returns how many were added.</summary>
    Task<int> AddToContactGroupAsync(StaffMember me, Guid groupId, IEnumerable<Guid> contactIds);
    Task RemoveFromContactGroupAsync(StaffMember me, Guid groupId, Guid contactId);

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
    Task<CallView> UpdateCallAsync(StaffMember me, Guid callId, IReadOnlyList<Guid> requestedStaffIds, bool highImportance, bool fromVoicemail, Guid? serviceLocationId);
    /// <summary>Makes, changes (null clears) the appointment on a call.</summary>
    Task<CallView> SetAppointmentAsync(StaffMember me, Guid callId, Appointment? appointment);
    /// <summary>Sets, moves or (null) clears my own reminder on a call.</summary>
    Task<CallView> SetReminderAsync(StaffMember me, Guid callId, Reminder? reminder);
    /// <summary>Links the call to a saved contact (its caller), or unlinks it (null).</summary>
    Task<CallView> LinkCallerAsync(StaffMember me, Guid callId, Guid? contactId);
    /// <summary>The caller's calls, newest first.</summary>
    Task<IReadOnlyList<Call>> GetCallsForContactAsync(StaffMember me, Guid contactId);
}

/// <summary>A store that can hold a copy of a contact kept elsewhere, so the contact's timeline and follow-ups can be kept with it.</summary>
public interface IContactCache
{
    void Remember(Contact contact);
}

/// <summary>Who is using the app. Desktop: chosen at start while there's no sign-in; later from Microsoft Entra.</summary>
public interface ICurrentStaff
{
    StaffMember Me { get; }
}
