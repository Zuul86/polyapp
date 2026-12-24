using System.Text;
using System.Text.Json;
using Dashboard.Api.Auth;
using Dashboard.Api.Functions;
using Dashboard.Api.Services;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Dashboard.Tests.Api;

[Collection("EnvironmentVariables")]
public sealed class FunctionsTests
{
    private static HttpRequest CreateRequest(string? body = null, string? queryString = null)
    {
        var context = new DefaultHttpContext();
        if (body is not null)
        {
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            context.Request.ContentType = "application/json";
        }

        if (!string.IsNullOrEmpty(queryString))
        {
            context.Request.QueryString = new QueryString(queryString);
        }

        return context.Request;
    }

    [Fact]
    public void HealthFunction_Run_ReturnsOkWithHealthyPayloadAndRepositoryStorageMode()
    {
        var repo = new InMemoryUserItemsRepository();
        var fn = new HealthFunction(repo, NullLogger<HealthFunction>.Instance);

        var result = fn.Run(CreateRequest());

        var ok = Assert.IsType<OkObjectResult>(result);
        var payload = Assert.IsType<HealthStatusDto>(ok.Value);
        Assert.Equal("Healthy", payload.Status);
        Assert.Equal("Dashboard.Api", payload.Service);
        Assert.Equal("InMemoryFallback", payload.StorageMode);
        Assert.True(payload.UptimeSeconds >= 0);
    }

