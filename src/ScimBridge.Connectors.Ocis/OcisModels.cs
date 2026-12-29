using System.Text.Json.Serialization;

namespace ScimBridge.Connectors.Ocis;

// LibreGraph shapes, limited to what the connector uses. oCIS rejects unknown fields on write,
// so these are serialized with nulls omitted and only known property names.

internal sealed class OcisUser
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("onPremisesSamAccountName")] public string? OnPremisesSamAccountName { get; set; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
    [JsonPropertyName("mail")] public string? Mail { get; set; }
    [JsonPropertyName("givenName")] public string? GivenName { get; set; }
    [JsonPropertyName("surname")] public string? Surname { get; set; }
    [JsonPropertyName("accountEnabled")] public bool? AccountEnabled { get; set; }
    [JsonPropertyName("externalID")] public string? ExternalId { get; set; }
    [JsonPropertyName("passwordProfile")] public OcisPasswordProfile? PasswordProfile { get; set; }
    [JsonPropertyName("memberOf")] public List<OcisGroup>? MemberOf { get; set; }
}

internal sealed class OcisPasswordProfile
{
    [JsonPropertyName("password")] public string? Password { get; set; }
}

internal sealed class OcisGroup
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("members")] public List<OcisUser>? Members { get; set; }
}

internal sealed class OcisCollection<T>
{
    [JsonPropertyName("value")] public List<T> Value { get; set; } = [];
    [JsonPropertyName("@odata.nextLink")] public string? NextLink { get; set; }
}

internal sealed class OcisErrorBody
{
    [JsonPropertyName("error")] public OcisError? Error { get; set; }
}

internal sealed class OcisError
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}
