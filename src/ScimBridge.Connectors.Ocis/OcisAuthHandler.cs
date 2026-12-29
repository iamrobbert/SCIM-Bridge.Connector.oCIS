using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace ScimBridge.Connectors.Ocis;

/// <summary>Adds credentials to every oCIS call.</summary>
internal sealed class OcisAuthHandler(IOptions<OcisOptions> options, OcisTokenProvider tokens) : DelegatingHandler
{
    public const string TokenClientName = "ocis-token";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = await GetAuthorization(forceRefresh: false, ct);
        var response = await base.SendAsync(request, ct);

        // A revoked or early-expired token: refresh once and retry.
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && options.Value.Auth.Mode == OcisAuthMode.ClientCredentials)
        {
            response.Dispose();
            var retry = await CloneAsync(request, ct);
            retry.Headers.Authorization = await GetAuthorization(forceRefresh: true, ct);
            response = await base.SendAsync(retry, ct);
        }
        return response;
    }

    private async Task<AuthenticationHeaderValue> GetAuthorization(bool forceRefresh, CancellationToken ct)
    {
        var auth = options.Value.Auth;
        switch (auth.Mode)
        {
            case OcisAuthMode.Basic:
                var raw = Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}");
                return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
            case OcisAuthMode.StaticToken:
                return new AuthenticationHeaderValue("Bearer", auth.AccessToken);
            default:
                return new AuthenticationHeaderValue("Bearer", await tokens.GetTokenAsync(forceRefresh, ct));
        }
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(ct);
            clone.Content = new ByteArrayContent(bytes);
            foreach (var h in request.Content.Headers) clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }
        foreach (var h in request.Headers) clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
        return clone;
    }
}

/// <summary>
/// Client-credentials token, cached in memory until shortly before it expires. The cache is per
/// replica and safe to lose, so the container stays stateless.
/// </summary>
internal sealed class OcisTokenProvider(IOptions<OcisOptions> options, IHttpClientFactory httpClientFactory)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTimeOffset _expires;

    public async Task<string> GetTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        if (!forceRefresh && _token is not null && DateTimeOffset.UtcNow < _expires) return _token;

        await _lock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _token is not null && DateTimeOffset.UtcNow < _expires) return _token;

            var auth = options.Value.Auth;
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = auth.ClientId ?? "",
                ["client_secret"] = auth.ClientSecret ?? "",
            };
            if (!string.IsNullOrWhiteSpace(auth.Scope)) form["scope"] = auth.Scope;

            using var client = httpClientFactory.CreateClient(OcisAuthHandler.TokenClientName);
            using var response = await client.PostAsync(auth.TokenEndpoint, new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new ScimException(System.Net.HttpStatusCode.BadGateway,
                    $"Could not get an oCIS access token from the identity provider ({(int)response.StatusCode})");
            }

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
            if (string.IsNullOrEmpty(token?.AccessToken))
                throw new ScimException(System.Net.HttpStatusCode.BadGateway, "The identity provider returned no access token");
            _token = token.AccessToken;
            _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(token.ExpiresIn - 60, 30));
            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; } = 300;
    }
}
