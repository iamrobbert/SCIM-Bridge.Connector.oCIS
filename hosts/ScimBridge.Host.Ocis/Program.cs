using ScimBridge;
using ScimBridge.Connectors.Ocis;

// One image per target system: this host compiles in the oCIS connector.
var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true; // carries the CorrelationId on every line
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});

builder.Services
    .AddScimBridge(builder.Configuration)
    .AddOcisConnector(builder.Configuration);

return await builder.Build().RunScimBridgeAsync(args);
