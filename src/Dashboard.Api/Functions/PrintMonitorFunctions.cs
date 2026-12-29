using System.Text.Json;
using Dashboard.Api.Auth;
using Dashboard.Api.Services;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Dashboard.Api.Functions;

public sealed class PrintMonitorFunctions(
    IUserItemsRepository repository,
    ApiAuthGuard authGuard,
    ILogger<PrintMonitorFunctions> logger)
{
    public const string LatestStatusDocumentId = "print-latest";

    [Function("GetPrintStatus")]
    public async Task<IActionResult> GetStatusAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "print-status")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var auth = await authGuard.AuthorizeAsync(req, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return new ObjectResult(new { error = auth.DenialReason }) { StatusCode = auth.StatusCode };
        }

        var rawItems = await repository.ListByPartitionAsync(PartitionKeys.PrintHistory, cancellationToken);

        var parsedItems = new List<PrintStatusDto>();
        foreach (var element in rawItems)
        {
            var dto = element.Deserialize<PrintStatusDto>();
            if (dto is not null)
            {
                parsedItems.Add(dto);
            }
        }

        var current = parsedItems.FirstOrDefault(p => string.Equals(p.Id, LatestStatusDocumentId, StringComparison.OrdinalIgnoreCase))
                      ?? parsedItems.OrderByDescending(p => p.UpdatedAtUtc).FirstOrDefault();

        var recentJobs = parsedItems
            .Where(p => !string.Equals(p.Id, LatestStatusDocumentId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.UpdatedAtUtc)
            .Take(8)
            .ToList();

        var feed = new PrintMonitorFeedDto
        {
            Current = current,
            RecentJobs = recentJobs
        };

        return new OkObjectResult(feed);
    }

    [Function("IngestPrintStatus")]
    public async Task<IActionResult> IngestStatusAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "print-status")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var auth = await AuthorizeWebhookOrUserAsync(req, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return new ObjectResult(new { error = auth.DenialReason }) { StatusCode = auth.StatusCode };
        }

        PrintStatusDto? incoming;
        try
        {
            incoming = await JsonSerializer.DeserializeAsync<PrintStatusDto>(req.Body, cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            return new BadRequestObjectResult(new { error = $"Invalid JSON payload: {ex.Message}" });
        }

        if (incoming is null)
        {
            return new BadRequestObjectResult(new { error = "Request body cannot be null." });
        }

        var now = DateTimeOffset.UtcNow;

        var liveSnapshot = incoming with
        {
            Id = LatestStatusDocumentId,
            PartitionKey = PartitionKeys.PrintHistory,
            UpdatedAtUtc = now
        };

        var historyId = !string.IsNullOrWhiteSpace(incoming.Id) &&
                        !string.Equals(incoming.Id, LatestStatusDocumentId, StringComparison.OrdinalIgnoreCase)
            ? incoming.Id
            : $"job-{now:yyyyMMddHHmmss}";

        var historyEntry = incoming with
        {
            Id = historyId,
            PartitionKey = PartitionKeys.PrintHistory,
            UpdatedAtUtc = now
        };

        var liveJson = JsonSerializer.Serialize(liveSnapshot);
        var historyJson = JsonSerializer.Serialize(historyEntry);

        try
        {
            UserItemStorageHelper.ValidateRowKey(historyId);
            UserItemStorageHelper.ValidatePayloadLength(liveJson, nameof(req));
            UserItemStorageHelper.ValidatePayloadLength(historyJson, nameof(req));

            using var liveDoc = JsonDocument.Parse(liveJson);
            using var historyDoc = JsonDocument.Parse(historyJson);

            // 1. Always upsert the live state document ("print-latest")
            await repository.UpsertAsync(PartitionKeys.PrintHistory, liveDoc.RootElement, cancellationToken);

            // 2. Also record a history entry
            await repository.UpsertAsync(PartitionKeys.PrintHistory, historyDoc.RootElement, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return new BadRequestObjectResult(new { error = ex.Message });
        }

        logger.LogInformation(
            "Updated Bambu A1 status: State={State}, Job={JobName}, Progress={Progress}%",
            liveSnapshot.State,
            liveSnapshot.JobName,
            liveSnapshot.ProgressPercent);

        return new OkObjectResult(liveSnapshot);
    }

    private Task<ApiAuthResult> AuthorizeWebhookOrUserAsync(HttpRequest req, CancellationToken cancellationToken)
    {
        var expectedWebhookSecret = Environment.GetEnvironmentVariable("BambuWebhookSecret");
        if (!string.IsNullOrWhiteSpace(expectedWebhookSecret) &&
            req.Headers.TryGetValue("X-Webhook-Secret", out var providedSecret) &&
            ApiAuthGuard.FixedTimeEqualsSecret(expectedWebhookSecret, providedSecret.ToString()))
        {
            return Task.FromResult(ApiAuthResult.Allowed("webhook"));
        }

        return authGuard.AuthorizeAsync(req, cancellationToken);
    }
}
