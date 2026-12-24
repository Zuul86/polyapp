using System.Net;
using System.Text;
using System.Text.Json;

namespace Dashboard.Tests.Client;

internal sealed record CapturedHttpRequest(HttpMethod Method, Uri? RequestUri, string? Body);

internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    : HttpMessageHandler
{
    public List<CapturedHttpRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);

        Requests.Add(new CapturedHttpRequest(request.Method, request.RequestUri, body));
        return await handler(request, cancellationToken);
    }

    public static HttpResponseMessage JsonResponse<T>(T payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    public static HttpResponseMessage RawResponse(string content, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json") =>
        new(status)
        {
            Content = new StringContent(content, Encoding.UTF8, mediaType)
        };
}
