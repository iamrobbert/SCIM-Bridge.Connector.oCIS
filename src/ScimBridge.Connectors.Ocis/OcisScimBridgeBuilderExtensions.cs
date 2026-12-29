using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ScimBridge.Connectors.Ocis;

public static class OcisScimBridgeBuilderExtensions
{
    /// <summary>
    /// Adds the oCIS connector and its dependencies, configured from the "Ocis" section (Ocis__BaseUrl etc.).
    /// Equivalent to AddConnector&lt;OcisConnector&gt;() plus the HTTP client and options it needs.
    /// </summary>
    public static IScimBridgeBuilder AddOcisConnector(this IScimBridgeBuilder builder, IConfiguration configuration)
    {
        var services = builder.Services;
        services.AddOptions<OcisOptions>()
            .Bind(configuration.GetSection(OcisOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out _), "Ocis:BaseUrl must be an absolute URL")
            .Validate(o => o.Auth.Mode switch
            {
                OcisAuthMode.Basic => !string.IsNullOrEmpty(o.Auth.Username) && !string.IsNullOrEmpty(o.Auth.Password),
                OcisAuthMode.StaticToken => !string.IsNullOrEmpty(o.Auth.AccessToken),
                _ => !string.IsNullOrEmpty(o.Auth.TokenEndpoint) && !string.IsNullOrEmpty(o.Auth.ClientId) && !string.IsNullOrEmpty(o.Auth.ClientSecret),
            }, "Ocis:Auth is incomplete for the selected Mode")
            .ValidateOnStart();

        services.AddHttpClient(OcisAuthHandler.TokenClientName);
        services.AddSingleton<OcisTokenProvider>();
        services.AddTransient<OcisAuthHandler>();
        services.AddHttpClient<OcisGraphClient>((sp, http) =>
            {
                var o = sp.GetRequiredService<IOptions<OcisOptions>>().Value;
                http.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
                http.Timeout = o.Timeout;
            })
            .AddHttpMessageHandler<OcisAuthHandler>();

        return builder.AddConnector<OcisConnector>();
    }
}
