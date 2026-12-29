using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge;

namespace ScimBridge.Connectors.Ocis.Tests;

/// <summary>The oCIS connector advertises only what it stores.</summary>
public sealed class OcisSchemaTests
{
    [Fact]
    public void DeclaresWhatOcisStoresAndNoRoles()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ocis:BaseUrl"] = "https://ocis.test",
            ["Ocis:Auth:Mode"] = "Basic",
            ["Ocis:Auth:Username"] = "admin",
            ["Ocis:Auth:Password"] = "secret",
            ["Scim:Auth:AllowAnonymous"] = "true",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddScimBridge(config).AddOcisConnector(config);
        using var sp = services.BuildServiceProvider();

        var schema = ((IScimSchemaSource)sp.GetRequiredService<IUserConnector>()).Schema;

        var attributes = schema.User.Schema.Attributes.Select(a => a.Name).ToList();
        Assert.Contains("userName", attributes);
        Assert.Contains("emails", attributes);
        Assert.DoesNotContain("roles", attributes);
        Assert.DoesNotContain("addresses", attributes);
        Assert.Equal(["familyName", "givenName"], schema.User.Schema.Attribute("name")!.SubAttributes.Select(s => s.Name));
        Assert.Empty(schema.User.Extensions);
        Assert.Equal(["displayName", "members"], schema.Group.Schema.Attributes.Select(a => a.Name));
    }
}
