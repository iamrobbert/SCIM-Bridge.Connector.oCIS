namespace ScimBridge.Connectors.Ocis;

public sealed class OcisOptions
{
    public const string SectionName = "Ocis";

    /// <summary>oCIS base URL, e.g. https://cloud.example.com (without /graph).</summary>
    public string BaseUrl { get; set; } = "";

    public OcisAuthOptions Auth { get; set; } = new();

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Store Entra's externalId in the user's oCIS externalID attribute. Needs an oCIS version whose
    /// Graph API knows externalID (8.0+); turn off for older versions, which reject unknown fields.
    /// </summary>
    public bool WriteExternalId { get; set; } = true;

    /// <summary>
    /// Give new users a random password. Users sign in through OIDC, but oCIS's built-in LDAP expects one.
    /// </summary>
    public bool SetRandomPassword { get; set; } = true;

    /// <summary>oCIS accepts at most this many members per PATCH (GRAPH_GROUP_MEMBERS_PATCH_LIMIT, default 20).</summary>
    public int GroupMembersPatchLimit { get; set; } = 20;
}

public enum OcisAuthMode
{
    /// <summary>Basic auth with an admin account. Needs PROXY_ENABLE_BASIC_AUTH=true on oCIS; test setups only.</summary>
    Basic,

    /// <summary>OAuth2 client credentials against the IdP oCIS trusts. The token's subject must map to an oCIS admin.</summary>
    ClientCredentials,

    /// <summary>A fixed access token supplied from outside (for example by a sidecar that refreshes it).</summary>
    StaticToken,
}

public sealed class OcisAuthOptions
{
    public OcisAuthMode Mode { get; set; } = OcisAuthMode.ClientCredentials;

    public string? Username { get; set; }
    public string? Password { get; set; }

    public string? TokenEndpoint { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? Scope { get; set; }

    public string? AccessToken { get; set; }
}
