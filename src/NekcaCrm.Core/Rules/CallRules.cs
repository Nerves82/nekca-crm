using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Rules;

public static class CallRules
{
    public static CallLane Lane(CallStatus s) => s switch
    {
        CallStatus.AttentionNeeded => CallLane.AttentionNeeded,
        CallStatus.InProgress => CallLane.InProgress,
        _ => CallLane.Closed,
    };

    /// <summary>The lane a call sits in on this board: with In progress turned off, those calls wait under Attention needed.</summary>
    public static CallLane Lane(CallStatus s, BoardSettings board) =>
        s == CallStatus.InProgress && !board.UseInProgress ? CallLane.AttentionNeeded : Lane(s);

    /// <summary>The status a call gets when dropped on a lane (Closed is handled by the close dialog).</summary>
    public static CallStatus StatusFor(CallLane lane) => lane switch
    {
        CallLane.AttentionNeeded => CallStatus.AttentionNeeded,
        CallLane.InProgress => CallStatus.InProgress,
        _ => CallStatus.ClosedFollowUp,
    };

    /// <summary>What's wrong with board settings an admin wants to save.</summary>
    public static IEnumerable<string> Problems(BoardSettings b)
    {
        if (!Enum.GetValues<CallLane>().Any(b.Shows)) yield return "Show at least one lane.";
        if (b.ClosedDays is < 1 or > 90) yield return "Closed calls can stay on the board for 1 to 90 days.";
    }

    public static string Text(CallStatus s) => s switch
    {
        CallStatus.AttentionNeeded => "Attention needed",
        CallStatus.InProgress => "In progress",
        CallStatus.ClosedFirstContact => "Closed on first contact",
        _ => "Closed on follow-up",
    };

    public static string Text(CallLane l) => l switch
    {
        CallLane.AttentionNeeded => "Attention needed",
        CallLane.InProgress => "In progress",
        _ => "Closed",
    };

    /// <summary>
    /// Who sees a call: admins and front desk see all; others see their departments' calls, calls requested of them,
    /// and calls they answered.
    /// </summary>
    public static bool CanSee(StaffMember me, Call c) =>
        me.IsAdmin || me.SeesAllCalls || me.GroupIds.Contains(c.DepartmentId) || c.RequestedStaffIds.Contains(me.Id) || c.AnsweredBy == me.Id;

    public static IReadOnlyList<string> Problems(CallEntry e, DateTimeOffset now)
    {
        var p = new List<string>();
        if (e.ContactId is null)
        {
            if (Phone.Normalize(e.Phone) is null && !string.IsNullOrWhiteSpace(e.Phone)) p.Add("Phone must be a 10-digit number.");
            if (string.IsNullOrWhiteSpace(e.CallerName)) p.Add("Enter the caller's name.");
        }
        if (e.DepartmentId == Guid.Empty) p.Add("Choose a department.");
        if (e.Reason.Trim().Length == 0) p.Add("Say why they called.");
        if (e.Reason.Trim().Length > 200) p.Add("Keep the reason under 200 characters; put the rest in details.");
        if (e.ReceivedAt > now.AddMinutes(5)) p.Add("The call can't be in the future.");
        if (e.Status == CallStatus.ClosedFollowUp) p.Add("A new call is either closed on first contact or needs attention.");
        return p;
    }

    /// <summary>
    /// Splits a typed caller name: "Riley Testerson" → (Riley, Testerson); "Testerson, Riley" → (Riley, Testerson);
    /// one word → it's the last name.
    /// </summary>
    public static (string First, string Last) SplitName(string typed)
    {
        var t = string.Join(' ', typed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (t.Contains(','))
        {
            var parts = t.Split(',', 2, StringSplitOptions.TrimEntries);
            return (parts[1], parts[0]);
        }
        var i = t.LastIndexOf(' ');
        return i < 0 ? ("", t) : (t[..i], t[(i + 1)..]);
    }

    /// <summary>Cards in every lane: newest call first (by when it came in).</summary>
    public static IEnumerable<CallView> Order(IEnumerable<CallView> calls) => calls.OrderByDescending(v => v.Call.ReceivedAt).ThenByDescending(v => v.Call.Number);

    /// <summary>The board shows this many days of calls at first; "Load older calls" adds this many more each time.</summary>
    public const int HistoryDays = 30;

    /// <summary>Whether a call is inside the board's history window.</summary>
    public static bool InWindow(Call c, DateTimeOffset? since) => since is not { } s || c.ReceivedAt >= s;

    /// <summary>A call asked for me (among others or alone) that isn't closed: the banner counts these.</summary>
    public static bool NeedsMe(Call c, StaffMember me) => !c.IsClosed && c.RequestedStaffIds.Contains(me.Id);

    /// <summary>The board filter the banner opens: my open calls, in every department and location.</summary>
    public static CallFilter NeedsMeFilter => new() { ForMe = true, OpenOnly = true };

    public static bool Matches(CallView v, CallFilter f, StaffMember me, DateTimeOffset now)
    {
        var c = v.Call;
        if (f.ForMe && !c.RequestedStaffIds.Contains(me.Id)) return false;
        if (f.OpenOnly && c.IsClosed) return false;
        if (!InWindow(c, f.Since)) return false;
        if (f.MyDepartments && !me.GroupIds.Contains(c.DepartmentId)) return false;
        if (f.MyLocations && !(c.ServiceLocationId is { } mine && me.LocationIds.Contains(mine))) return false;
        if (f.DepartmentId is { } d && c.DepartmentId != d) return false;
        if (f.ServiceLocationId is { } l && c.ServiceLocationId != l) return false;
        if (c.IsClosed && (c.ClosedAt ?? c.ReceivedAt) < now.AddDays(-f.ClosedDays)) return false;
        if (string.IsNullOrWhiteSpace(f.Search)) return true;
        var q = f.Search.Trim();
        if (int.TryParse(q, out var n) && (c.Number == n || c.ListId == n)) return true;
        if (q.Count(char.IsAsciiDigit) >= 3 && q.All(ch => char.IsAsciiDigit(ch) || "()-. ".Contains(ch)))
        {
            var digits = new string(q.Where(char.IsAsciiDigit).ToArray());
            return v.Caller.Phone?.Contains(digits, StringComparison.Ordinal) ?? false;
        }
        return ContactSearch.Matches(v.Caller, q) || c.Reason.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"just now", "12m", "3h", "Yesterday", "Mon", "Nov 28", "Nov 18, 2025".</summary>
    public static string Age(DateTimeOffset when, DateTimeOffset now)
    {
        var span = now - when;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes}m";
        var days = (DateOnly.FromDateTime(now.DateTime).DayNumber - DateOnly.FromDateTime(when.DateTime).DayNumber);
        if (days == 0) return $"{(int)span.TotalHours}h";
        if (days == 1) return "Yesterday";
        if (days < 7) return when.ToString("ddd");
        return when.Year == now.Year || days < 180 ? when.ToString("MMM d") : when.ToString("MMM d, yyyy");
    }
}
