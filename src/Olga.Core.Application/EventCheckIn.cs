using System.Globalization;
using System.Text;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

// Self check-in rules and the partner report CSV. The database has no NO_SHOW status, so attendance is worked out here.
public static class EventCheckIn
{
    // Doors usually open before the start; check-in stays open until the event ends.
    public static readonly TimeSpan OpensBeforeStart = TimeSpan.FromHours(2);
    public static readonly TimeSpan DeferredTicketLifetime = TimeSpan.FromHours(24);

    public static DateTimeOffset OpensAt(EventRecord evt) => evt.StartsAt - OpensBeforeStart;

    public static string QrPayload(string eventId, string token) =>
        $"olga://check-in?event_id={Uri.EscapeDataString(eventId)}&token={Uri.EscapeDataString(token)}";

    // REGISTERED, CHECKED_IN, or NO_SHOW once the event has ended without a check-in.
    public static string Attendance(EventRecord evt, EventRegistration row, DateTimeOffset now) =>
        row.Status == "CHECKED_IN" ? "CHECKED_IN" : row.Status == "REGISTERED" && evt.EndsAt <= now ? "NO_SHOW" : row.Status;

    public static string ToCsv(AdminEventReportResponse report)
    {
        var csv = new StringBuilder();
        csv.Append("member_id,display_name,headline,attendance,registered_at,checked_in_at,commits_sent,commits_received,connections_made,matches\r\n");
        foreach (var x in report.Attendees)
        {
            csv.AppendJoin(',', new[]
            {
                Cell(x.MemberId), Cell(x.DisplayName), Cell(x.Headline), Cell(x.Attendance), Cell(Time(x.RegisteredAt)), Cell(Time(x.CheckedInAt)),
                Number(x.CommitsSent), Number(x.CommitsReceived), Number(x.ConnectionsMade), x.Matches is { } m ? Number(m) : "",
            });
            csv.Append("\r\n");
        }
        return csv.ToString();
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string? Time(DateTimeOffset? value) => value?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // Quoted, and a leading formula character is neutralised so a spreadsheet never runs a member's text.
    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n', '\'']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
