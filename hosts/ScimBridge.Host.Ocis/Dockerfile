# Build from the repository root:
#   docker build -f hosts/ScimBridge.Host.Ocis/Dockerfile -t scim-bridge-ocis .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/ src/
COPY hosts/ScimBridge.Host.Ocis/ hosts/ScimBridge.Host.Ocis/
RUN dotnet publish hosts/ScimBridge.Host.Ocis/ScimBridge.Host.Ocis.csproj -c Release -o /app --no-self-contained

# Chiseled image: no shell, no package manager, runs as non-root (uid 1654).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ScimBridge.Host.Ocis.dll"]
