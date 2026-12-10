# The build is the same for every platform (the app is portable .NET), so it runs natively and only the runtime image differs.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Romdex.sln ./
COPY src/Romdex.Contracts/Romdex.Contracts.csproj src/Romdex.Contracts/
COPY src/Romdex.Client/Romdex.Client.csproj src/Romdex.Client/
COPY src/Romdex.Web/Romdex.Web.csproj src/Romdex.Web/
COPY src/Romdex.Plugins.DatFolder/Romdex.Plugins.DatFolder.csproj src/Romdex.Plugins.DatFolder/
COPY src/Romdex.Plugins.Redump/Romdex.Plugins.Redump.csproj src/Romdex.Plugins.Redump/
COPY src/Romdex.Plugins.Hasheous/Romdex.Plugins.Hasheous.csproj src/Romdex.Plugins.Hasheous/
COPY src/Romdex.Plugins.Wikipedia/Romdex.Plugins.Wikipedia.csproj src/Romdex.Plugins.Wikipedia/
COPY src/Romdex.Plugins.Libretro/Romdex.Plugins.Libretro.csproj src/Romdex.Plugins.Libretro/
COPY src/Romdex.Plugins.TheGamesDb/Romdex.Plugins.TheGamesDb.csproj src/Romdex.Plugins.TheGamesDb/
COPY src/Romdex.Plugins.Igdb/Romdex.Plugins.Igdb.csproj src/Romdex.Plugins.Igdb/
COPY src/Romdex.Plugins.ScreenScraper/Romdex.Plugins.ScreenScraper.csproj src/Romdex.Plugins.ScreenScraper/
COPY src/Romdex.Plugins.Romm/Romdex.Plugins.Romm.csproj src/Romdex.Plugins.Romm/
COPY src/Romdex.Plugins.EmulatorJs/Romdex.Plugins.EmulatorJs.csproj src/Romdex.Plugins.EmulatorJs/
COPY src/Romdex.Plugins.Titledb/Romdex.Plugins.Titledb.csproj src/Romdex.Plugins.Titledb/
COPY src/Romdex.Plugins.PlayStation/Romdex.Plugins.PlayStation.csproj src/Romdex.Plugins.PlayStation/
COPY src/Romdex.Plugins.Nintendo3ds/Romdex.Plugins.Nintendo3ds.csproj src/Romdex.Plugins.Nintendo3ds/
COPY src/Romdex.Plugins.XboxUnity/Romdex.Plugins.XboxUnity.csproj src/Romdex.Plugins.XboxUnity/
COPY src/Romdex.Core/Romdex.Core.csproj src/Romdex.Core/
RUN dotnet restore src/Romdex.Core/Romdex.Core.csproj
COPY src/ src/
# The web app carries the user guide and changelog, for Settings → Help.
COPY docs/guide/ docs/guide/
COPY CHANGELOG.md ./
# Releases build with the tag's version; anything else keeps the one in Directory.Build.props.
# The commit, which the About page links to, is passed in too: .git isn't part of the build context.
ARG VERSION=""
ARG COMMIT=""
RUN dotnet publish src/Romdex.Core/Romdex.Core.csproj -c Release -o /app --no-restore \
    ${VERSION:+-p:Version=$VERSION} ${COMMIT:+-p:SourceRevisionId=$COMMIT}

FROM mcr.microsoft.com/dotnet/aspnet:10.0
LABEL org.opencontainers.image.title="Romdex" \
      org.opencontainers.image.description="Know what's in your game library, verified by hash, and keep it tidy." \
      org.opencontainers.image.source="https://github.com/dextrd/Romdex" \
      org.opencontainers.image.licenses="MIT"
WORKDIR /app
# Staging is shared with the igir worker and the retrievers, which run as other users. Whichever image first
# mounts a new volume sets its owner, so every image makes it writable by all, sticky so nobody removes another's jobs.
RUN mkdir -p /config /roms /dats /staging /plugins \
    && chown -R $APP_UID /config /plugins \
    && chmod 1777 /staging
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Romdex__DataPath=/config \
    Romdex__LibraryPath=/roms \
    Romdex__DatPath=/dats \
    Romdex__StagingPath=/staging \
    Romdex__PluginsPath=/plugins
EXPOSE 8080
VOLUME ["/config", "/staging"]
USER $APP_UID
ENTRYPOINT ["dotnet", "Romdex.Core.dll"]
