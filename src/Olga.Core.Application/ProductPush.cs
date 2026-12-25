namespace Olga.Core.Application;

// What a product push (not chat) says, from the notification's purpose and what it is about.
// MemberName is the other person: the Commit sender, the member who accepted, or the host who invited.
public sealed record ProductPushFacts(
    string? MemberId = null,
    string? MemberName = null,
    string? EventId = null,
    string? EventName = null,
    string? VenueName = null,
    DateTimeOffset? StartsAt = null,
    string? RequestId = null,
    string? ConversationId = null,
    // How many: new Go Live matches, or meetings to confirm.
    int? Count = null,
    // The Commit's agreed time (CommitPlans: NOW, IN_10_MIN, NEXT_BREAK, AFTER_SESSION).
    string? PlanWhen = null);

public static class ProductPush
{
    public const string EventReminder = "EVENT_REMINDER";
    public const string EventStarted = "EVENT_STARTED";
    public const string Match = "MATCH";
    public const string MeetingTime = "MEETING_TIME";
    public const string MeetingConfirm = "MEETING_CONFIRM";

    // Go Live pushes only count people at or above this final score (the app's default 70%+).
    public const decimal MatchPushMinScore = 0.7m;
    // A Commit agreed for "in 10 minutes" gets a "time to meet" push this long after Accept.
    public static readonly TimeSpan MeetingDelay = TimeSpan.FromMinutes(10);
    // "Did you meet…?" goes out the morning after, from this local hour (Malaysia, UTC+8, no DST).
    public static readonly TimeSpan LocalOffset = TimeSpan.FromHours(8);
    public const int MorningHour = 9;

    // Event pushes sent beside their in-app notice, once the PUSH policy for the purpose exists.
    public static readonly IReadOnlyList<string> EventChangePurposes = ["HOSTED_EVENT_INVITATION", "EVENT_CANCELLED", "EVENT_DETAILS_CHANGED"];

    // Registered members hear about an event this long before it starts...
    public static readonly TimeSpan ReminderLead = TimeSpan.FromMinutes(30);
    // ...but not when they registered so late that "starting now" is next.
    public static readonly TimeSpan ReminderCutoff = TimeSpan.FromMinutes(5);
    // "Happening now" goes out for this long after the start.
    public static readonly TimeSpan StartedWindow = TimeSpan.FromMinutes(15);

    private const string Brand = "Ol-ga";

    public static PushContent Content(string purpose, string resourceType, string resourceId, ProductPushFacts facts, DateTimeOffset now)
    {
        var name = Clean(facts.MemberName);
        var eventName = Clean(facts.EventName);
        var commit = facts.EventId is not null;
        var (title, body) = purpose switch
        {
            "CONNECTION_REQUEST" when commit => (name ?? Brand, name is null ? $"New Commit · {eventName ?? "your event"}" : $"Sent you a Commit · {eventName ?? "your event"}"),
            "CONNECTION_REQUEST" => (name ?? Brand, name is null ? "New connection request" : "Wants to connect with you"),
            "CONNECTION_ACCEPTED" => (name ?? Brand, (commit ? "Accepted your Commit" : "Accepted your request") + " · " + MeetWhen(facts.PlanWhen)),
            Match => (eventName ?? "Go Live", NewMatches(facts.Count ?? 1, eventName is not null)),
            MeetingTime => (name is null ? "Time to meet" : $"Time to meet {First(name)}", "Open your chat to find each other"),
            MeetingConfirm when resourceType == "CONNECTION" =>
                (name is null ? "Connected via Go Live" : $"Connected with {First(name)} via Go Live", "Did you meet? Respond and add a private note."),
            MeetingConfirm => (ConfirmTitle(name, facts.Count ?? 1), "Respond and add a private note."),
            "INTRODUCTION_REQUEST" => (Brand, "New introduction to confirm"),
            "HOSTED_EVENT_INVITATION" => (eventName ?? Brand, name is null ? "You're invited" : $"{name} invited you"),
            "EVENT_CANCELLED" => (eventName ?? Brand, "This event was cancelled"),
            "EVENT_DETAILS_CHANGED" => (eventName ?? Brand, "Time or place changed · tap for details"),
            EventReminder => (eventName ?? Brand, WithVenue(StartsIn(facts.StartsAt, now), facts.VenueName)),
            EventStarted => (eventName ?? Brand, WithVenue("Happening now", facts.VenueName)),
            "INTENT_MISSING" => ("Complete your networking intent", "Add what you offer and who you want to meet to start matching."),
            "INTENT_REVIEW" => ("Review your networking intent", "Are you still looking for the same opportunities?"),
            "SCI_GOAL_MILESTONE" => (Brand, "You reached a Social Capital Index milestone"),
            "SCI_HIGH_MATCH" => (Brand, "A relevant contact is ready"),
            _ => (Brand, "You have an Ol-ga update")
        };
        var data = new Dictionary<string, string>
        {
            ["type"] = purpose.ToLowerInvariant(),
            ["resource_type"] = resourceType,
            ["resource_id"] = resourceId
        };
        AddIf(data, "member_id", facts.MemberId);
        AddIf(data, "event_id", facts.EventId);
        AddIf(data, "request_id", facts.RequestId);
        AddIf(data, "conversation_id", facts.ConversationId);
        return new(title, body, data);
    }

    private static string MeetWhen(string? when) => when switch
    {
        "NOW" => "meet now",
        "IN_10_MIN" => "meet in 10 min",
        "NEXT_BREAK" => "meet at the next break",
        "AFTER_SESSION" => "meet after this session",
        _ => "say hi"
    };

    private static string NewMatches(int count, bool atEvent) =>
        (count <= 1 ? "Someone new fits what you’re looking for" : $"{count} new people fit what you’re looking for") + (atEvent ? " · here now" : "");

    private static string ConfirmTitle(string? name, int count)
    {
        var who = name is null ? "your Commit" : First(name);
        var others = count - 1;
        return others <= 0 ? $"Did you meet {who} yesterday?" : $"Did you meet {who} and {others} {(others == 1 ? "other" : "others")} yesterday?";
    }

    private static string First(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

    private static string StartsIn(DateTimeOffset? startsAt, DateTimeOffset now)
    {
        if (startsAt is null) return "Starting soon";
        var minutes = (int)Math.Ceiling((startsAt.Value - now).TotalMinutes);
        return minutes <= 1 ? "Starting now" : $"Starts in {minutes} min";
    }

    private static string WithVenue(string text, string? venue) => Clean(venue) is { } v ? $"{text} · {v}" : text;
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static void AddIf(Dictionary<string, string> data, string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) data[key] = value; }
}
