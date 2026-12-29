# SCIM Bridge oCIS connector

Lets Microsoft Entra ID provision users and groups into ownCloud Infinite Scale (oCIS), through its LibreGraph API. It is built on [SCIM Bridge](https://github.com/iamrobbert/SCIM-Bridge), which handles everything SCIM.

The connector is tested against a simulated oCIS, not yet against a real one.

## Attribute mapping

The mapping is fixed in code. To change what lands in an oCIS field, change what Entra sends in the SCIM attribute (Entra admin centre → the app → Provisioning → Attribute mapping).

| SCIM attribute | oCIS (LibreGraph) field | Notes |
|---|---|---|
| `id` | `id` | oCIS's own id |
| `userName` | `onPremisesSamAccountName` | The account name. Entra matches on it; oCIS looks it up directly |
| `externalId` | `externalID` | Set on create only (oCIS 8.0+, see `Ocis__WriteExternalId`) |
| `displayName` | `displayName` | When Entra sends none: given name + family name, else `name.formatted`, else `userName` |
| `name.givenName` | `givenName` | |
| `name.familyName` | `surname` | |
| `emails` (primary, else `work`, else first) `.value` | `mail` | Read back as one primary `work` email |
| `active` | `accountEnabled` | |
| `password` | `passwordProfile.password` | Not taken from Entra: a random one when `Ocis__SetRandomPassword` is on (users sign in through OIDC) |
| `groups` | `memberOf` | Read-only |
| Group `displayName` | Group `displayName` | Entra matches groups on it |
| Group `members` | Group `members` | Sent as add/remove deltas, at most `Ocis__GroupMembersPatchLimit` per request |

Everything else Entra sends (roles, phone numbers, addresses, title, enterprise and custom extension attributes) is accepted and ignored, and `/Schemas` lists only the attributes above. Clearing `mail`, `givenName` or `surname` in Entra does not clear it in oCIS, which ignores empty values on update.

- Groups: `displayName` and members. oCIS groups have no externalId field, which is fine as Entra matches groups by `displayName`.
- Run the live conformance suite against a test oCIS: `Ocis__BaseUrl=https://localhost:9200 Ocis__Auth__Mode=Basic Ocis__Auth__Username=admin Ocis__Auth__Password=admin dotnet test`.
- Roles are not provisioned. oCIS assigns them from the OIDC roles claim at login (`PROXY_ROLE_ASSIGNMENT_DRIVER=oidc`). A SCIM `roles` attribute is accepted and ignored.
- Keep `userName` as Entra's matching attribute: oCIS can look users up by account name directly, but cannot filter by `externalID`, so an externalId match lists every user.
- oCIS sets `externalID` only on create. Changing a user's externalId in Entra later is not written back.

## Signing in to oCIS

The bridge needs an oCIS identity with the Admin role. Pick one with `Ocis__Auth__Mode`:

| Mode | Use when |
|---|---|
| `ClientCredentials` | The IdP oCIS trusts can issue a client-credentials token whose subject oCIS maps to an admin user. |
| `StaticToken` | Something else (a sidecar, a job) keeps a valid access token in `Ocis__Auth__AccessToken`. |
| `Basic` | Test setups with `PROXY_ENABLE_BASIC_AUTH=true` on oCIS. |

## Settings

| Variable | Default | |
|---|---|---|
| `Ocis__BaseUrl` | | e.g. `https://cloud.example.com` |
| `Ocis__Auth__*` | | See [Signing in to oCIS](#signing-in-to-ocis). |
| `Ocis__WriteExternalId` | `true` | `false` for oCIS before 8.0. |
| `Ocis__SetRandomPassword` | `true` | New users get an unusable random password; they sign in with OIDC. |
| `Ocis__GroupMembersPatchLimit` | `20` | Match `GRAPH_GROUP_MEMBERS_PATCH_LIMIT` if you changed it. |

The `Scim__*` settings, including how Entra signs in to the bridge, are in the [configuration reference](https://github.com/iamrobbert/SCIM-Bridge/blob/main/docs/configuration.md). `deploy/.env.example` has a starting point.

## Run

```bash
cp deploy/.env.example deploy/.env   # and fill it in
docker build --secret id=feed_token,env=SCIMBRIDGE_FEED_TOKEN -f hosts/ScimBridge.Host.Ocis/Dockerfile -t scim-bridge-ocis .
docker run -p 8080:8080 --env-file deploy/.env scim-bridge-ocis
```

Then [connect Entra](https://github.com/iamrobbert/SCIM-Bridge/blob/main/docs/connecting-entra.md) to `https://<host>/scim/v2`.

## Develop

```bash
dotnet test    # the live oCIS tests are skipped unless Ocis__BaseUrl is set
```

| Path | What it is |
|---|---|
| `src/ScimBridge.Connectors.Ocis` | The connector. |
| `hosts/ScimBridge.Host.Ocis` | The container: Program.cs and Dockerfile. |
| `tests/ScimBridge.Connectors.Ocis.Tests` | Tests against a simulated oCIS, and the SCIM Bridge conformance tests against a live one. |

## Packages

The SCIM Bridge packages come from the feed in `nuget.config`, GitHub Packages, which needs a token to install:

- **On your machine and for `docker build`:** put a GitHub personal access token (classic) with the `read:packages` scope in the environment variable `SCIMBRIDGE_FEED_TOKEN`.
- **In GitHub Actions:** give this repository access in the settings of each `ScimBridge.*` package (Manage Actions access), or store such a token as the repository secret `SCIMBRIDGE_FEED_TOKEN`.

The version is `ScimBridgeVersion` in `Directory.Build.props`.
