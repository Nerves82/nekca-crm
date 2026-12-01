using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Rules;

public static class ActivityRules
{
    public static IReadOnlyList<string> Problems(Activity a, DateTimeOffset now)
    {
        var p = new List<string>();
        if (a.Summary.Trim().Length == 0) p.Add("Add a one-line summary.");
        if (a.Summary.Trim().Length > 200) p.Add("Keep the summary under 200 characters; put the rest in details.");
        if (a.OccurredAt > now.AddMinutes(5)) p.Add("It can't have happened in the future.");
        if (a.Direction == Direction.None && a.Type is ActivityType.PhoneCall or ActivityType.Email)
            p.Add("Say whether the contact reached us or we reached them.");
        return p;
    }

    /// <summary>The contact's history, newest first (ties: most recently logged first).</summary>
    public static IReadOnlyList<Activity> Timeline(IEnumerable<Activity> activities, Guid contactId) =>
        activities.Where(a => a.ContactId == contactId)
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.LoggedAt).ToList();

    public static string Label(ActivityType type, Direction direction) => (type, direction) switch
    {
        (ActivityType.PhoneCall, Direction.Inbound) => "Call from contact",
        (ActivityType.PhoneCall, Direction.Outbound) => "Call to contact",
        (ActivityType.PhoneCall, _) => "Phone call",
        (ActivityType.Email, Direction.Inbound) => "Email from contact",
        (ActivityType.Email, Direction.Outbound) => "Email to contact",
        (ActivityType.Email, _) => "Email",
        (ActivityType.Meeting, _) => "Meeting",
        (ActivityType.OfficeVisit, _) => "Office visit",
        (ActivityType.HomeVisit, _) => "Home visit",
        _ => "Note",
    };
}

public static class FollowUpRules
{
    public static FollowUpStatus Status(FollowUp f, DateOnly today) =>
        f.IsDone ? FollowUpStatus.Done
        : f.Due < today ? FollowUpStatus.Overdue
        : f.Due == today ? FollowUpStatus.DueToday
        : FollowUpStatus.Upcoming;

    public static IReadOnlyList<string> Problems(FollowUp f, DateOnly today)
    {
        var p = new List<string>();
        if (f.Note.Trim().Length == 0) p.Add("Say what needs doing.");
        if (f.AssignedTo == Guid.Empty) p.Add("Choose who will do it.");
        if (!f.IsDone && f.Due < today) p.Add("The due date is in the past.");
        return p;
    }

    /// <summary>Open follow-ups for one person: overdue first (oldest first), then today, then upcoming.</summary>
    public static IReadOnlyList<FollowUp> OpenFor(IEnumerable<FollowUp> all, Guid staffId) =>
        all.Where(f => f.AssignedTo == staffId && !f.IsDone).OrderBy(f => f.Due).ThenBy(f => f.CreatedAt).ToList();
}
