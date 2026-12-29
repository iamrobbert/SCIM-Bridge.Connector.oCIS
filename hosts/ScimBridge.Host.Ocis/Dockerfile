# syntax=docker/dockerfile:1
# Build from the repository root, with a token for the package feed in SCIMBRIDGE_FEED_TOKEN:
#   docker build --secret id=feed_token,env=SCIMBRIDGE_FEED_TOKEN -f hosts/ScimBridge.Host.Ocis/Dockerfile -t scim-bridge-ocis .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json nuget.config ./
COPY src/ src/
COPY hosts/ScimBridge.Host.Ocis/ hosts/ScimBridge.Host.Ocis/
# The token is only there during this step; it does not end up in the image.
RUN --mount=type=secret,id=feed_token,env=SCIMBRIDGE_FEED_TOKEN \
    dotnet publish hosts/ScimBridge.Host.Ocis/ScimBridge.Host.Ocis.csproj -c Release -o /app --no-self-contained

# Chiseled image: no shell, no package manager, runs as non-root (uid 1654).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ScimBridge.Host.Ocis.dll"]
