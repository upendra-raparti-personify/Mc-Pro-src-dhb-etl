namespace MCProHistoryMigration.Infrastructure.Http;

/// <summary>
/// Logs outgoing Source API requests (URL + key headers) and response status codes
/// at Debug level so the exact request can be inspected when debugging 4xx errors.
/// </summary>
public sealed class SourceApiLoggingHandler(ILogger<SourceApiLoggingHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // Dump every request header so we can compare against the working curl
        var headers = string.Join(" | ", request.Headers.Select(h => $"{h.Key}={string.Join(",", h.Value)}"));

        logger.LogInformation(
            "SourceApi REQUEST → {Method} {Url} | Headers: {Headers}",
            request.Method, request.RequestUri, headers);

        var response = await base.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            logger.LogError(
                "SourceApi RESPONSE ← {Status} {Url} | Body: {Body}",
                (int)response.StatusCode, request.RequestUri, body);
            response.Content = new StringContent(body,
                System.Text.Encoding.UTF8,
                response.Content.Headers.ContentType?.MediaType ?? "application/json");
        }
        else
        {
            logger.LogInformation(
                "SourceApi RESPONSE ← {Status} {Url}",
                (int)response.StatusCode, request.RequestUri);
        }

        return response;
    }
}