    [Fact]
    public async Task UserItemsFunctions_ListByPartitionAsync_ReturnsBadRequest_ForUnknownPartitionKey()
    {
        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var result = await fn.ListByPartitionAsync(CreateRequest(), "invalid-partition", CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UserItemsFunctions_ListByPartitionAsync_AcceptsMixedCasePartitionKey()
    {
        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var result = await fn.ListByPartitionAsync(CreateRequest(), "Widgets", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<JsonElement>>(ok.Value);
        Assert.Equal(6, items.Count);
    }

    [Fact]
    public async Task UserItemsFunctions_ListByPartitionAsync_FiltersPrivateWidgets_WhenIncludePrivateIsFalse()
    {
        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var result = await fn.ListByPartitionAsync(
            CreateRequest(queryString: "?includePrivate=false"),
            PartitionKeys.Widgets,
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<JsonElement>>(ok.Value);
        Assert.Equal(3, items.Count);
        Assert.All(items, el => Assert.False(el.GetProperty("isPrivate").GetBoolean()));
    }

    [Fact]
    public async Task UserItemsFunctions_GetByIdAsync_ReturnsNotFound_WhenMissing_AndOk_WhenPresent()
    {
        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var missing = await fn.GetByIdAsync(CreateRequest(), PartitionKeys.Widgets, "does-not-exist", CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(missing);

        var present = await fn.GetByIdAsync(CreateRequest(), PartitionKeys.Widgets, "widget-token-gen", CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(present);
        var element = Assert.IsType<JsonElement>(ok.Value);
        Assert.Equal("3D Token Generator", element.GetProperty("title").GetString());
    }

    [Fact]
    public async Task UserItemsFunctions_UpsertAsync_ReturnsUnauthorized_WhenAuthGuardDenies()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null));

        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var result = await fn.UpsertAsync(
            CreateRequest(body: """{"title":"Blocked","url":"https://example.com"}"""),
            PartitionKeys.Widgets,
            CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, obj.StatusCode);
    }

    [Theory]
    [InlineData("{not-valid-json")]
    [InlineData("[1,2,3]")]
    public async Task UserItemsFunctions_UpsertAsync_ReturnsBadRequest_ForMalformedOrNonObjectJson(string payload)
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var result = await fn.UpsertAsync(CreateRequest(body: payload), PartitionKeys.Widgets, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UserItemsFunctions_UpsertAndDelete_PersistAndRemoveItem()
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var upsertResult = await fn.UpsertAsync(
            CreateRequest(body: """{"id":"widget-test-1","title":"Test Tile","url":"https://example.com"}"""),
            PartitionKeys.Widgets,
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(upsertResult);
        var saved = Assert.IsType<JsonElement>(ok.Value);
        Assert.Equal("widget-test-1", saved.GetProperty("id").GetString());

        var deleteResult = await fn.DeleteAsync(CreateRequest(), PartitionKeys.Widgets, "widget-test-1", CancellationToken.None);
        Assert.IsType<NoContentResult>(deleteResult);

        var deleteAgain = await fn.DeleteAsync(CreateRequest(), PartitionKeys.Widgets, "widget-test-1", CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(deleteAgain);
    }

    [Fact]
    public async Task UserItemsFunctions_UpsertGetAndDelete_ReturnBadRequest_ForInvalidRowKeyCharacter()
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var fn = new UserItemsFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var upsertResult = await fn.UpsertAsync(
            CreateRequest(body: """{"id":"bad#key","title":"Invalid","url":"https://example.com"}"""),
            PartitionKeys.Widgets,
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(upsertResult);

        var getResult = await fn.GetByIdAsync(CreateRequest(), PartitionKeys.Widgets, "bad#key", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(getResult);

        var deleteResult = await fn.DeleteAsync(CreateRequest(), PartitionKeys.Widgets, "bad#key", CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(deleteResult);
    }

    [Fact]
    public async Task UserItemsFunctions_UpsertAsync_ReturnsBadRequest_ForOversizedPayload()
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var tableClient = new TableStorageUserItemsRepositoryTests.FakeTableClient();
        using var repo = new TableStorageUserItemsRepository(tableClient);
        var fn = new UserItemsFunctions(
            repo,
            new ApiAuthGuard(),
            NullLogger<UserItemsFunctions>.Instance);

        var oversized = new string('X', (TableStorageUserItemsRepository.MaxChunkChars * TableStorageUserItemsRepository.MaxChunkCount) + 100);
        var body = JsonSerializer.Serialize(new { id = "preset-too-big", blob = oversized });

        var result = await fn.UpsertAsync(CreateRequest(body: body), PartitionKeys.Tokens, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, tableClient.UpsertCalls);
    }

    [Fact]
    public async Task PrintMonitorFunctions_GetStatusAsync_SeparatesCurrentFromRecentJobs()
    {
        var fn = new PrintMonitorFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<PrintMonitorFunctions>.Instance);

        var result = await fn.GetStatusAsync(CreateRequest(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var feed = Assert.IsType<PrintMonitorFeedDto>(ok.Value);

        Assert.NotNull(feed.Current);
        Assert.Equal(PrintMonitorFunctions.LatestStatusDocumentId, feed.Current.Id);
        Assert.Equal(2, feed.RecentJobs.Count);
        Assert.DoesNotContain(feed.RecentJobs, j => j.Id == PrintMonitorFunctions.LatestStatusDocumentId);
    }

    [Fact]
    public async Task PrintMonitorFunctions_IngestStatusAsync_AllowsWebhookSecret_WhenAuth0Configured()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null),
            ("BambuWebhookSecret", "mqtt-hook-secret"));

        var repo = new InMemoryUserItemsRepository();
        var fn = new PrintMonitorFunctions(repo, new ApiAuthGuard(), NullLogger<PrintMonitorFunctions>.Instance);

        var payload = JsonSerializer.Serialize(new PrintStatusDto
        {
            Id = "job-webhook-99",
            State = "Printing",
            JobName = "Webhook_Token.3mf",
            ProgressPercent = 82,
            CurrentLayer = 16,
            TotalLayers = 20
        });

        var req = CreateRequest(body: payload);
        req.Headers["X-Webhook-Secret"] = "mqtt-hook-secret";

        var result = await fn.IngestStatusAsync(req, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var live = Assert.IsType<PrintStatusDto>(ok.Value);
        Assert.Equal(PrintMonitorFunctions.LatestStatusDocumentId, live.Id);
        Assert.Equal("Webhook_Token.3mf", live.JobName);
        Assert.Equal(82, live.ProgressPercent);

        var archived = await repo.GetByIdAsync(PartitionKeys.PrintHistory, "job-webhook-99");
        Assert.NotNull(archived);
    }

    [Fact]
    public async Task PrintMonitorFunctions_IngestStatusAsync_ReturnsUnauthorized_WhenSecretMissingAndAuth0Configured()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null),
            ("BambuWebhookSecret", "mqtt-hook-secret"));

        var fn = new PrintMonitorFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<PrintMonitorFunctions>.Instance);

        var req = CreateRequest(body: """{"state":"Printing","jobName":"Unauthorized.3mf"}""");

        var result = await fn.IngestStatusAsync(req, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, obj.StatusCode);
    }

    [Fact]
    public async Task PrintMonitorFunctions_IngestStatusAsync_ReturnsBadRequest_ForInvalidJson()
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var fn = new PrintMonitorFunctions(
            new InMemoryUserItemsRepository(),
            new ApiAuthGuard(),
            NullLogger<PrintMonitorFunctions>.Instance);

        var result = await fn.IngestStatusAsync(CreateRequest(body: "{bad-json"), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PrintMonitorFunctions_IngestStatusAsync_ReturnsBadRequestAndLeavesLatestUntouched_ForInvalidHistoryId()
    {
        using var env = new ScopedEnvironmentVariables(("Auth0__Authority", null));

        var repo = new InMemoryUserItemsRepository();
        var originalLatest = await repo.GetByIdAsync(PartitionKeys.PrintHistory, PrintMonitorFunctions.LatestStatusDocumentId);
        Assert.NotNull(originalLatest);
        var originalJobName = originalLatest.Value.GetProperty("jobName").GetString();

        var fn = new PrintMonitorFunctions(repo, new ApiAuthGuard(), NullLogger<PrintMonitorFunctions>.Instance);

        var payload = JsonSerializer.Serialize(new PrintStatusDto
        {
            Id = "bad#job",
            State = "Printing",
            JobName = "Should_Not_Overwrite_Latest.3mf",
            ProgressPercent = 99
        });

        var result = await fn.IngestStatusAsync(CreateRequest(body: payload), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);

        var latestAfter = await repo.GetByIdAsync(PartitionKeys.PrintHistory, PrintMonitorFunctions.LatestStatusDocumentId);
        Assert.NotNull(latestAfter);
        Assert.Equal(originalJobName, latestAfter.Value.GetProperty("jobName").GetString());
    }
}
