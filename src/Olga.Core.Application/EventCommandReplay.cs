using System.Security.Cryptography;
using System.Text.Json;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed class EventCommandReplay(ICoreStore store)
{
    public Task<T> ExecuteAsync<T>(string scope, string actor, string key, string resource, object? request,
        short status, Func<Task<T>> execute, CancellationToken ct) where T : class
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { resource, request })));
        var replayLock = "event-replay:" + JsonSerializer.Serialize(new[] { scope, actor, key });
        return store.RunEventWriteAsync("event-write:" + resource, replayLock, async () =>
        {
            var now = DateTimeOffset.UtcNow;
            var record = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == actor && x.IdempotencyKey == key);
            if (record is not null && record.ExpiresAt > now)
            {
                if (record.RequestHash != hash) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                return JsonSerializer.Deserialize<T>(record.ResponseBody ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409))
                    ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409);
            }
            var result = await execute();
            if (record is null)
            {
                record = new IdempotencyRecord { Scope = scope, ActorId = actor, IdempotencyKey = key };
                store.Add(record);
            }
            record.RequestHash = hash;
            record.StatusCode = status;
            record.ResponseRef = "event_command_response";
            record.ResponseBody = JsonSerializer.Serialize(result);
            record.CreatedAt = now;
            record.ExpiresAt = now.AddHours(24);
            await store.SaveAsync(ct);
            return result;
        }, ct);
    }
}
