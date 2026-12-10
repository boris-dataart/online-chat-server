# syntax=docker/dockerfile:1
# Build context is the repository root (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /repo

# Restore first for layer caching: only build/package metadata and project files.
COPY global.json nuget.config Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ChatServer.Shared/ChatServer.Shared.csproj src/ChatServer.Shared/
COPY src/ChatServer.Host/ChatServer.Host.csproj src/ChatServer.Host/
COPY src/Modules/Identity/ChatServer.Modules.Identity.csproj src/Modules/Identity/
COPY src/Modules/Social/ChatServer.Modules.Social.csproj src/Modules/Social/
COPY src/Modules/Rooms/ChatServer.Modules.Rooms.csproj src/Modules/Rooms/
COPY src/Modules/Messaging/ChatServer.Modules.Messaging.csproj src/Modules/Messaging/
COPY src/Modules/Attachments/ChatServer.Modules.Attachments.csproj src/Modules/Attachments/
COPY src/Modules/Presence/ChatServer.Modules.Presence.csproj src/Modules/Presence/
RUN dotnet restore src/ChatServer.Host/ChatServer.Host.csproj

COPY src/ src/
RUN dotnet publish src/ChatServer.Host/ChatServer.Host.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

# Attachment root (spec §3.4): a named volume is mounted here; owned by the non-root 'app' user.
RUN mkdir -p /var/lib/chatserver/attachments && chown -R app:app /var/lib/chatserver

COPY --from=build /app ./

USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    Attachments__RootPath=/var/lib/chatserver/attachments
EXPOSE 8080
ENTRYPOINT ["dotnet", "ChatServer.Host.dll"]
