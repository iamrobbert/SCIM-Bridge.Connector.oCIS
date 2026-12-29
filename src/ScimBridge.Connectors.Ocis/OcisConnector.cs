using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using ScimBridge;

namespace ScimBridge.Connectors.Ocis;

/// <summary>
/// Maps SCIM users and groups onto oCIS through LibreGraph. Stateless: oCIS ids are the SCIM ids,
/// and a user's externalId lives in oCIS's externalID attribute.
///
/// Roles are intentionally not handled: oCIS assigns them from the OIDC roles claim at login
/// (PROXY_ROLE_ASSIGNMENT_DRIVER=oidc). A SCIM "roles" attribute is accepted and ignored.
/// </summary>
internal sealed class OcisConnector(OcisGraphClient graph, IOptions<OcisOptions> options)
    : IUserConnector, IGroupConnector, IScimSchemaSource
{
    private OcisOptions Options => options.Value;

    /// <summary>
    /// Only what oCIS stores, as mapped in <see cref="OcisMapper"/> and listed in the README. No roles: oCIS
    /// assigns them from the OIDC roles claim. Other attributes Entra sends are accepted and ignored.
    /// </summary>
    public ScimConnectorSchema Schema { get; } = new(
        new ScimResourceSchema(ScimStandardSchemas.User.Only(
            "userName", "name.givenName", "name.familyName", "displayName", "active", "password", "emails", "groups", "externalId")),
        new ScimResourceSchema(ScimStandardSchemas.Group.Only("displayName", "members")));

    // ---------- Users ----------

    public async Task<ScimUser?> GetUserAsync(string id, ScimRequestContext context)
    {
        var user = await graph.GetAsync<OcisUser>($"users/{Uri.EscapeDataString(id)}?$expand=memberOf", context.CancellationToken);
        // oCIS resolves both ids and account names here; a SCIM id must match exactly.
        return user is not null && user.Id == id ? OcisMapper.ToScim(user) : null;
    }

    public async Task<IReadOnlyList<ScimUser>> QueryUsersAsync(ResourceQuery query, ScimRequestContext context)
    {
        var expand = query.IncludeMembers ? "?$expand=memberOf" : "";

        // Entra's matching query: userName eq "x". oCIS looks users up by account name directly.
        if (query.Filter.TryGetRequiredEquality("userName", out var userName))
        {
            var user = await graph.GetAsync<OcisUser>($"users/{Uri.EscapeDataString(userName)}{expand}", context.CancellationToken);
            return user is null ? [] : [OcisMapper.ToScim(user)];
        }

        if (query.Filter.TryGetRequiredEquality("id", out var id))
        {
            var user = await GetUserAsync(id, context);
            return user is null ? [] : [user];
        }

        // Anything else, including externalId eq "x" (oCIS cannot filter on externalID):
        // list everything and let the core apply the filter.
        var users = await graph.ListAsync<OcisUser>($"users{expand}", context.CancellationToken);
        return users.Select(OcisMapper.ToScim).ToList();
    }

    public async Task<ScimUser> CreateUserAsync(ScimUser user, ScimRequestContext context)
    {
        var body = OcisMapper.ToOcisCreate(user, Options);
        if (Options.SetRandomPassword)
        {
            body.PasswordProfile = new OcisPasswordProfile { Password = RandomPassword() };
        }

        var created = await graph.PostAsync<OcisUser>("users", body, context.CancellationToken);

        // oCIS creates users enabled; apply a disabled state Entra asked for in a second call.
        if (user.Active == false && created.AccountEnabled != false)
        {
            await graph.PatchAsync($"users/{Uri.EscapeDataString(created.Id!)}", new OcisUser { AccountEnabled = false }, context.CancellationToken);
            created.AccountEnabled = false;
        }

        var result = OcisMapper.ToScim(created);
        result.ExternalId ??= user.ExternalId;
        return result;
    }

    public async Task<ScimUser> UpdateUserAsync(string id, ScimUser current, ScimUser desired, ScimRequestContext context)
    {
        var changes = OcisMapper.ToOcisChanges(current, desired);
        if (changes is not null)
        {
            await graph.PatchAsync($"users/{Uri.EscapeDataString(id)}", changes, context.CancellationToken);
        }
        var updated = await GetUserAsync(id, context) ?? throw ScimException.NotFound("User", id);
        return updated;
    }

    public async Task DeleteUserAsync(string id, ScimRequestContext context) =>
        await graph.DeleteAsync($"users/{Uri.EscapeDataString(id)}", context.CancellationToken);

    // ---------- Groups ----------

    public async Task<ScimGroup?> GetGroupAsync(string id, bool includeMembers, ScimRequestContext context)
    {
        var group = await graph.GetAsync<OcisGroup>($"groups/{Uri.EscapeDataString(id)}{(includeMembers ? "?$expand=members" : "")}", context.CancellationToken);
        return group is null || group.Id != id ? null : OcisMapper.ToScim(group, includeMembers);
    }

    public async Task<IReadOnlyList<ScimGroup>> QueryGroupsAsync(ResourceQuery query, ScimRequestContext context)
    {
        var parameters = new List<string>();
        if (query.IncludeMembers) parameters.Add("$expand=members");

        // Entra's matching query: displayName eq "x". oCIS has no exact lookup by name but can search;
        // the core then keeps only the exact match.
        if (query.Filter.TryGetRequiredEquality("displayName", out var name))
        {
            parameters.Add("$search=" + Uri.EscapeDataString($"\"{name}\""));
        }
        else if (query.Filter.TryGetRequiredEquality("id", out var id))
        {
            var group = await GetGroupAsync(id, query.IncludeMembers, context);
            return group is null ? [] : [group];
        }

        var path = "groups" + (parameters.Count > 0 ? "?" + string.Join("&", parameters) : "");
        var groups = await graph.ListAsync<OcisGroup>(path, context.CancellationToken);
        return groups.Select(g => OcisMapper.ToScim(g, query.IncludeMembers)).ToList();
    }

    public async Task<ScimGroup> CreateGroupAsync(ScimGroup group, ScimRequestContext context)
    {
        var created = await graph.PostAsync<OcisGroup>("groups", new OcisGroup { DisplayName = group.DisplayName }, context.CancellationToken);
        var members = (group.Members ?? []).Select(m => m.Value).OfType<string>().Distinct().ToList();
        await AddMembers(created.Id!, members, context.CancellationToken);

        var result = OcisMapper.ToScim(created, includeMembers: false);
        result.ExternalId = group.ExternalId; // echoed only: oCIS groups have nowhere to keep it
        result.Members = members.Select(m => new ScimReference { Value = m }).ToList();
        return result;
    }

    public async Task UpdateGroupAsync(string id, GroupChange change, ScimRequestContext context)
    {
        var path = $"groups/{Uri.EscapeDataString(id)}";
        if (change.DisplayName is not null)
        {
            await graph.PatchAsync(path, new OcisGroup { DisplayName = change.DisplayName }, context.CancellationToken);
        }

        var add = change.AddMembers.ToHashSet();
        var remove = change.RemoveMembers.ToHashSet();
        if (change.ReplaceMembers is not null)
        {
            var currentMembers = (await graph.GetAsync<List<OcisUser>>($"{path}/members", context.CancellationToken) ?? [])
                .Select(u => u.Id).OfType<string>().ToHashSet();
            var desired = change.ReplaceMembers.ToHashSet();
            add.UnionWith(desired.Except(currentMembers));
            remove.UnionWith(currentMembers.Except(desired));
        }

        await AddMembers(id, add.ToList(), context.CancellationToken);
        foreach (var member in remove)
        {
            // 404 means already not a member: fine for a retried request.
            await graph.DeleteAsync($"{path}/members/{Uri.EscapeDataString(member)}/$ref", context.CancellationToken);
        }
    }

    public async Task DeleteGroupAsync(string id, ScimRequestContext context) =>
        await graph.DeleteAsync($"groups/{Uri.EscapeDataString(id)}", context.CancellationToken);

    private async Task AddMembers(string groupId, IReadOnlyList<string> userIds, CancellationToken ct)
    {
        // oCIS skips users that are already members, so retries are harmless.
        var limit = Math.Max(1, Options.GroupMembersPatchLimit);
        for (var i = 0; i < userIds.Count; i += limit)
        {
            var batch = userIds.Skip(i).Take(limit)
                .Select(u => new Uri(graph.BaseAddress, $"{OcisGraphClient.GraphPrefix}users/{Uri.EscapeDataString(u)}").ToString())
                .ToList();
            await graph.PatchAsync($"groups/{Uri.EscapeDataString(groupId)}", new Dictionary<string, object> { ["members@odata.bind"] = batch }, ct);
        }
    }

    private static string RandomPassword()
    {
        // Mixed classes so it passes oCIS password policies; nobody ever uses it.
        const string chars = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!#%*+-=?";
        return "Aa1!" + RandomNumberGenerator.GetString(chars, 32);
    }
}
