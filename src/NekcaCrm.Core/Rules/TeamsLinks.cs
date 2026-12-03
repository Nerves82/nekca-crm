using System.Globalization;
using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Rules;

/// <summary>Teams deep links: the app hands msteams: links to Windows, which opens Teams with them filled in.</summary>
public static class TeamsLinks
{
    /// <summary>
    /// A new Teams meeting filled in from an appointment: subject, start and end (sent as UTC), the attendees' emails and
    /// the details as the meeting's text. Nothing is created until the person presses Save/Send in Teams.
    /// </summary>
    public static string NewMeeting(Appointment a, string subject, string content, IEnumerable<string> attendeeEmails, TimeZoneInfo zone)
    {
        static string Utc(DateTime local, TimeZoneInfo z) =>
            TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), z).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var q = new List<string>
        {
            "subject=" + Uri.EscapeDataString(subject),
            "startTime=" + Uri.EscapeDataString(Utc(a.Start, zone)),
            "endTime=" + Uri.EscapeDataString(Utc(a.End, zone)),
        };
        var emails = attendeeEmails.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (emails.Count > 0) q.Add("attendees=" + string.Join(",", emails.Select(Uri.EscapeDataString)));
        if (!string.IsNullOrWhiteSpace(content)) q.Add("content=" + Uri.EscapeDataString(content));
        return "msteams:/l/meeting/new?" + string.Join("&", q);
    }
}
