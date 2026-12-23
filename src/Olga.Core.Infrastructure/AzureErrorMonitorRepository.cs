using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class AzureErrorMonitorRepository(HttpClient client, IConfiguration configuration) : IErrorMonitorRepository
{
    public async Task<ErrorSnapshot> QueryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var environment = configuration["ErrorMonitor:Environment"];
        if (environment is not ("dev" or "prod") ||
            !Guid.TryParse(configuration["ErrorMonitor:WorkspaceId"], out var workspace) ||
            !Guid.TryParse(configuration["AZURE_CLIENT_ID"], out var identity))
            throw new DomainException("ERROR_MONITOR_NOT_CONFIGURED", 503);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(identity.ToString()));
            var token = await credential.GetTokenAsync(new TokenRequestContext(["https://api.loganalytics.io/.default"]), timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.loganalytics.azure.com/v1/workspaces/{workspace}/query");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            request.Content = JsonContent.Create(new { query = Query(environment), timespan = $"{from:O}/{to:O}" });
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token),
                cancellationToken: timeout.Token);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out _)) throw new DomainException("ERROR_MONITOR_INCOMPLETE", 503);
            var groups = new List<ErrorGroup>();
            var activity = new Dictionary<string, DateTimeOffset>();
            foreach (var row in root.GetProperty("tables")[0].GetProperty("rows").EnumerateArray())
            {
                var service = row[0].GetString()!;
                var severity = row[1].GetString()!;
                var last = row[6].GetDateTimeOffset();
                if (!activity.TryGetValue(service, out var previous) || last > previous) activity[service] = last;
                if (severity == "Activity") continue;
                var id = row[7].GetString();
                groups.Add(new(service, severity, row[2].GetString()!, row[3].GetString()!,
                    row[4].GetInt64(), row[5].GetDateTimeOffset(), last, string.IsNullOrEmpty(id) ? null : id));
            }
            return new(environment, from, to, groups, activity);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or AuthenticationFailedException
            or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException
            or IndexOutOfRangeException or FormatException)
        {
            throw new DomainException("ERROR_MONITOR_UNAVAILABLE", 503);
        }
    }

    // Only return bounded technical identifiers and fixed labels. Never project paths, messages or stacks.
    private static string Query(string environment) => $$"""
        ContainerAppConsoleLogs_CL
        | where ContainerAppName_s in ("ca-olga-core-api-{{environment}}", "ca-olga-core-worker-{{environment}}",
            "ca-olga-nlp-api-{{environment}}", "ca-olga-nlp-worker-{{environment}}")
        | extend Service = extract(@"^ca-olga-(core-api|core-worker|nlp-api|nlp-worker)-", 1, ContainerAppName_s),
            Unavailable = Log_s startswith "warn: Availability[0] Service unavailable "
        | extend Severity = case(Log_s startswith "crit:", "Critical", Log_s startswith "fail:" or Unavailable, "Error", "Activity")
        | extend Issue = case(Severity == "Activity", "",
            Unavailable, "Service unavailable (503)",
            Log_s contains "SCI scoring queue is blocked", "SCI queue blocked",
            Log_s contains "retries exhausted" or (Log_s contains "Outbox event" and Log_s contains "was exhausted"), "Retries exhausted",
            Log_s contains "TimeoutException" or Log_s contains "timed out", "Operation timed out",
            Log_s contains "PostgresException" or Log_s contains "NpgsqlException" or Log_s contains "database command", "Database failure",
            Log_s contains "ServiceBusException" or Log_s contains "Service Bus receive failure", "Service Bus failure",
            Log_s contains "HttpRequestException", "HTTP dependency failed",
            Log_s contains "UnauthorizedAccessException" or Log_s contains "AuthenticationFailedException", "Access denied",
            Log_s contains "NullReferenceException", "Null reference",
            Log_s contains "Outbox claim cycle failed", "Outbox database failure",
            Log_s contains "SCI v2 scoring cycle failed", "SCI scoring failed",
            Log_s contains "embedding cycle failed", "Embedding failed",
            Log_s contains "batch of ended events", "Event completion failed",
            Log_s contains "Content scan event", "Content scan failed",
            Log_s contains "Core integration event", "Integration delivery failed",
            Log_s contains "Unhandled exception", "Unhandled exception",
            "Application failure"),
            Component = case(Severity == "Activity", "", Unavailable, "Availability",
                extract(@"^(?:fail|crit): ((?:Olga|Microsoft|System|Azure)[A-Za-z0-9_.]{1,120})\[", 1, Log_s)),
            Ref = case(Severity == "Activity", "",
                Unavailable, extract(@" ([A-Z0-9]{13}:[A-F0-9]{8})\s*$", 1, Log_s),
                extract(@"^fail: [\w.]+\[\d+\]\s+Unhandled exception for [A-Z]+ \S+; correlation ID ([A-Z0-9]{13}:[A-F0-9]{8})\b", 1, Log_s))
        | summarize Occurrences=count(), FirstSeen=min(TimeGenerated), arg_max(TimeGenerated, Ref)
            by Service, Severity, Issue, Component
        | project Service, Severity, Issue, Component, Occurrences, FirstSeen, TimeGenerated, Ref
        """;
}
