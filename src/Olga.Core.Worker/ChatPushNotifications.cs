using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Azure.NotificationHubs;
using Microsoft.Azure.NotificationHubs.Messaging;
using Microsoft.Extensions.Logging;
using Olga.Core.Application;

namespace Olga.Core.Worker;

// Push is off unless both Notification Hubs settings and the identity protection key (to decrypt tokens) are set.
public sealed class PushOptions
{
    public const string SectionName = "Push";
    public string? NotificationHubConnectionString { get; init; }
    public string? NotificationHubName { get; init; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(NotificationHubConnectionString) && !string.IsNullOrWhiteSpace(NotificationHubName);
}

public sealed record PushWork(string OutboxEventId, string EventType, string PayloadJson);

// Hands events from the outbox publish to the push worker without waiting for any push to be sent.
// Bounded: under a backlog new pushes are dropped rather than slowing the outbox.
public sealed class PushNotificationQueue
{
    private readonly Channel<PushWork> channel = Channel.CreateBounded<PushWork>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryEnqueue(PushWork work) => channel.Writer.TryWrite(work);
    public IAsyncEnumerable<PushWork> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

// Publishes as before, then queues the events that can raise a push. The push never fails or delays the publish.
public sealed class PushOutboxEventPublisher(IOutboxEventPublisher inner, PushNotificationQueue queue, ILogger<PushOutboxEventPublisher> logger) : IOutboxEventPublisher
{
    public async Task PublishAsync(ClaimedOutboxEvent outboxEvent, CancellationToken cancellationToken)
    {
        await inner.PublishAsync(outboxEvent, cancellationToken);
        if (ChatPushDispatcher.Handles(outboxEvent.EventType) && !queue.TryEnqueue(new(outboxEvent.OutboxEventId, outboxEvent.EventType, outboxEvent.PayloadJson)))
            logger.LogWarning("Push queue full; no push for outbox event {OutboxEventId}", outboxEvent.OutboxEventId);
    }
}

public sealed class PushNotificationWorker(PushNotificationQueue queue, IServiceScopeFactory scopes, ILogger<PushNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ChatPushDispatcher>().DispatchAsync(work, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Push for outbox event {OutboxEventId} of type {EventType} failed", work.OutboxEventId, work.EventType);
            }
        }
    }
}

// Turns outbox events into pushes. Logs IDs only: never message text, names or tokens.
public sealed class ChatPushDispatcher(IChatPushStore store, IPushSender sender, IIdentityProtector identityProtector, TimeProvider time, ILogger<ChatPushDispatcher> logger)
{
    public static bool Handles(string eventType) => eventType is "MessageCreated.v1";
    // Next on the same path: CommitReceived (push to the Commit's recipient) and CommitAccepted (push to its sender).

    public Task DispatchAsync(PushWork work, CancellationToken ct) => work.EventType switch
    {
        "MessageCreated.v1" => MessageCreatedAsync(work.PayloadJson, ct),
        _ => Task.CompletedTask
    };

    private async Task MessageCreatedAsync(string payloadJson, CancellationToken ct)
    {
        using var payload = JsonDocument.Parse(payloadJson);
        if (Text(payload, "message_id") is not { } messageId || Text(payload, "conversation_id") is not { } conversationId || Text(payload, "recipient_member_id") is not { } recipientId) return;
        if (await store.GetMessageFactsAsync(messageId, recipientId, ct) is not { } facts) return;
        if (ChatPush.Plan(conversationId, facts, time.GetUtcNow()) is not { } content) return;
        content = content with { Data = new Dictionary<string, string>(content.Data) { ["message_id"] = messageId } };
        foreach (var target in facts.Targets) await SendAsync(target, content, messageId, recipientId, ct);
    }

    private async Task SendAsync(PushTarget target, PushContent content, string messageId, string recipientId, CancellationToken ct)
    {
        string token;
        try { token = identityProtector.Unprotect(target.DeviceId, target.Provider, target.TokenCiphertext); }
        catch (CryptographicException)
        {
            logger.LogWarning("Push token {PushTokenId} could not be decrypted; skipped", target.PushTokenId);
            return;
        }
        // Commit before contacting the provider. A retry after an ambiguous provider result must not alert again.
        if (!await store.TryClaimDeliveryAsync(messageId, recipientId, target.DeviceId, ct)) return;
        var result = await sender.SendAsync(target.Provider, token, content, ct);
        if (result == PushResult.Failed) logger.LogWarning("Push for message {MessageId} to token {PushTokenId} failed", messageId, target.PushTokenId);
        else await store.RecordResultAsync(target.PushTokenId, result == PushResult.Delivered, ct);
    }

    private static string? Text(JsonDocument payload, string name) =>
        payload.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
}

