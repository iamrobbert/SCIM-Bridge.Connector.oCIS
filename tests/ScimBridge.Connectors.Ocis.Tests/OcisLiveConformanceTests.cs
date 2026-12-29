using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge.TestKit;

namespace ScimBridge.Connectors.Ocis.Tests;

// Runs the shared conformance suite against a real oCIS test instance. Skipped unless Ocis__BaseUrl
// and the Ocis__Auth__* settings are set in the environment, e.g. for a Basic-auth test instance:
//   Ocis__BaseUrl=https://localhost:9200 Ocis__Auth__Mode=Basic Ocis__Auth__Username=admin Ocis__Auth__Password=admin
// The tests create scimtest.* users and scimtest-* groups and delete them afterwards.

internal static class LiveOcis
{
    public static bool Configured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Ocis__BaseUrl"));

    public static void SkipIfNotConfigured() =>
        Assert.SkipUnless(Configured, "Set Ocis__BaseUrl and Ocis__Auth__* to run the live oCIS conformance tests.");

    public static (IUserConnector, IGroupConnector) Create()
    {
        SkipIfNotConfigured();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Scim:Auth:AllowAnonymous"] = "true" })
            .AddEnvironmentVariables()
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddScimBridge(config).AddOcisConnector(config);
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IUserConnector>(), provider.GetRequiredService<IGroupConnector>());
    }
}

public class OcisLiveUserConformanceTests : UserConnectorConformanceTests
{
    protected override ValueTask<IUserConnector> CreateUserConnectorAsync() => ValueTask.FromResult(LiveOcis.Create().Item1);
}

public class OcisLiveGroupConformanceTests : GroupConnectorConformanceTests
{
    protected override ValueTask<(IUserConnector Users, IGroupConnector Groups)> CreateConnectorsAsync() =>
        ValueTask.FromResult(LiveOcis.Create());

    // oCIS groups have no externalId field.
    protected override bool StoresGroupExternalId => false;
}

public class OcisLiveEntraConformanceTests : EntraProvisioningConformanceTests
{
    protected override void SkipIfUnavailable() => LiveOcis.SkipIfNotConfigured();

    protected override void AddConnector(IScimBridgeBuilder builder, IConfiguration configuration) =>
        builder.AddOcisConnector(configuration);
}
