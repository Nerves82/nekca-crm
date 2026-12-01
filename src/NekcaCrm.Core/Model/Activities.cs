namespace NekcaCrm.Core.Model;

public enum ActivityType { PhoneCall, Email, Meeting, OfficeVisit, HomeVisit, Note }

public enum Direction { None, Inbound, Outbound }

/// <summary>One thing that happened with a contact: a call, an email, a visit. The timeline lists them newest first.</summary>
public sealed record Activity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ContactId { get; init; }
    public ActivityType Type { get; init; } = ActivityType.PhoneCall;
    /// <summary>Calls and emails: who started it. Inbound = the contact reached NEKCA.</summary>
    public Direction Direction { get; init; }
    /// <summary>When it happened (staff can log a call after the fact).</summary>
    public DateTimeOffset OccurredAt { get; init; }
    /// <summary>When it was logged, and by whom.</summary>
    public DateTimeOffset LoggedAt { get; init; }
    public Guid LoggedBy { get; init; }
    /// <summary>One line, e.g. "Asked about fuel delivery date".</summary>
    public string Summary { get; init; } = "";
    public string? Details { get; init; }
    /// <summary>E.g. "Left voicemail", "Resolved".</summary>
    public string? Outcome { get; init; }
}

/// <summary>A reminder to do something for a contact by a date, assigned to one staff member.</summary>
public sealed record FollowUp
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ContactId { get; init; }
    public Guid AssignedTo { get; init; }
    public DateOnly Due { get; init; }
    public string Note { get; init; } = "";
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public Guid? CompletedBy { get; init; }
    public bool IsDone => CompletedAt is not null;
}

public enum FollowUpStatus { Overdue, DueToday, Upcoming, Done }
