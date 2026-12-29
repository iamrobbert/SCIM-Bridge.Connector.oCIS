using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ScimBridge.Connectors.Ocis.Tests;

/// <summary>Records what the connector sends to oCIS and answers with canned responses.</summary>
internal sealed class FakeOcis : HttpMessageHandler
{
    private readonly List<(Func<HttpRequestMessage, bool> Match, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];

    public List<(string Method, string PathAndQuery, string? Body, string? Auth)> Requests { get; } = [];

    public FakeOcis On(HttpMethod method, string pathAndQuery, HttpStatusCode status, string? json = null) =>
        On(r => r.Method == method && Uri.UnescapeDataString(r.RequestUri!.PathAndQuery) == pathAndQuery, _ => Response(status, json));

    public FakeOcis On(Func<HttpRequestMessage, bool> match, Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _routes.Insert(0, (match, respond));
        return this;
    }

    public static HttpResponseMessage Response(HttpStatusCode status, string? json = null) => new(status)
    {
        Content = json is null ? new StringContent("") : new StringContent(json, Encoding.UTF8, "application/json"),
    };

    public JsonObject BodyOf(string method, string pathAndQuery) =>
        JsonNode.Parse(Requests.Last(r => r.Method == method && r.PathAndQuery == pathAndQuery).Body!)!.AsObject();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method.Method, Uri.UnescapeDataString(request.RequestUri!.PathAndQuery), body, request.Headers.Authorization?.ToString()));
        foreach (var (match, respond) in _routes)
        {
            if (match(request)) return respond(request);
        }
        return Response(HttpStatusCode.NotFound, """{ "error": { "code": "itemNotFound", "message": "no route in fake" } }""");
    }
}