// Direct sends to one device token through Azure Notification Hubs (FCM v1 and APNs).
// The hub rejects a malformed token at once; tokens the provider later reports expired are not seen here.
public sealed class NotificationHubPushSender(INotificationHubClient hub, ILogger<NotificationHubPushSender> logger) : IPushSender
{
    public async Task<PushResult> SendAsync(string provider, string token, PushContent content, CancellationToken ct)
    {
        var (channel, group) = Grouping(content.Data);
        var appleHeaders = new Dictionary<string, string> { ["apns-push-type"] = "alert", ["apns-priority"] = "10" };
        if (Type(content) == "chat_message" && content.Data.TryGetValue("message_id", out var messageId)
            && messageId.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(messageId) <= 64)
            appleHeaders["apns-collapse-id"] = messageId;
        Notification? notification = provider switch
        {
            "FCM" => new FcmV1Notification(JsonSerializer.Serialize(new
            {
                message = new
                {
                    notification = new { title = content.Title, body = content.Body },
                    data = content.Data,
                    // channel_id: the app's Android notification category; tag: one entry per chat or event, the newest replacing older ones.
                    android = new { priority = "high", notification = new { channel_id = channel, tag = group } }
                }
            })),
            "APNS" => new AppleNotification(JsonSerializer.Serialize(
                new Dictionary<string, object>(content.Data.Select(x => KeyValuePair.Create(x.Key, (object)x.Value)))
                {
                    // thread-id: iOS stacks a chat's or an event's notifications together.
                    ["aps"] = new Dictionary<string, object>
                    {
                        ["alert"] = new { title = content.Title, body = content.Body },
                        ["sound"] = Sound(channel),
                        ["thread-id"] = group
                    }
                }), appleHeaders),
            _ => null
        };
        if (notification is null) return PushResult.Failed;
        // Every outcome is logged with the hub's own words (never the token): without them a wrong hub
        // setting looks exactly like a push that was sent.
        try
        {
            var outcome = await hub.SendDirectNotificationAsync(notification, token, ct);
            logger.LogInformation("{Provider} push {Type} handed to the hub: {State}, tracking {TrackingId}",
                provider, Type(content), outcome?.State, outcome?.TrackingId);
            return PushResult.Delivered;
        }
        catch (BadRequestException exception)
        {
            // 400 is also what a wrong hub credential (e.g. a legacy key where FCM v1 is needed) or a payload
            // the hub refuses looks like, so the device is not given up on: the next send tries again.
            logger.LogWarning("{Provider} push {Type} refused by the hub (400): {Reason}", provider, Type(content), exception.Message);
            return PushResult.Failed;
        }
        catch (MessagingException exception)
        {
            logger.LogWarning("{Provider} push {Type} failed at the hub: {Reason}", provider, Type(content), exception.Message);
            return PushResult.Failed;
        }
    }

    private static string Type(PushContent content) => content.Data.TryGetValue("type", out var type) ? type : "unknown";

    // Commits, meetings and Go Live matches play Ol-ga's own sound. Android takes it from the channel
    // (the app made these two with it, under new IDs: a channel's sound can't change once made);
    // iOS from aps.sound, a file in the app bundle.
    private const string Commits = "commit_alerts";
    private const string GoLive = "golive_alerts";
    public static string Sound(string channel) => channel is Commits or GoLive ? "olga_commit.caf" : "default";

    // The Android channel (created by the app: messages, commit_alerts, golive_alerts, events, general)
    // and the group a notification belongs to.
    public static (string Channel, string Group) Grouping(IReadOnlyDictionary<string, string> data)
    {
        var type = data.TryGetValue("type", out var t) ? t : "";
        string? Id(string key) => data.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        return type switch
        {
            "chat_message" => ("messages", $"chat:{Id("conversation_id") ?? "all"}"),
            "match" => (GoLive, $"live:{Id("event_id") ?? "anywhere"}"),
            "meeting_time" => (Commits, $"chat:{Id("conversation_id") ?? Id("resource_id") ?? "all"}"),
            "meeting_confirm" when Id("resource_type") == "CONNECTION" => (Commits, $"meeting_now:{Id("resource_id")}"),
            "meeting_confirm" => (Commits, "meeting_confirm"),
            "connection_request" or "connection_accepted" or "introduction_request" => (Commits, $"{type}:{Id("request_id") ?? Id("resource_id") ?? "all"}"),
            "hosted_event_invitation" => ("events", $"event:{Id("event_id") ?? Id("resource_id") ?? "all"}"),
            _ when type.StartsWith("event_", StringComparison.Ordinal) => ("events", $"event:{Id("event_id") ?? Id("resource_id") ?? "all"}"),
            _ when type.StartsWith("live_", StringComparison.Ordinal) => (GoLive, $"live:{Id("event_id") ?? "all"}"),
            _ => ("general", type.Length > 0 ? type : "olga")
        };
    }
}
