namespace NekcaCrm.Core.Model;

/// <summary>
/// The Lists call log's three statuses plus In progress (someone has picked the call up). The board shows one lane
/// for each open status and one Closed lane for both closed ones.
/// </summary>
public enum CallStatus { AttentionNeeded, InProgress, ClosedFirstContact, ClosedFollowUp }

public enum CallLane { AttentionNeeded, InProgress, Closed }

/// <summary>Admin choices for the call board: which lanes are used and shown, and how long closed calls stay.</summary>
public sealed record BoardSettings
{
    /// <summary>When off, nobody can put a call "In progress"; calls already in progress show under Attention needed.</summary>
    public bool UseInProgress { get; init; } = true;
    public bool ShowAttentionNeeded { get; init; } = true;
    public bool ShowInProgress { get; init; } = true;
    public bool ShowClosed { get; init; } = true;
    /// <summary>Days a closed call stays on the board (1 to 90).</summary>
    public int ClosedDays { get; init; } = 7;

    /// <summary>Whether the board draws this lane.</summary>
    public bool Shows(CallLane lane) => lane switch
    {
        CallLane.AttentionNeeded => ShowAttentionNeeded,
        CallLane.InProgress => UseInProgress && ShowInProgress,
        _ => ShowClosed,
    };
}

/// <summary>Where the caller is served (North, South, IP/Canaan…). Admins edit the list; retired ones stay on old calls.</summary>
public sealed record ServiceLocation(Guid Id, string Name, bool Retired = false);

/// <summary>A follow-up note on a call: what was done, by whom, when.</summary>
public sealed record CallNote(Guid Id, Guid By, DateTimeOffset At, string Text);

/// <summary>
/// One phone call to NEKCA, replacing a row of the Microsoft Lists call log. The caller is a <see cref="Contact"/>, so
/// the call also shows on the caller's timeline.
/// </summary>
public sealed record Call
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Call number people quote ("call 1042"), given by the store.</summary>
    public int Number { get; init; }
    /// <summary>The row's Call ID in the old List, for imported calls.</summary>
    public int? ListId { get; init; }
    public Guid ContactId { get; init; }
    /// <summary>The department (staff group) the call is for.</summary>
    public Guid DepartmentId { get; init; }
    public Guid AnsweredBy { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    /// <summary>One line: why they called.</summary>
    public string Reason { get; init; } = "";
    public string? Details { get; init; }
    /// <summary>The staff members the caller asked for (any number); they get the alert.</summary>
    public IReadOnlyList<Guid> RequestedStaffIds { get; init; } = [];
    /// <summary>The first person asked for (older code and data had one).</summary>
    public Guid? RequestedStaffId
    {
        get => RequestedStaffIds.Count > 0 ? RequestedStaffIds[0] : null;
        init => RequestedStaffIds = value is { } v ? [v] : [];
    }
    public CallStatus Status { get; init; } = CallStatus.ClosedFirstContact;
    /// <summary>On a Microsoft List: the row's Call Status exactly as the List has it (the board's lane). Null otherwise.</summary>
    public string? StatusLabel { get; init; }
    public Guid? ServiceLocationId { get; init; }
    public bool HighImportance { get; init; }
    public bool FromVoicemail { get; init; }
    public IReadOnlyList<CallNote> Notes { get; init; } = [];
    public DateTimeOffset LoggedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public Guid? ClosedBy { get; init; }

    /// <summary>An appointment made from this call, if any.</summary>
    public Appointment? Appointment { get; init; }

    /// <summary>Reminders people set for themselves on this call (one each).</summary>
    public IReadOnlyList<Reminder> Reminders { get; init; } = [];

    public bool IsClosed => Status is CallStatus.ClosedFirstContact or CallStatus.ClosedFollowUp;
}

/// <summary>What the person answering types on the "Log a call" screen.</summary>
public sealed record CallEntry
{
    /// <summary>The caller picked from the phone lookup, or null for a new caller.</summary>
    public Guid? ContactId { get; init; }
    public string Phone { get; init; } = "";
    /// <summary>"First Last" as typed, for a new caller.</summary>
    public string CallerName { get; init; } = "";
    public string Town { get; init; } = "";
    public Guid DepartmentId { get; init; }
    public string Reason { get; init; } = "";
    public string? Details { get; init; }
    /// <summary>The staff members the caller asked for (any number).</summary>
    public IReadOnlyList<Guid> RequestedStaffIds { get; init; } = [];
    public Guid? RequestedStaffId
    {
        get => RequestedStaffIds.Count > 0 ? RequestedStaffIds[0] : null;
        init => RequestedStaffIds = value is { } v ? [v] : [];
    }
    public CallStatus Status { get; init; } = CallStatus.ClosedFirstContact;
    /// <summary>On a Microsoft List: one of the List's Call Status choices, used instead of <see cref="Status"/>.</summary>
    public string? StatusLabel { get; init; }
    public Guid? ServiceLocationId { get; init; }
    public bool HighImportance { get; init; }
    public bool FromVoicemail { get; init; }
    /// <summary>When the call came in; null = now. Set for a voicemail or a late entry.</summary>
    public DateTimeOffset? ReceivedAt { get; init; }
}

/// <summary>Which calls the board shows.</summary>
public sealed record CallFilter
{
    /// <summary>Only calls whose requested staff member is me.</summary>
    public bool ForMe { get; init; }
    /// <summary>Hide closed calls (the "needs your attention" banner's view).</summary>
    public bool OpenOnly { get; init; }
    /// <summary>Only calls for my departments (otherwise every call I may see).</summary>
    public bool MyDepartments { get; init; }
    /// <summary>Only calls at my service locations (calls with no location are hidden too).</summary>
    public bool MyLocations { get; init; }
    /// <summary>Only open calls I've set a reminder on (they show whatever their age).</summary>
    public bool MyReminders { get; init; }
    public Guid? DepartmentId { get; init; }
    public Guid? ServiceLocationId { get; init; }
    /// <summary>Phone digits, caller name, reason or call number.</summary>
    public string? Search { get; init; }
    /// <summary>Only calls received at or after this (the board's history window); null for all.</summary>
    public DateTimeOffset? Since { get; init; }
    /// <summary>Closed calls stay on the board this many days.</summary>
    public int ClosedDays { get; init; } = 7;
}

/// <summary>A call with its caller, as the board and the details panel show it.</summary>
/// <param name="CallerSaved">False when the caller is only a name and number on the call (a Microsoft List row), not a saved contact.</param>
public sealed record CallView(Call Call, Contact Caller, bool CallerSaved = true);
