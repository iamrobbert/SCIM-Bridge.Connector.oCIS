using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace ScimBridge.Connectors.Ocis;

/// <summary>Thin LibreGraph client. Maps oCIS failures to SCIM errors so Entra gets the right signal.</summary>
internal sealed class OcisGraphClient(HttpClient http, ILogger<OcisGraphClient> logger)
{
    public const string GraphPrefix = "graph/v1.0/";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public Uri BaseAddress => http.BaseAddress!;

    /// <returns>The resource, or default when oCIS answers 404.</returns>
    public async Task<T?> GetAsync<T>(string relative, CancellationToken ct)
    {
        using var response = await Send(() => http.GetAsync(GraphPrefix + relative, ct), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        await EnsureSuccess(response, "GET", relative, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct);
    }

    /// <summary>Follows @odata.nextLink when oCIS pages a collection.</summary>
    public async Task<List<T>> ListAsync<T>(string relative, CancellationToken ct)
    {
        var all = new List<T>();
        string? next = GraphPrefix + relative;
        while (next is not null)
        {
            using var response = await Send(() => http.GetAsync(next, ct), ct);
            await EnsureSuccess(response, "GET", relative, ct);
            var page = await response.Content.ReadFromJsonAsync<OcisCollection<T>>(Json, ct);
            if (page is null) break;
            all.AddRange(page.Value);
            next = page.NextLink;
        }
        return all;
    }

    public async Task<T> PostAsync<T>(string relative, object body, CancellationToken ct)
    {
        using var response = await Send(() => http.PostAsJsonAsync(GraphPrefix + relative, body, Json, ct), ct);
        await EnsureSuccess(response, "POST", relative, ct);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    public async Task PatchAsync(string relative, object body, CancellationToken ct)
    {
        using var content = JsonContent.Create(body, options: Json);
        using var response = await Send(() => http.PatchAsync(GraphPrefix + relative, content, ct), ct);
        await EnsureSuccess(response, "PATCH", relative, ct);
    }

    /// <returns>False when oCIS answers 404, so callers can treat deletes as idempotent.</returns>
    public async Task<bool> DeleteAsync(string relative, CancellationToken ct)
    {
        using var response = await Send(() => http.DeleteAsync(GraphPrefix + relative, ct), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        await EnsureSuccess(response, "DELETE", relative, ct);
        return true;
    }

    /// <summary>oCIS unreachable or timing out becomes 503 + Retry-After, so Entra retries later.</summary>
    private async Task<HttpResponseMessage> Send(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "oCIS is unreachable");
            throw new ScimException(HttpStatusCode.ServiceUnavailable, "oCIS is unreachable", retryAfter: TimeSpan.FromSeconds(30), inner: ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("oCIS did not answer in time");
            throw new ScimException(HttpStatusCode.ServiceUnavailable, "oCIS did not answer in time", retryAfter: TimeSpan.FromSeconds(30), inner: ex);
        }
    }

    private async Task EnsureSuccess(HttpResponseMessage response, string method, string relative, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;

        var message = await ReadErrorMessage(response, ct);
        var status = response.StatusCode;
        logger.LogWarning("oCIS {Method} {Path} failed with {Status}: {Message}", method, relative.Split('?')[0], (int)status, message);

        throw status switch
        {
            HttpStatusCode.Conflict => ScimException.Uniqueness(message),
            HttpStatusCode.BadRequest when message.Contains("exist", StringComparison.OrdinalIgnoreCase) => ScimException.Uniqueness(message),
            HttpStatusCode.BadRequest => ScimException.InvalidValue($"oCIS rejected the request: {message}"),
            HttpStatusCode.NotFound => new ScimException(HttpStatusCode.NotFound, message),
            HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => ScimException.TooManyRequests(
                $"oCIS is busy: {message}", RetryAfter(response)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ScimException(HttpStatusCode.BadGateway,
                $"oCIS refused the bridge's credentials ({(int)status}). Check that the bridge's account is an oCIS admin."),
            _ => new ScimException(HttpStatusCode.BadGateway, $"oCIS returned {(int)status}: {message}"),
        };
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var ra = response.Headers.RetryAfter;
        if (ra?.Delta is { } d) return d;
        if (ra?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    private static async Task<string> ReadErrorMessage(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            var body = JsonSerializer.Deserialize<OcisErrorBody>(text, Json);
            if (body?.Error?.Message is { Length: > 0 } m) return m;
        }
        catch (JsonException)
        {
        }
        return string.IsNullOrWhiteSpace(text)
            ? response.ReasonPhrase ?? ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)
            : text.Length > 300 ? text[..300] : text;
    }
}
