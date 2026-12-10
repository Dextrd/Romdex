using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Plugins.Igdb;

/// <summary>Entry point for the IGDB catalogue plugin.</summary>
public sealed class IgdbFactory : IPluginFactory
{
    public const string PluginId = "romdex.catalogue.igdb";

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "IGDB",
        Version = "0.3.0",
        Type = PluginType.Catalogue,
        ContractVersion = ContractVersions.Catalogue.ToString(),
        Description = "Lists the games IGDB has on each of your platforms, with where and when each came out, its other names, its cover and its screenshots. It needs a Twitch "
                      + "developer app of your own: any Twitch account with two-factor authentication on can make one, for free, for "
                      + "non-commercial use. Data from IGDB.com.",
        Homepage = "https://www.igdb.com",
        Access = new PluginAccess { Network = ["api.igdb.com", "id.twitch.tv", "images.igdb.com"] },
        // IGDB allows four requests a second for each app.
        MaxRequestsPerSecond = 4,
        SettingsSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "required": ["clientId", "clientSecret"],
              "properties": {
                "clientId": {
                  "type": "string",
                  "title": "Client ID",
                  "description": "Your Twitch app's client ID: register an app at dev.twitch.tv/console, with http://localhost as its redirect URL."
                },
                "clientSecret": {
                  "type": "string",
                  "writeOnly": true,
                  "title": "Client secret",
                  "description": "Your Twitch app's client secret, from the same page. Romdex uses it only to ask Twitch for access to IGDB."
                },
                "apiUrl": {
                  "type": "string",
                  "default": "https://api.igdb.com/v4",
                  "title": "API address",
                  "description": "Where IGDB's API is. Change it only to use a mirror."
                },
                "tokenUrl": {
                  "type": "string",
                  "default": "https://id.twitch.tv/oauth2/token",
                  "title": "Token address",
                  "description": "Where Twitch gives out access. Change it only to use a mirror."
                }
              }
            }
            """).RootElement,
    };

    public IPlugin Create(PluginContext context)
    {
        string? Text(string name) => context.Settings.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
        return new Igdb(context.HttpClient, Text("clientId") ?? "", Text("clientSecret") ?? "",
            (Text("apiUrl") ?? "https://api.igdb.com/v4").TrimEnd('/'), Text("tokenUrl") ?? "https://id.twitch.tv/oauth2/token");
    }
}

/// <summary>
/// IGDB, the Internet Game Database: every game, on every platform, with its releases by region. Asked in its query
/// language, Apicalypse, with an app access token Twitch gives for the app's client ID and secret, kept until it runs
/// out. The names IGDB gives its kinds of game, regions, release statuses and date formats are read once, as they're
/// its own lists, not answers.
/// </summary>
public sealed class Igdb(HttpClient http, string clientId, string clientSecret, string apiUrl, string tokenUrl) : ICataloguePlugin, ICatalogueAddOns
{
    /// <summary>The scheme of IGDB's IDs.</summary>
    public const string IdScheme = "igdb";

    /// <summary>The scheme of IGDB's names for games in its addresses, such as <c>super-mario-world</c>, as Hasheous gives them too.</summary>
    public const string SlugScheme = "igdb-slug";

    /// <summary>The most IGDB answers with at once.</summary>
    public const int PageSize = 500;

    private const string GameFields =
        "fields id,name,slug,game_type,category,parent_game,version_parent,updated_at,platforms,alternative_names.name,alternative_names.comment,"
        + "release_dates.platform,release_dates.date,release_dates.y,release_dates.m,release_dates.date_format,release_dates.category,release_dates.human,"
        + "release_dates.release_region,release_dates.region,release_dates.status,cover.image_id,screenshots.image_id;";

    private readonly SemaphoreSlim _lock = new(1, 1);

    // IGDB takes four requests a second from an app: each waits its turn, at least this long after the last, whichever
    // instance of the plugin sends it. One IGDB turns away as too many is sent again, a little later, a few times.
    private static readonly SemaphoreSlim Pace = new(1, 1);
    private static DateTimeOffset _lastSent = DateTimeOffset.MinValue;
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(260);
    private const int BusyRetries = 3;
    private (string Token, DateTimeOffset Until)? _token;
    private Lists? _lists;

    public string Scheme => IdScheme;

    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (clientId.Length == 0 || clientSecret.Length == 0)
            return new HealthReport(HealthStatus.Unhealthy, "Add your Twitch app's client ID and secret in this plugin's settings.");
        try
        {
            await QueryAsync("platforms", "fields id; limit 1;", cancellationToken);
            return HealthReport.Healthy();
        }
        catch (Exception e) when (e is HttpRequestException or CatalogueUnavailableException or IgdbException)
        {
            return new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
    }

    public async Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken)
    {
        var platforms = new List<CataloguePlatform>();
        for (var offset = 0; ; offset += PageSize)
        {
            var page = await QueryAsync("platforms", $"fields id,name,abbreviation,alternative_name; sort id asc; limit {PageSize}; offset {offset};", cancellationToken);
            foreach (var p in page.EnumerateArray())
            {
                var also = String(p, "alternative_name") is { } alternative
                    ? alternative.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : [];
                platforms.Add(new CataloguePlatform(Id(p), String(p, "name") ?? Id(p), String(p, "abbreviation"), also));
            }
            if (page.GetArrayLength() < PageSize)
                return platforms;
        }
    }

    public async Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
    {
        // Paged by ID rather than by offset, so a game added while the pages are read can't shift the rest.
        var where = new StringBuilder($"platforms = ({Number(platformId)})");
        if (changedSince is { } since)
            where.Append($" & updated_at > {since.ToUnixTimeSeconds()}");
        if (cursor is not null)
            where.Append($" & id > {Number(cursor)}");
        var page = await QueryAsync("games", $"{GameFields} where {where}; sort id asc; limit {PageSize};", cancellationToken);
        var lists = await ListsAsync(cancellationToken);
        var games = page.EnumerateArray().Select(g => Game(g, lists)).ToList();
        return new CataloguePage(games, games.Count < PageSize ? null : games[^1].Id);
    }

    public async Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken)
    {
        if (!long.TryParse(gameId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return null;
        var page = await QueryAsync("games", $"{GameFields} where id = {id};", cancellationToken);
        var lists = await ListsAsync(cancellationToken);
        return page.EnumerateArray().Select(g => Game(g, lists)).FirstOrDefault();
    }

    public async Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        var query = Quote(text);
        if (query.Length <= 2)
            return [];
        var where = platformIds is not { Count: > 0 } ? "" : $" where platforms = ({string.Join(",", platformIds.Select(Number))});";
        var page = await QueryAsync("games", $"search {query}; {GameFields}{where} limit {Math.Clamp(limit, 1, PageSize)};", cancellationToken);
        var lists = await ListsAsync(cancellationToken);
        return page.EnumerateArray().Select(g => Game(g, lists)).ToList();
    }

    /// <summary>
    /// A game's DLC, expansions, packs, episodes, seasons and updates: the games IGDB gives it as their parent. Not a
    /// standalone expansion, which is a game of its own.
    /// </summary>
    public async Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken)
    {
        if (!long.TryParse(gameId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return [];
        var page = await QueryAsync("games", $"{GameFields} where parent_game = {id}; sort id asc; limit {PageSize};", cancellationToken);
        var lists = await ListsAsync(cancellationToken);
        return page.EnumerateArray().Select(g => Game(g, lists))
            .Where(g => g.Kind is CatalogueGameKind.Dlc or CatalogueGameKind.Expansion or CatalogueGameKind.Pack or CatalogueGameKind.Episode
                or CatalogueGameKind.Season or CatalogueGameKind.Update or CatalogueGameKind.Mod)
            .Select(g => g with { ParentId = gameId })
            .ToList();
    }

    private CatalogueGame Game(JsonElement g, Lists lists)
    {
        var releases = new List<CatalogueRelease>();
        if (g.TryGetProperty("release_dates", out var dates))
            foreach (var d in dates.EnumerateArray())
            {
                if (Reference(d, "platform") is not { } platform)
                    continue;
                var region = Reference(d, "release_region") is { } r ? lists.Regions.GetValueOrDefault(r)
                    : Reference(d, "region") is { } old ? OldRegions.GetValueOrDefault(old) : null;
                var status = Reference(d, "status") is { } s && lists.Statuses.TryGetValue(s, out var known) ? known : CatalogueReleaseStatus.Released;
                var release = new CatalogueRelease(platform.ToString(CultureInfo.InvariantCulture), region, Date(d, lists), status);
                if (!releases.Contains(release))
                    releases.Add(release);
            }
        // A platform it's on without a date of its own still counts.
        if (g.TryGetProperty("platforms", out var platforms))
            foreach (var p in platforms.EnumerateArray())
                if (p.ValueKind == JsonValueKind.Number && p.GetInt64().ToString(CultureInfo.InvariantCulture) is var platform
                    && releases.All(r => r.PlatformId != platform))
                    releases.Add(new CatalogueRelease(platform));

        var names = new List<CatalogueName>();
        if (g.TryGetProperty("alternative_names", out var alternatives))
            foreach (var a in alternatives.EnumerateArray())
                if (String(a, "name") is { } name)
                    names.Add(new CatalogueName(name, String(a, "comment")));

        var kind = Reference(g, "game_type") is { } type ? lists.Kinds.GetValueOrDefault(type, CatalogueGameKind.Other)
            : Reference(g, "category") is { } category ? OldKinds.GetValueOrDefault(category, CatalogueGameKind.Other)
            : CatalogueGameKind.Game;
        var id = Id(g);
        var ids = new Dictionary<string, string> { [IdScheme] = id };
        if (String(g, "slug") is { } slug)
            ids[SlugScheme] = slug;
        DateTimeOffset? changed = g.TryGetProperty("updated_at", out var updated) && updated.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeSeconds(updated.GetInt64())
            : null;
        return new CatalogueGame(id, String(g, "name") ?? id, kind, releases, names,
            Reference(g, "parent_game")?.ToString(CultureInfo.InvariantCulture), Reference(g, "version_parent")?.ToString(CultureInfo.InvariantCulture),
            ids, changed, Cover(g), Screenshots(g));
    }

    /// <summary>Where IGDB serves its images, by their IDs and a size.</summary>
    public const string ImageUrl = "https://images.igdb.com/igdb/image/upload";

    // Its cover at IGDB's cover size (264 by 374), by the image's ID.
    private static string? Cover(JsonElement g) =>
        g.TryGetProperty("cover", out var cover) && cover.ValueKind == JsonValueKind.Object && String(cover, "image_id") is { Length: > 0 } image
            ? $"{ImageUrl}/t_cover_big/{Uri.EscapeDataString(image)}.jpg"
            : null;

    // Its screenshots at IGDB's big screenshot size (889 by 500), by their images' IDs.
    private static IReadOnlyList<string> Screenshots(JsonElement g) =>
        g.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array
            ? shots.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object).Select(s => String(s, "image_id")).OfType<string>().Where(i => i.Length > 0)
                .Select(i => $"{ImageUrl}/t_screenshot_big/{Uri.EscapeDataString(i)}.jpg").ToList()
            : [];

    // As precisely as its format says: a date in a quarter, or one only of its year, is its year. Many of IGDB's older
    // dates have no format, or one of its old codes only, so the date IGDB writes for people, such as Sep 17, 2002,
    // says how precise it is when the format doesn't.
    private static string? Date(JsonElement d, Lists lists)
    {
        var format = (Reference(d, "date_format") is { } f ? lists.Formats.GetValueOrDefault(f) : null)
                     ?? (Reference(d, "category") is { } c ? OldFormats.GetValueOrDefault(c) : null);
        var precision = Precision(format) ?? Precision(String(d, "human"));
        var year = Reference(d, "y");
        if (precision == DatePrecision.None || year is null or < 1950)
            return null;
        var month = Reference(d, "m");
        if (precision == DatePrecision.Day && Reference(d, "date") is { } stamp)
            return DateTimeOffset.FromUnixTimeSeconds(stamp).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (precision is DatePrecision.Month or DatePrecision.Day && month is >= 1 and <= 12)
            return $"{year:D4}-{month:D2}";
        return year.Value.ToString("D4", CultureInfo.InvariantCulture);
    }

    private enum DatePrecision { None, Year, Month, Day }

    // From a format, such as YYYYMMMMDD, or a date as IGDB writes it for people, such as Sep 17, 2002, Sep 2002,
    // Q3 2002, 2002 or TBD. Null when it says nothing.
    private static DatePrecision? Precision(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim().ToUpperInvariant();
        if (t.Contains("TBD", StringComparison.Ordinal))
            return DatePrecision.None;
        if (t.Contains('Q'))
            return DatePrecision.Year;
        if (t.StartsWith("YYYY", StringComparison.Ordinal))
            return t.Contains("DD", StringComparison.Ordinal) ? DatePrecision.Day : t.Contains("MM", StringComparison.Ordinal) ? DatePrecision.Month : DatePrecision.Year;
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Z]{3,9}\.? \d{1,2}, \d{4}$"))
            return DatePrecision.Day;
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Z]{3,9}\.? \d{4}$"))
            return DatePrecision.Month;
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d{4}$"))
            return DatePrecision.Year;
        return null;
    }

    private static readonly Dictionary<string, CatalogueGameKind> KindNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["main game"] = CatalogueGameKind.Game, ["dlc"] = CatalogueGameKind.Dlc, ["dlc addon"] = CatalogueGameKind.Dlc,
        ["expansion"] = CatalogueGameKind.Expansion, ["bundle"] = CatalogueGameKind.Bundle,
        ["standalone expansion"] = CatalogueGameKind.StandaloneExpansion, ["mod"] = CatalogueGameKind.Mod, ["episode"] = CatalogueGameKind.Episode,
        ["season"] = CatalogueGameKind.Season, ["remake"] = CatalogueGameKind.Remake, ["remaster"] = CatalogueGameKind.Remaster,
        ["expanded game"] = CatalogueGameKind.ExpandedGame, ["port"] = CatalogueGameKind.Port, ["fork"] = CatalogueGameKind.Fork,
        ["pack"] = CatalogueGameKind.Pack, ["addon"] = CatalogueGameKind.Pack, ["update"] = CatalogueGameKind.Update,
    };

    private static readonly Dictionary<string, string> RegionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["europe"] = CatalogueRegions.Europe, ["north america"] = CatalogueRegions.NorthAmerica, ["australia"] = CatalogueRegions.Australia,
        ["new zealand"] = CatalogueRegions.NewZealand, ["japan"] = CatalogueRegions.Japan, ["china"] = CatalogueRegions.China,
        ["asia"] = CatalogueRegions.Asia, ["worldwide"] = CatalogueRegions.Worldwide, ["korea"] = CatalogueRegions.Korea,
        ["brazil"] = CatalogueRegions.Brazil,
    };

    private static readonly Dictionary<string, CatalogueReleaseStatus> StatusNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["full release"] = CatalogueReleaseStatus.Released, ["released"] = CatalogueReleaseStatus.Released,
        ["alpha"] = CatalogueReleaseStatus.Prerelease, ["beta"] = CatalogueReleaseStatus.Prerelease,
        ["early access"] = CatalogueReleaseStatus.EarlyAccess, ["offline"] = CatalogueReleaseStatus.Delisted,
        ["delisted"] = CatalogueReleaseStatus.Delisted, ["cancelled"] = CatalogueReleaseStatus.Cancelled,
        ["rumored"] = CatalogueReleaseStatus.Upcoming, ["upcoming"] = CatalogueReleaseStatus.Upcoming,
    };

    // The numbers IGDB gave these before they were lists of their own, which older entries may still carry.
    private static readonly Dictionary<long, CatalogueGameKind> OldKinds = new()
    {
        [0] = CatalogueGameKind.Game, [1] = CatalogueGameKind.Dlc, [2] = CatalogueGameKind.Expansion, [3] = CatalogueGameKind.Bundle,
        [4] = CatalogueGameKind.StandaloneExpansion, [5] = CatalogueGameKind.Mod, [6] = CatalogueGameKind.Episode, [7] = CatalogueGameKind.Season,
        [8] = CatalogueGameKind.Remake, [9] = CatalogueGameKind.Remaster, [10] = CatalogueGameKind.ExpandedGame, [11] = CatalogueGameKind.Port,
        [12] = CatalogueGameKind.Fork, [13] = CatalogueGameKind.Pack, [14] = CatalogueGameKind.Update,
    };

    private static readonly Dictionary<long, string> OldRegions = new()
    {
        [1] = CatalogueRegions.Europe, [2] = CatalogueRegions.NorthAmerica, [3] = CatalogueRegions.Australia, [4] = CatalogueRegions.NewZealand,
        [5] = CatalogueRegions.Japan, [6] = CatalogueRegions.China, [7] = CatalogueRegions.Asia, [8] = CatalogueRegions.Worldwide,
        [9] = CatalogueRegions.Korea, [10] = CatalogueRegions.Brazil,
    };

    private static readonly Dictionary<long, string> OldFormats = new()
    {
        [0] = "YYYYMMMMDD", [1] = "YYYYMMMM", [2] = "YYYY", [3] = "YYYYQ1", [4] = "YYYYQ2", [5] = "YYYYQ3", [6] = "YYYYQ4", [7] = "TBD",
    };

    /// <summary>IGDB's own lists: its kinds of game, regions, release statuses and date formats, by their IDs.</summary>
    private sealed record Lists(
        IReadOnlyDictionary<long, CatalogueGameKind> Kinds,
        IReadOnlyDictionary<long, string> Regions,
        IReadOnlyDictionary<long, CatalogueReleaseStatus> Statuses,
        IReadOnlyDictionary<long, string> Formats);

    private async Task<Lists> ListsAsync(CancellationToken ct)
    {
        if (_lists is { } lists)
            return lists;
        async Task<Dictionary<long, T>> Read<T>(string endpoint, string field, Func<string, T?> map) where T : notnull
        {
            var found = new Dictionary<long, T>();
            foreach (var e in (await QueryAsync(endpoint, $"fields id,{field}; limit {PageSize};", ct)).EnumerateArray())
                if (Reference(e, "id") is { } id && String(e, field) is { } name && map(name.Replace('_', ' ').Trim()) is { } value)
                    found[id] = value;
            return found;
        }
        return _lists = new Lists(
            await Read("game_types", "type", n => KindNames.TryGetValue(n, out var k) ? k : CatalogueGameKind.Other),
            await Read("release_date_regions", "region", n => RegionNames.GetValueOrDefault(n)),
            await Read("release_date_statuses", "name", n => StatusNames.TryGetValue(n, out var s) ? s : CatalogueReleaseStatus.Released),
            await Read("date_formats", "format", n => n.ToUpperInvariant()));
    }

    private async Task<JsonElement> QueryAsync(string endpoint, string body, CancellationToken ct)
    {
        var busy = 0;
        for (var attempt = 0; ; attempt++)
        {
            var token = await TokenAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{apiUrl}/{endpoint}")
            {
                Content = new StringContent(body, Encoding.UTF8, "text/plain"),
            };
            request.Headers.Add("Client-ID", clientId);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            await WaitTurnAsync(ct);
            using var response = await Send(request, ct);
            // A token Twitch took back before it ran out: ask for another, once.
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                _token = null;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests && busy++ < BusyRetries)
            {
                await Task.Delay(TimeSpan.FromSeconds(busy), ct);
                continue;
            }
            await Check(response, "IGDB", ct);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return json.RootElement.ValueKind == JsonValueKind.Array
                ? json.RootElement.Clone()
                : throw new IgdbException("IGDB answered with something other than a list.");
        }
    }

    // Waits until IGDB may be sent another request.
    private static async Task WaitTurnAsync(CancellationToken ct)
    {
        await Pace.WaitAsync(ct);
        try
        {
            var wait = _lastSent + Gap - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);
            _lastSent = DateTimeOffset.UtcNow;
        }
        finally
        {
            Pace.Release();
        }
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        if (clientId.Length == 0 || clientSecret.Length == 0)
            throw new IgdbException("Add your Twitch app's client ID and secret in this plugin's settings.");
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is { } held && held.Until > DateTimeOffset.UtcNow)
                return held.Token;
            using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId, ["client_secret"] = clientSecret, ["grant_type"] = "client_credentials",
                }),
            };
            using var response = await Send(request, ct);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new IgdbException("Twitch didn't accept the client ID and secret: check them in this plugin's settings.");
            await Check(response, "Twitch", ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var token = String(json.RootElement, "access_token") ?? throw new IgdbException("Twitch didn't give an access token.");
            var lasts = Reference(json.RootElement, "expires_in") ?? 3600;
            // Given up a minute early, so it never runs out in the middle of a request.
            _token = (token, DateTimeOffset.UtcNow.AddSeconds(Math.Max(lasts - 60, 0)));
            return token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new CatalogueUnavailableException($"Couldn't reach {request.RequestUri?.Host}: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new CatalogueUnavailableException($"{request.RequestUri?.Host} didn't answer in time.", e);
        }
    }

    private static async Task Check(HttpResponseMessage response, string who, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            throw new CatalogueUnavailableException($"{who} is busy ({(int)response.StatusCode}).");
        var detail = await response.Content.ReadAsStringAsync(ct);
        throw new IgdbException($"{who} refused the request ({(int)response.StatusCode}): {(detail.Length > 300 ? detail[..300] : detail)}");
    }

    private static string Id(JsonElement e) => Reference(e, "id")?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static long? Reference(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            // An expanded reference is an object with its ID.
            JsonValueKind.Object when v.TryGetProperty("id", out var id) && id.TryGetInt64(out var n) => n,
            _ => null,
        } : null;

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static long Number(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"'{id}' isn't an IGDB ID.", nameof(id));

    // Apicalypse strings are in double quotes, with backslashes before quotes and backslashes in them.
    private static string Quote(string text)
    {
        var clean = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? "\"\"" : "\"" + clean.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}

/// <summary>IGDB or Twitch refused a request, for a reason trying again won't fix, such as wrong credentials.</summary>
public sealed class IgdbException(string message) : Exception(message);
