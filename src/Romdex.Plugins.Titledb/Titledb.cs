using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Shared;

namespace Romdex.Plugins.Titledb;

/// <summary>Entry point for the titledb catalogue plugin.</summary>
public sealed class TitledbFactory : IPluginFactory
{
    public const string PluginId = "romdex.catalogue.titledb";

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "titledb",
        Version = "0.1.0",
        Type = PluginType.Catalogue,
        ContractVersion = ContractVersions.Catalogue.ToString(),
        Description = "Fills in the Switch games the core catalogue has with their title IDs, each update by version and date, and their DLC, from "
                      + "blawar's titledb, the list Switch tools share. It reads only names, IDs, versions, dates and sizes: never keys.",
        Homepage = "https://github.com/blawar/titledb",
        Access = new PluginAccess { Network = ["raw.githubusercontent.com"] },
        SettingsSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "regions": {
                  "type": "string",
                  "default": "US.en, GB.en, JP.ja",
                  "title": "eShops",
                  "description": "Which of titledb's eShop lists to read, as country.language, comma-separated: a game is known by its name in the first that has it. Each is up to 100 MB, read once a week."
                },
                "everyDays": {
                  "type": "integer",
                  "default": 7,
                  "minimum": 1,
                  "maximum": 90,
                  "title": "Check every (days)"
                },
                "baseUrl": {
                  "type": "string",
                  "default": "https://raw.githubusercontent.com/blawar/titledb/master",
                  "title": "Address",
                  "description": "Where titledb's lists are. Change it only to use a mirror."
                }
              }
            }
            """).RootElement,
    };

    public IPlugin Create(PluginContext context)
    {
        var settings = context.Settings;
        string Text(string name, string fallback) =>
            settings.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : fallback;
        var days = settings.TryGetProperty("everyDays", out var d) && d.TryGetInt32(out var n) ? Math.Clamp(n, 1, 90) : 7;
        var regions = Text("regions", "US.en, GB.en, JP.ja").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new Titledb(context.HttpClient, context.DataDirectory, Text("baseUrl", "https://raw.githubusercontent.com/blawar/titledb/master").TrimEnd('/'),
            regions, TimeSpan.FromDays(days));
    }
}

/// <summary>
/// titledb: every Switch title the eShops list, by its title ID, as the Switch's tools share it. A game is a base
/// title (its ID ends <c>000</c>); its update is the same ID ending <c>800</c>, one entry for each version; its DLC have
/// IDs a <c>1000</c> on, ending in their number. Read from titledb's lists, fetched into the plugin's folder once a week
/// and kept as a small index of what Romdex uses: never a title's key, which titledb lists too.
/// </summary>
public sealed class Titledb(HttpClient http, string folder, string baseUrl, IReadOnlyList<string> eshops, TimeSpan every)
    : ICataloguePlugin, ICatalogueAddOns, ICatalogueSerials
{
    /// <summary>The scheme of titledb's IDs: a base title's ID, upper-cased.</summary>
    public const string IdScheme = "titledb";

    /// <summary>The one platform titledb lists.</summary>
    public const string Switch = "switch";

    private const string IndexFile = "index.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private readonly ListFiles _files = new(http, folder, every);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Index? _index;

    public string Scheme => IdScheme;

    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var index = await IndexAsync(cancellationToken);
            return new HealthReport(HealthStatus.Healthy, $"{index.Games.Count:N0} games, {index.AddOns.Values.Sum(a => a.Count):N0} DLC, read {index.Read:d MMM yyyy}.");
        }
        catch (CatalogueUnavailableException e)
        {
            return new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
    }

    public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguePlatform>>([new CataloguePlatform(Switch, "Nintendo Switch", "Switch", ["NS"])]);

    public async Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
    {
        if (platformId != Switch)
            return new CataloguePage([], null);
        var index = await IndexAsync(cancellationToken);
        var from = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 0;
        const int size = 500;
        var page = index.Ordered.Skip(from).Take(size).Select(t => Game(t)).ToList();
        return new CataloguePage(page, from + size < index.Ordered.Count ? (from + size).ToString(CultureInfo.InvariantCulture) : null);
    }

    public async Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken) =>
        (await IndexAsync(cancellationToken)).Games.TryGetValue(gameId.ToUpperInvariant(), out var title) ? Game(title) : null;

    public async Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        if (platformIds is { Count: > 0 } && !platformIds.Contains(Switch))
            return [];
        var index = await IndexAsync(cancellationToken);
        return ListNames.Search(index.Ordered, t => t.Name, text, limit).Select(t => Game(t)).ToList();
    }

    public async Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken)
    {
        // Any title of the game's, its update or a DLC, finds the game.
        if (BaseOf(serial) is not { } id)
            return [];
        return (await IndexAsync(cancellationToken)).Games.TryGetValue(id, out var title) ? [Game(title)] : [];
    }

    public async Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken)
    {
        var index = await IndexAsync(cancellationToken);
        var id = gameId.ToUpperInvariant();
        if (!index.Games.TryGetValue(id, out var game))
            return [];
        var addOns = new List<CatalogueGame>();
        foreach (var dlc in index.AddOns.GetValueOrDefault(id) ?? [])
            addOns.Add(Game(dlc, CatalogueGameKind.Dlc, id));
        var update = UpdateOf(id);
        foreach (var (version, date) in index.Versions.GetValueOrDefault(id) ?? [])
        {
            var release = new CatalogueRelease(Switch, null, date, Serial: update);
            addOns.Add(new CatalogueGame($"{update}:{version}", game.Name, CatalogueGameKind.Update, [release], ParentId: id,
                Ids: new Dictionary<string, string> { ["switch-title"] = update }, Version: $"v{version}"));
        }
        return addOns;
    }

    private static CatalogueGame Game(Title title, CatalogueGameKind? kind = null, string? parent = null)
    {
        var releases = title.Releases.Count == 0
            ? [new CatalogueRelease(Switch, Serial: title.Id)]
            : title.Releases.Select(r => new CatalogueRelease(Switch, r.Region, r.Date, Serial: title.Id)).ToList();
        return new CatalogueGame(title.Id, title.Name, kind ?? (title.Demo ? CatalogueGameKind.Other : CatalogueGameKind.Game), releases, ParentId: parent,
            Ids: new Dictionary<string, string> { ["switch-title"] = title.Id },
            Files: title.Size is > 0 ? [new CatalogueFile(title.Id, title.Size)] : null);
    }

    // ---- Title IDs ----

    private static ulong? Parse(string id) =>
        id.Trim().Length == 16 && ulong.TryParse(id.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string Hex(ulong id) => id.ToString("X16", CultureInfo.InvariantCulture);

    /// <summary>The base title of a title ID: its own for a game, the game's for its update or a DLC.</summary>
    internal static string? BaseOf(string id) => Parse(id) is { } v ? Hex(v & ~0x1FFFUL) : null;

    private static bool IsBase(ulong id) => (id & 0x1FFF) == 0;

    private static bool IsDlc(ulong id) => (id & 0x1000) != 0;

    private static string UpdateOf(string baseId) => Hex(Parse(baseId)!.Value | 0x800);

    // ---- The index ----

    private sealed record Release(string? Region, string? Date);

    private sealed record Title(string Id, string Name, List<Release> Releases, long? Size, bool Demo);

    /// <param name="Eshops">The eShops read, as the setting had them, so another choice reads them again.</param>
    /// <param name="Versions">Each game's update versions, by its base title ID, oldest first, with when each came out.</param>
    private sealed record Kept(string Eshops, DateTime Read, List<Title> Titles, Dictionary<string, List<KeyValuePair<long, string>>> Versions);

    private sealed class Index(Kept kept)
    {
        public DateTime Read { get; } = kept.Read;
        public Dictionary<string, Title> Games { get; } = kept.Titles.Where(t => Parse(t.Id) is { } v && IsBase(v)).ToDictionary(t => t.Id, StringComparer.Ordinal);
        public List<Title> Ordered => field ??= Games.Values.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        public Dictionary<string, List<Title>> AddOns { get; } = kept.Titles.Where(t => Parse(t.Id) is { } v && IsDlc(v))
            .GroupBy(t => BaseOf(t.Id)!).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        public Dictionary<string, List<KeyValuePair<long, string>>> Versions { get; } = kept.Versions;
    }

    // What's read of each title in an eShop's list: never its key, nor anything else Romdex doesn't use.
    private sealed record Listed(string? Id, string? Name, int? ReleaseDate, long? Size, bool? IsDemo);

    private string Eshops => string.Join(",", eshops);

    private async Task<Index> IndexAsync(CancellationToken ct)
    {
        if (_index is { } index && DateTime.UtcNow - index.Read < every)
            return index;
        await _lock.WaitAsync(ct);
        try
        {
            if (_index is { } again && DateTime.UtcNow - again.Read < every)
                return again;
            var path = _files.PathOf(IndexFile);
            Kept? kept = null;
            if (File.Exists(path))
            {
                await using var stream = File.OpenRead(path);
                kept = await JsonSerializer.DeserializeAsync<Kept>(stream, Json, ct);
            }
            if (kept is null || kept.Eshops != Eshops || DateTime.UtcNow - kept.Read >= every)
            {
                try
                {
                    kept = await ReadListsAsync(ct);
                    Directory.CreateDirectory(folder);
                    await using (var to = File.Create(path + ".part"))
                        await JsonSerializer.SerializeAsync(to, kept, Json, ct);
                    File.Move(path + ".part", path, overwrite: true);
                }
                catch (CatalogueUnavailableException) when (kept is not null)
                {
                    // What was read before stands; tried again in an hour.
                    kept = kept with { Read = DateTime.UtcNow - every + TimeSpan.FromHours(1) };
                }
            }
            return _index = new Index(kept);
        }
        finally
        {
            _lock.Release();
        }
    }

    // Reads each eShop's list and the list of versions, then lets the big lists go: only the index is kept.
    private async Task<Kept> ReadListsAsync(CancellationToken ct)
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal);
        foreach (var eshop in eshops)
        {
            var region = RegionOf(eshop);
            var name = $"{eshop}.json";
            var path = await _files.FetchAsync(name, $"{baseUrl}/{Uri.EscapeDataString(name)}", ct);
            Dictionary<string, Listed>? listed;
            try
            {
                await using var stream = File.OpenRead(path);
                listed = await JsonSerializer.DeserializeAsync<Dictionary<string, Listed>>(stream, Json, ct);
            }
            catch (JsonException e)
            {
                File.Delete(path);
                throw new CatalogueUnavailableException($"titledb's {name} isn't a list of titles: {e.Message}", e);
            }
            foreach (var entry in (listed ?? []).Values)
            {
                if (entry.Id is null || Parse(entry.Id) is not { } v || (v & 0xFFF) == 0x800 || entry.Name is not { Length: > 0 } title)
                    continue;
                var id = Hex(v);
                var date = entry.ReleaseDate is { } d && DateTime.TryParseExact(d.ToString(CultureInfo.InvariantCulture), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
                if (!titles.TryGetValue(id, out var kept))
                    titles[id] = kept = new Title(id, ListNames.Clean(title), [], entry.Size, entry.IsDemo == true);
                if (kept.Releases.All(r => r.Region != region))
                    kept.Releases.Add(new Release(region, date));
            }
            // The big list isn't needed again until it's next read: only the index is kept.
            File.Delete(path);
        }

        var versionsPath = await _files.FetchAsync("versions.json", $"{baseUrl}/versions.json", ct);
        Dictionary<string, Dictionary<string, string>>? listedVersions;
        await using (var stream = File.OpenRead(versionsPath))
            listedVersions = await JsonSerializer.DeserializeAsync<Dictionary<string, Dictionary<string, string>>>(stream, Json, ct);
        File.Delete(versionsPath);
        var versions = new Dictionary<string, SortedDictionary<long, string>>(StringComparer.Ordinal);
        foreach (var (titleId, byVersion) in listedVersions ?? [])
        {
            // Versions are listed by the game's ID, now and then by its update's: both are the game's. A DLC's aren't kept.
            if (Parse(titleId) is not { } v || IsDlc(v) || BaseOf(titleId) is not { } game)
                continue;
            if (!versions.TryGetValue(game, out var list))
                versions[game] = list = [];
            foreach (var (version, date) in byVersion)
                if (long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                    list.TryAdd(number, date);
        }
        return new Kept(Eshops, DateTime.UtcNow, titles.Values.ToList(),
            versions.ToDictionary(v => v.Key, v => v.Value.ToList(), StringComparer.Ordinal));
    }

    // The region of an eShop, by its country: the coarser regions catalogues give.
    internal static string? RegionOf(string eshop) => eshop.Split('.')[0].ToUpperInvariant() switch
    {
        "US" or "CA" or "MX" => CatalogueRegions.NorthAmerica,
        "JP" => CatalogueRegions.Japan,
        "AU" => CatalogueRegions.Australia,
        "NZ" => CatalogueRegions.NewZealand,
        "KR" => CatalogueRegions.Korea,
        "CN" => CatalogueRegions.China,
        "HK" or "TW" => CatalogueRegions.Asia,
        "BR" => CatalogueRegions.Brazil,
        "AR" or "CL" or "CO" or "PE" => null,
        _ => CatalogueRegions.Europe,
    };
}
