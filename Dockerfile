FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props PocketPilot.sln ./
COPY src/ ./src/
RUN dotnet restore src/PocketPilot.Cli/PocketPilot.Cli.csproj
RUN dotnet publish src/PocketPilot.Cli/PocketPilot.Cli.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl git nodejs npm \
    && npm install -g @anthropic-ai/claude-code @openai/codex \
    && npm cache clean --force \
    && rm -rf /var/lib/apt/lists/*

# The base image already has an "ubuntu" user with uid 1000, which matches the typical
# desktop user, so bind-mounted host folders stay writable.
RUN mkdir -p /data /projects /home/ubuntu/.claude \
    && chown -R ubuntu:ubuntu /data /projects /home/ubuntu

ENV HOME=/home/ubuntu \
    CLAUDE_CONFIG_DIR=/home/ubuntu/.claude \
    AGENT_REMOTE_DATA=/data \
    ALLOWED_ROOTS=/projects \
    APPROVAL_PORT=8787 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

WORKDIR /app
COPY --from=build /app/publish ./

USER ubuntu
VOLUME ["/data", "/projects", "/home/ubuntu/.claude"]
ENTRYPOINT ["dotnet", "PocketPilot.dll"]
