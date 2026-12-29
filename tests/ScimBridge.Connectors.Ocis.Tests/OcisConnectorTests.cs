using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using ScimBridge.Core.Filtering;
using ScimBridge;
using ScimBridge.Core.Model;

namespace ScimBridge.Connectors.Ocis.Tests;

public sealed class OcisConnectorTests : IDisposable
{
    private const string AliceId = "4c510ada-c86b-4815-8820-42cdf82c3d51";
    private const string GroupId = "f0d97060-da16-4b0d-9fa4-d1ec43afc5f1";

    private const string AliceJson = $$"""
        { "id": "{{AliceId}}", "onPremisesSamAccountName": "alice@example.com", "displayName": "Alice A",
          "mail": "alice@example.com", "givenName": "Alice", "surname": "A", "accountEnabled": true,
          "externalID": "entra-1", "memberOf": [ { "id": "{{GroupId}}", "displayName": "Sales" } ] }
        """;

    private readonly FakeOcis _ocis = new();
    private readonly ServiceProvider _services;
    private readonly IUserConnector _users;
    private readonly IGroupConnector _groups;

    public OcisConnectorTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ocis:BaseUrl"] = "https://ocis.test",
            ["Ocis:Auth:Mode"] = "Basic",
            ["Ocis:Auth:Username"] = "admin",
            ["Ocis:Auth:Password"] = "secret",
            ["Ocis:GroupMembersPatchLimit"] = "2",
            ["Scim:Auth:AllowAnonymous"] = "true",
        }).Build();

        var services = new ServiceCollection().AddLogging();
        services.AddScimBridge(config).AddOcisConnector(config);
        services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = _ocis));
        _services = services.BuildServiceProvider();
        _users = _services.GetRequiredService<IUserConnector>();
        _groups = _services.GetRequiredService<IGroupConnector>();
    }

    public void Dispose() => _services.Dispose();

    private static ResourceQuery Query(string filter, bool includeMembers = true) => new(FilterParser.Parse(filter), includeMembers);

    [Fact]
    public async Task MapsAnOcisUserToScim()
    {
        _ocis.On(HttpMethod.Get, $"/graph/v1.0/users/{AliceId}?$expand=memberOf", HttpStatusCode.OK, AliceJson);

        var user = await _users.GetUserAsync(AliceId, ScimRequestContext.None);

        Assert.NotNull(user);
        Assert.Equal("alice@example.com", user.UserName);
        Assert.Equal("entra-1", user.ExternalId);
        Assert.Equal("Alice", user.Name!.GivenName);
        Assert.Equal("A", user.Name.FamilyName);
        Assert.Equal("alice@example.com", user.PrimaryEmail);
        Assert.True(user.Active);
        Assert.Equal(GroupId, user.Groups![0].Value);
        Assert.StartsWith("Basic ", _ocis.Requests[0].Auth);
    }

    [Fact]
    public async Task UserNameFilterIsADirectLookup()
    {
        _ocis.On(HttpMethod.Get, "/graph/v1.0/users/alice@example.com", HttpStatusCode.OK, AliceJson);

        var found = await _users.QueryUsersAsync(Query("userName eq \"alice@example.com\"", includeMembers: false), ScimRequestContext.None);
        Assert.Single(found);

        var missing = await _users.QueryUsersAsync(Query("userName eq \"bob@example.com\"", includeMembers: false), ScimRequestContext.None);
        Assert.Empty(missing);
        Assert.DoesNotContain(_ocis.Requests, r => r.PathAndQuery == "/graph/v1.0/users");
    }

    [Fact]
    public async Task ExternalIdFilterFallsBackToListing()
    {
        _ocis.On(HttpMethod.Get, "/graph/v1.0/users", HttpStatusCode.OK, $$"""{ "value": [ {{AliceJson}} ] }""");
        var found = await _users.QueryUsersAsync(Query("externalId eq \"entra-1\"", includeMembers: false), ScimRequestContext.None);
        Assert.Single(found); // the core applies the exact filter afterwards
    }

    [Fact]
    public async Task CreateSendsOnlyFieldsOcisKnows()
    {
        _ocis.On(HttpMethod.Post, "/graph/v1.0/users", HttpStatusCode.Created, AliceJson);

        await _users.CreateUserAsync(new ScimUser
        {
            UserName = "alice@example.com",
            ExternalId = "entra-1",
            Name = new ScimName { GivenName = "Alice", FamilyName = "A" },
            Emails = [new ScimMultiValued { Value = "alice@example.com", Type = "work", Primary = true }],
            Roles = [new ScimMultiValued { Value = "Admin", Primary = true }],
            Active = true,
        }, ScimRequestContext.None);

        var body = _ocis.BodyOf("POST", "/graph/v1.0/users");
        Assert.Equal(
            new[] { "displayName", "externalID", "givenName", "mail", "onPremisesSamAccountName", "passwordProfile", "surname" },
            body.Select(kv => kv.Key).Order());
        Assert.Equal("Alice A", body["displayName"]!.GetValue<string>()); // composed when Entra sends none
        Assert.True(body["passwordProfile"]!["password"]!.GetValue<string>().Length >= 32);
        Assert.DoesNotContain(_ocis.Requests, r => r.PathAndQuery.Contains("appRoleAssignments"));
    }

    [Fact]
    public async Task CreateDisabledUserDisablesAfterCreate()
    {
        _ocis.On(HttpMethod.Post, "/graph/v1.0/users", HttpStatusCode.Created, AliceJson);
        _ocis.On(HttpMethod.Patch, $"/graph/v1.0/users/{AliceId}", HttpStatusCode.OK, AliceJson);

        var created = await _users.CreateUserAsync(new ScimUser { UserName = "alice@example.com", Active = false }, ScimRequestContext.None);

        Assert.False(created.Active);
        Assert.Equal("""{"accountEnabled":false}""", _ocis.Requests.Last().Body);
    }

    [Fact]
    public async Task DuplicateCreateBecomesUniquenessError()
    {
        _ocis.On(HttpMethod.Post, "/graph/v1.0/users", HttpStatusCode.Conflict, """{ "error": { "code": "nameAlreadyExists", "message": "user already exists" } }""");
        var ex = await Assert.ThrowsAsync<ScimException>(() => _users.CreateUserAsync(new ScimUser { UserName = "alice@example.com" }, ScimRequestContext.None));
        Assert.Equal(HttpStatusCode.Conflict, ex.Status);
        Assert.Equal(ScimErrorTypes.Uniqueness, ex.ScimType);
    }

    [Fact]
    public async Task UpdateSendsOnlyChanges()
    {
        _ocis.On(HttpMethod.Get, $"/graph/v1.0/users/{AliceId}?$expand=memberOf", HttpStatusCode.OK, AliceJson);
        _ocis.On(HttpMethod.Patch, $"/graph/v1.0/users/{AliceId}", HttpStatusCode.OK, AliceJson);
        var current = (await _users.GetUserAsync(AliceId, ScimRequestContext.None))!;

        var desired = (await _users.GetUserAsync(AliceId, ScimRequestContext.None))!;
        desired.Active = false;
        desired.Name!.FamilyName = "Anderson";
        await _users.UpdateUserAsync(AliceId, current, desired, ScimRequestContext.None);

        var body = _ocis.BodyOf("PATCH", $"/graph/v1.0/users/{AliceId}");
        Assert.Equal(new[] { "accountEnabled", "surname" }, body.Select(kv => kv.Key).Order());
    }

    [Fact]
    public async Task UnchangedUpdateSendsNothing()
    {
        _ocis.On(HttpMethod.Get, $"/graph/v1.0/users/{AliceId}?$expand=memberOf", HttpStatusCode.OK, AliceJson);
        var current = (await _users.GetUserAsync(AliceId, ScimRequestContext.None))!;
        await _users.UpdateUserAsync(AliceId, current, (await _users.GetUserAsync(AliceId, ScimRequestContext.None))!, ScimRequestContext.None);
        Assert.DoesNotContain(_ocis.Requests, r => r.Method == "PATCH");
    }

    [Fact]
    public async Task DeletingAMissingUserSucceeds()
    {
        _ocis.On(HttpMethod.Delete, "/graph/v1.0/users/gone", HttpStatusCode.NotFound);
        await _users.DeleteUserAsync("gone", ScimRequestContext.None);
    }

    [Fact]
    public async Task ThrottlingBecomes429WithRetryAfter()
    {
        _ocis.On(_ => true, _ =>
        {
            var r = FakeOcis.Response(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
            return r;
        });
        var ex = await Assert.ThrowsAsync<ScimException>(() => _users.GetUserAsync(AliceId, ScimRequestContext.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.Status);
        Assert.Equal(TimeSpan.FromSeconds(12), ex.RetryAfter);
    }

    [Fact]
    public async Task GroupNameFilterSearchesOcis()
    {
        _ocis.On(HttpMethod.Get, "/graph/v1.0/groups?$search=\"Sales Team\"", HttpStatusCode.OK,
            $$"""{ "value": [ { "id": "{{GroupId}}", "displayName": "Sales Team" }, { "id": "x", "displayName": "Sales Team EMEA" } ] }""");

        var found = await _groups.QueryGroupsAsync(Query("displayName eq \"Sales Team\"", includeMembers: false), ScimRequestContext.None);
        Assert.Equal(2, found.Count); // the core keeps only the exact match
    }

    [Fact]
    public async Task CreateGroupAddsMembersInBatches()
    {
        _ocis.On(HttpMethod.Post, "/graph/v1.0/groups", HttpStatusCode.Created, $$"""{ "id": "{{GroupId}}", "displayName": "Sales" }""");
        _ocis.On(HttpMethod.Patch, $"/graph/v1.0/groups/{GroupId}", HttpStatusCode.NoContent);

        var created = await _groups.CreateGroupAsync(new ScimGroup
        {
            DisplayName = "Sales",
            ExternalId = "entra-g",
            Members = [new() { Value = "u1" }, new() { Value = "u2" }, new() { Value = "u3" }],
        }, ScimRequestContext.None);

        Assert.Equal(GroupId, created.Id);
        Assert.Equal("entra-g", created.ExternalId);
        var patches = _ocis.Requests.Where(r => r.Method == "PATCH").ToList();
        Assert.Equal(2, patches.Count); // limit set to 2 in this test
        Assert.Contains("https://ocis.test/graph/v1.0/users/u1", patches[0].Body);
        Assert.Contains("members@odata.bind", patches[0].Body);
    }

    [Fact]
    public async Task ReplaceMembersComputesTheDelta()
    {
        _ocis.On(HttpMethod.Get, $"/graph/v1.0/groups/{GroupId}/members", HttpStatusCode.OK,
            """[ { "id": "keep" }, { "id": "drop" } ]""");
        _ocis.On(HttpMethod.Patch, $"/graph/v1.0/groups/{GroupId}", HttpStatusCode.NoContent);
        _ocis.On(HttpMethod.Delete, $"/graph/v1.0/groups/{GroupId}/members/drop/$ref", HttpStatusCode.NoContent);

        await _groups.UpdateGroupAsync(GroupId, new GroupChange { ReplaceMembers = ["keep", "new"] }, ScimRequestContext.None);

        var patch = _ocis.Requests.Single(r => r.Method == "PATCH");
        Assert.Contains("users/new", patch.Body);
        Assert.DoesNotContain("users/keep", patch.Body);
        Assert.Contains(_ocis.Requests, r => r.Method == "DELETE" && r.PathAndQuery.EndsWith("/members/drop/$ref"));
    }

    [Fact]
    public async Task RemovingANonMemberSucceeds()
    {
        _ocis.On(HttpMethod.Delete, $"/graph/v1.0/groups/{GroupId}/members/u9/$ref", HttpStatusCode.NotFound);
        var change = new GroupChange();
        change.RemoveMembers.Add("u9");
        await _groups.UpdateGroupAsync(GroupId, change, ScimRequestContext.None);
    }

    [Fact]
    public async Task RenameGroup()
    {
        _ocis.On(HttpMethod.Patch, $"/graph/v1.0/groups/{GroupId}", HttpStatusCode.NoContent);
        await _groups.UpdateGroupAsync(GroupId, new GroupChange { DisplayName = "Sales EMEA" }, ScimRequestContext.None);
        Assert.Equal("""{"displayName":"Sales EMEA"}""", _ocis.Requests.Single().Body);
    }
}
