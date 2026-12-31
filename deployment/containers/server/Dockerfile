# Server container image for RadPlan.Server (modular monolith host).
# Build context is the repository root:
#   docker build -f deployment/containers/server/Dockerfile -t radplan-server:local .
# Configuration and secrets are supplied at runtime (environment / mounted files); nothing
# environment-specific or secret is baked into the image.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore with pinned SDK (global.json) and repository-wide build properties (deterministic builds,
# warnings as errors) before copying application sources so dependency layers cache well.
COPY global.json Directory.Build.props RadPlanStudio.slnx ./
COPY src/ ./src/
COPY connectors/ ./connectors/
COPY apps/server/ ./apps/server/
RUN dotnet restore apps/server/RadPlan.Server.csproj \
    && dotnet publish apps/server/RadPlan.Server.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish ./

# Run as the non-root user supplied by the runtime image. Keep the default artifact
# directory writable by that user while leaving application binaries read-only to it.
RUN mkdir -p /app/data/artifacts && chown -R app:app /app/data

USER app
EXPOSE 8080

ENTRYPOINT ["dotnet", "RadPlan.Server.dll"]
