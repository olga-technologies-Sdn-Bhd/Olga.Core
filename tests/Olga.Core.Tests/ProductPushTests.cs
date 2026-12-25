using Olga.Core.Application;
using Olga.Core.Worker;

namespace Olga.Core.Tests;

public sealed class ProductPushTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_commit_names_the_sender_and_the_event_and_opens_the_request()
    {
        var push = ProductPush.Content("CONNECTION_REQUEST", "CONNECTION_REQUEST", "req_1",
            new(MemberId: "mem_a", MemberName: "Farid", EventId: "evt_1", EventName: "Phase 1 Live Test", RequestId: "req_1"), Now);

        Assert.Equal(("Farid", "Sent you a Commit · Phase 1 Live Test"), (push.Title, push.Body));
        Assert.Equal("connection_request", push.Data["type"]);
        Assert.Equal(("mem_a", "evt_1", "req_1"), (push.Data["member_id"], push.Data["event_id"], push.Data["request_id"]));
    }

    [Fact]
    public void A_request_without_an_event_or_a_name_still_reads_well()
    {
        Assert.Equal(("Farid", "Wants to connect with you"), Text("CONNECTION_REQUEST", new(MemberName: "Farid")));
        Assert.Equal(("Ol-ga", "New connection request"), Text("CONNECTION_REQUEST", new()));
        Assert.Equal(("Ol-ga", "You have an Ol-ga update"), Text("SOMETHING_NEW", new()));
    }

    [Fact]
    public void An_accepted_commit_opens_the_chat_with_that_member()
    {
        var push = ProductPush.Content("CONNECTION_ACCEPTED", "CONNECTION", "con_1",
            new(MemberId: "mem_b", MemberName: "Aisha", EventId: "evt_1", ConversationId: "conv_1"), Now);

        Assert.Equal(("Aisha", "Accepted your Commit · say hi"), (push.Title, push.Body));
        Assert.Equal("conv_1", push.Data["conversation_id"]);
        Assert.Equal(("Aisha", "Accepted your request · say hi"), Text("CONNECTION_ACCEPTED", new(MemberName: "Aisha")));
    }

    [Fact]
    public void Event_pushes_name_the_event_and_say_what_happened()
    {
        var evt = new ProductPushFacts(MemberName: "Sree", EventId: "evt_1", EventName: "Founders Night", VenueName: "Grand Hyatt", StartsAt: Now.AddMinutes(30));

        Assert.Equal(("Founders Night", "Starts in 30 min · Grand Hyatt"), Text(ProductPush.EventReminder, evt));
        Assert.Equal(("Founders Night", "Happening now · Grand Hyatt"), Text(ProductPush.EventStarted, evt));
        Assert.Equal(("Founders Night", "This event was cancelled"), Text("EVENT_CANCELLED", evt));
        Assert.Equal(("Founders Night", "Time or place changed · tap for details"), Text("EVENT_DETAILS_CHANGED", evt));
        Assert.Equal(("Founders Night", "Sree invited you"), Text("HOSTED_EVENT_INVITATION", evt));
        Assert.Equal("evt_1", ProductPush.Content("EVENT_CANCELLED", "EVENT", "evt_1", evt, Now).Data["event_id"]);
    }

    [Fact]
    public void A_late_reminder_counts_the_minutes_left()
    {
        Assert.Equal("Starts in 12 min", Text(ProductPush.EventReminder, new(StartsAt: Now.AddMinutes(11.5))).Body);
        Assert.Equal("Starting now", Text(ProductPush.EventReminder, new(StartsAt: Now.AddSeconds(30))).Body);
    }

    [Fact]
    public void Each_push_goes_to_its_android_channel_and_stacks_by_chat_or_event()
    {
        Assert.Equal(("messages", "chat:c1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "chat_message", ["conversation_id"] = "c1" }));
        Assert.Equal(("commit_alerts", "connection_request:r1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "connection_request", ["request_id"] = "r1" }));
        Assert.Equal(("events", "event:e1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "event_reminder", ["event_id"] = "e1" }));
        Assert.Equal(("events", "event:e1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "hosted_event_invitation", ["resource_id"] = "e1" }));
        Assert.Equal(("golive_alerts", "live:e1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "match", ["event_id"] = "e1" }));
        Assert.Equal(("commit_alerts", "chat:c1"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "meeting_time", ["conversation_id"] = "c1" }));
        Assert.Equal(("general", "sci_goal_milestone"), NotificationHubPushSender.Grouping(new Dictionary<string, string> { ["type"] = "sci_goal_milestone" }));
    }

    [Fact]
    public void Go_live_counts_only_new_people_and_says_here_at_an_event()
    {
        Assert.Equal(("Phase 1 Live Test", "3 new people fit what you’re looking for · here now"),
            Text(ProductPush.Match, new(EventId: "evt_1", EventName: "Phase 1 Live Test", Count: 3)));
        Assert.Equal(("Go Live", "Someone new fits what you’re looking for"), Text(ProductPush.Match, new(Count: 1)));
    }

    [Fact]
    public void An_accepted_commit_says_when_to_meet()
    {
        Assert.Equal("Accepted your Commit · meet in 10 min", Text("CONNECTION_ACCEPTED", new(MemberName: "Priya", EventId: "evt_1", PlanWhen: "IN_10_MIN")).Body);
        Assert.Equal("Accepted your Commit · meet now", Text("CONNECTION_ACCEPTED", new(MemberName: "Priya", EventId: "evt_1", PlanWhen: "NOW")).Body);
    }

    [Fact]
    public void Meeting_pushes_use_the_first_name_and_count_the_others()
    {
        Assert.Equal(("Time to meet Priya", "Open your chat to find each other"), Text(ProductPush.MeetingTime, new(MemberName: "Priya Nair")));
        Assert.Equal("Did you meet Farid yesterday?", Text(ProductPush.MeetingConfirm, new(MemberName: "Farid Ismail", Count: 1)).Title);
        Assert.Equal("Did you meet Farid and 2 others yesterday?", Text(ProductPush.MeetingConfirm, new(MemberName: "Farid Ismail", Count: 3)).Title);
    }

    [Theory]
    [InlineData("connection.accepted", "ConnectionAccepted.v1")]
    [InlineData("ConnectionAccepted.v1", "ConnectionAccepted.v1")]
    [InlineData("CommitAccepted.v1", "CommitAccepted.v1")]
    public void Notification_projection_recognizes_postgres_acceptance(string emitted, string expected) =>
        Assert.Equal(expected, ProductNotificationOutboxEventPublisher.NotificationEventType(emitted));

    [Fact]
    public void Go_live_acceptance_opens_meeting_updates_without_yesterday_wording()
    {
        var push = ProductPush.Content(ProductPush.MeetingConfirm, "CONNECTION", "con_1",
            new(MemberName: "Farid Ismail", RequestId: "req_1"), Now);
        Assert.Equal("Connected with Farid via Go Live", push.Title);
        Assert.Contains("private note", push.Body);
        Assert.Equal("meeting_confirm", push.Data["type"]);
        Assert.Equal(("commit_alerts", "meeting_now:con_1"), NotificationHubPushSender.Grouping(push.Data));
        var morning = ProductPush.Content(ProductPush.MeetingConfirm, "CONNECTION_REQUEST", "req_1", new(Count: 1), Now);
        Assert.Equal(("commit_alerts", "meeting_confirm"), NotificationHubPushSender.Grouping(morning.Data));
        Assert.Equal("req_1", push.Data["request_id"]);
    }

    [Fact]
    public void Yesterday_is_the_malaysian_day_before()
    {
        var (from, to) = Olga.Core.Worker.PushSql.Yesterday(new DateTimeOffset(2026, 12, 19, 1, 30, 0, TimeSpan.Zero)); // 09:30 MYT
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(8)), from);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.FromHours(8)), to);
    }

    private static (string Title, string Body) Text(string purpose, ProductPushFacts facts)
    {
        var push = ProductPush.Content(purpose, "RESOURCE", "res_1", facts, Now);
        return (push.Title, push.Body);
    }
}
