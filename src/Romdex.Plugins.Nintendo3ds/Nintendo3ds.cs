using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Shared;

namespace Romdex.Plugins.Nintendo3ds;

/// <summary>Entry point for the Nintendo 3DS catalogue plugin.</summary>
public sealed class Nintendo3dsFactory : IPluginFactory
{
    public const string PluginId = "romdex.catalogue.nintendo3ds";

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "Nintendo 3DS titles",
        Version = "0.1.0",
        Type = PluginType.Catalogue,
        ContractVersion = ContractVersions.Catalogue.ToString(),
        Description = "Fills in 3DS games with their title IDs and product codes, from 3dsdb's list of cartridges and hax0kartik's lists of the eShop, "
                      + "and each game's latest update and its DLC, with their sizes and checksums, from the title metadata Nintendo's CDN gives every "
                      + "3DS. It reads only names, IDs, versions, sizes and checksums: never keys.",
        Homepage = "https://3dsdb.com",
        Access = new PluginAccess { Network = ["3dsdb.com", "raw.githubusercontent.com", "ccs.cdn.c.shop.nintendowifi.net"] },
        SettingsSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "everyDays": {
                  "type": "integer",
                  "default": 7,
                  "minimum": 1,
                  "maximum": 90,
                  "title": "Check every (days)",
                  "description": "How often the lists of titles are read again."
                },
                "askNintendo": {
                  "type": "boolean",
                  "default": true,
                  "title": "Ask Nintendo's CDN",
                  "description": "Whether to read each game's update and DLC from the title metadata Nintendo's CDN gives every 3DS. It's only served over plain HTTP."
                },
                "cartridgesUrl": {
                  "type": "string",
                  "default": "https://3dsdb.com/xml.php",
                  "title": "Cartridges address"
                },
                "eshopUrl": {
                  "type": "string",
                  "default": "https://raw.githubusercontent.com/hax0kartik/3dsdb/master/jsons",
                  "title": "eShop lists address"
                },
                "cdnUrl": {
                  "type": "string",
                  "default": "http://ccs.cdn.c.shop.nintendowifi.net/ccs/download",
                  "title": "CDN address"
                }
              }
            }
            """).RootElement,
    };

    public IPlugin Create(PluginContext context)
    {
        var settings = context.Settings;
        string Text(string name, string fallback) =>
            settings.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim().TrimEnd('/') : fallback;
        var days = settings.TryGetProperty("everyDays", out var d) && d.TryGetInt32(out var n) ? Math.Clamp(n, 1, 90) : 7;
        var ask = !settings.TryGetProperty("askNintendo", out var a) || a.ValueKind != JsonValueKind.False;
        return new Nintendo3ds(context.HttpClient, context.DataDirectory, Text("cartridgesUrl", "https://3dsdb.com/xml.php"),
            Text("eshopUrl", "https://raw.githubusercontent.com/hax0kartik/3dsdb/master/jsons"),
            ask ? Text("cdnUrl", "http://ccs.cdn.c.shop.nintendowifi.net/ccs/download") : null, TimeSpan.FromDays(days));
    }
}

/// <summary>
/// The 3DS's titles, by their title IDs: a game's is <c>00040000xxxxxxxx</c>, its update's <c>0004000Exxxxxxxx</c> and
/// its DLC's <c>0004008Cxxxxxxxx</c>, with the same low half. Games are read from 3dsdb's list of cartridges and
/// hax0kartik's lists of the eShop, once a week; a game's update and DLC from the title metadata (TMD) Nintendo's CDN
/// serves for each, which gives the latest version, and each content's size and SHA-256. Its product code, such as
/// <c>CTR-P-AGRE</c>, is its serial, as DATs give it.
/// </summary>
public sealed class Nintendo3ds(HttpClient http, string folder, string cartridgesUrl, string eshopUrl, string? cdnUrl, TimeSpan every)
    : ICataloguePlugin, ICatalogueAddOns, ICatalogueSerials
{
    /// <summary>The scheme of the 3DS's title IDs, upper-cased.</summary>
    public const string IdScheme = "3ds";

    public const string Platform = "3ds";

    private const ulong Game = 0x00040000UL << 32;
    private const ulong Update = 0x0004000EUL << 32;
    private const ulong Dlc = 0x0004008CUL << 32;
    private const ulong Low = 0xFFFFFFFFUL;

    private static readonly (string Eshop, string? Region)[] Eshops =
        [("US", CatalogueRegions.NorthAmerica), ("GB", CatalogueRegions.Europe), ("JP", CatalogueRegions.Japan), ("KR", CatalogueRegions.Korea), ("TW", CatalogueRegions.Asia)];

    private readonly ListFiles _files = new(http, folder, every);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Index? _index;

    public string Scheme => IdScheme;

    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var index = await IndexAsync(cancellationToken);
            return new HealthReport(HealthStatus.Healthy, $"{index.Games.Count:N0} games, read {index.Read:d MMM yyyy}.");
        }
        catch (CatalogueUnavailableException e)
        {
            return new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
    }

    public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguePlatform>>([new CataloguePlatform(Platform, "Nintendo 3DS", "3DS", ["New Nintendo 3DS"])]);

    public async Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
    {
        if (platformId != Platform)
            return new CataloguePage([], null);
        var games = (await IndexAsync(cancellationToken)).Games.Values.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        var from = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 0;
        const int size = 500;
        return new CataloguePage(games.Skip(from).Take(size).Select(ToGame).ToList(),
            from + size < games.Count ? (from + size).ToString(CultureInfo.InvariantCulture) : null);
    }

    public async Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken) =>
        Parse(gameId) is { } id && (await IndexAsync(cancellationToken)).Games.TryGetValue(Hex(Game | id & Low), out var title) ? ToGame(title) : null;

    public async Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        if (platformIds is { Count: > 0 } && !platformIds.Contains(Platform))
            return [];
        return ListNames.Search((await IndexAsync(cancellationToken)).Games.Values, t => t.Name, text, limit).Select(ToGame).ToList();
    }

    public async Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken)
    {
        var index = await IndexAsync(cancellationToken);
        // A title ID of the game's, its update's or its DLC's.
        if (Parse(serial) is { } id)
            return index.Games.TryGetValue(Hex(Game | id & Low), out var byId) ? [ToGame(byId)] : [];
        return CodeOf(serial) is { } code && index.ByCode.TryGetValue(code, out var byCode) ? byCode.Select(ToGame).ToList() : [];
    }

    public async Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken)
    {
        if (Parse(gameId) is not { } id)
            return [];
        var index = await IndexAsync(cancellationToken);
        var gameKey = Hex(Game | id & Low);
        if (!index.Games.TryGetValue(gameKey, out var game))
            return [];
        var update = Hex(Update | id & Low);
        var dlc = Hex(Dlc | id & Low);
        var addOns = new List<CatalogueGame>();
        // The versions the lists name, then the latest, as the CDN has it.
        foreach (var listed in index.Updates.GetValueOrDefault(update) ?? [])
            addOns.Add(UpdateOf(game, update, listed.Version, null, listed.Region));
        if (cdnUrl is not null)
        {
            if (await TmdAsync(update, cancellationToken) is { } latest && addOns.All(a => a.Version != Shown(latest.Version)))
                addOns.Add(UpdateOf(game, update, latest.Version, latest, null));
            if (await TmdAsync(dlc, cancellationToken) is { } content)
                addOns.Add(new CatalogueGame(dlc, $"{game.Name} DLC", CatalogueGameKind.Dlc, Releases(game, dlc), ParentId: gameKey,
                    Ids: new Dictionary<string, string> { ["3ds-title"] = dlc }, Version: Shown(content.Version), Files: content.Files));
        }
        return addOns;
    }

    private static CatalogueGame UpdateOf(Title game, string update, int version, Tmd? tmd, string? region) =>
        new($"{update}:v{version}", game.Name, CatalogueGameKind.Update,
            [new CatalogueRelease(Platform, region, Serial: update)], ParentId: game.Id,
            Ids: new Dictionary<string, string> { ["3ds-title"] = update }, Version: Shown(version), Files: tmd?.Files);

    /// <summary>
    /// A title's version as its TMD numbers it, such as <c>v1072</c>: the eShop's lists and the CDN agree on it, where a
    /// game's own name for an update, such as 1.2, is the maker's.
    /// </summary>
    internal static string Shown(int version) => $"v{version}";

    private static List<CatalogueRelease> Releases(Title title, string? serial = null) =>
        title.Releases.Count == 0
            ? [new CatalogueRelease(Platform, Serial: serial ?? title.Code)]
            : title.Releases.Select(r => new CatalogueRelease(Platform, r.Region, Serial: serial ?? r.Code ?? title.Code)).ToList();

    private static CatalogueGame ToGame(Title title) =>
        new(title.Id, title.Name, CatalogueGameKind.Game, Releases(title), Ids: new Dictionary<string, string> { ["3ds-title"] = title.Id });

    // ---- IDs ----

    private static ulong? Parse(string id)
    {
        var hex = string.Concat(id.Where(char.IsAsciiLetterOrDigit));
        return hex.Length == 16 && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) && v >> 48 == 0x0004 ? v : null;
    }

    private static string Hex(ulong id) => id.ToString("X16", CultureInfo.InvariantCulture);

    // A product code by its system and game code, as sources write it with and without its kind: CTR-P-AGRE and
    // CTR-AGRE are one cartridge.
    internal static string? CodeOf(string serial)
    {
        var plain = string.Concat(serial.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        return plain.Length >= 7 && (plain.StartsWith("CTR", StringComparison.Ordinal) || plain.StartsWith("KTR", StringComparison.Ordinal))
            ? plain[..3] + plain[^4..] : null;
    }

    // ---- Nintendo's CDN ----

    /// <summary>What a title's metadata says: its latest version, and each content's ID, size and hash.</summary>
    internal sealed record Tmd(int Version, IReadOnlyList<CatalogueFile> Files);

    private async Task<Tmd?> TmdAsync(string titleId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"{cdnUrl}/{titleId}/tmd", ct);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new CatalogueUnavailableException($"Nintendo's CDN answered {(int)response.StatusCode} for {titleId}");
        return ReadTmd(await response.Content.ReadAsByteArrayAsync(ct));
    }

    /// <summary>
    /// Reads a TMD, as the 3DS and Wii U have them: a signature of the size its type says, then a header with the title's
    /// version at 0x9C and its count of contents at 0x9E, 64 content info records, and a record for each content, with
    /// its ID, size and SHA-256. Null when it isn't one.
    /// </summary>
    internal static Tmd? ReadTmd(ReadOnlySpan<byte> tmd)
    {
        if (tmd.Length < 4)
            return null;
        var signature = BinaryPrimitives.ReadUInt32BigEndian(tmd) switch
        {
            0x10000 or 0x10003 => 0x200 + 0x3C,
            0x10001 or 0x10004 => 0x100 + 0x3C,
            0x10002 or 0x10005 => 0x3C + 0x40,
            _ => -1,
        };
        if (signature < 0)
            return null;
        var header = 4 + signature;
        const int headerSize = 0xC4, infoRecords = 64 * 0x24, chunkSize = 0x30;
        if (tmd.Length < header + headerSize)
            return null;
        var version = BinaryPrimitives.ReadUInt16BigEndian(tmd[(header + 0x9C)..]);
        var count = BinaryPrimitives.ReadUInt16BigEndian(tmd[(header + 0x9E)..]);
        var chunks = header + headerSize + infoRecords;
        if (tmd.Length < chunks + count * chunkSize)
            return null;
        var files = new List<CatalogueFile>();
        for (var i = 0; i < count; i++)
        {
            var chunk = tmd.Slice(chunks + i * chunkSize, chunkSize);
            var id = BinaryPrimitives.ReadUInt32BigEndian(chunk).ToString("x8", CultureInfo.InvariantCulture);
            var size = (long)BinaryPrimitives.ReadUInt64BigEndian(chunk[8..]);
            files.Add(new CatalogueFile(id, size, new Dictionary<string, string> { ["sha256"] = Convert.ToHexStringLower(chunk.Slice(16, 32)) }));
        }
        return new Tmd(version, files);
    }

    // ---- The lists ----

    private sealed record Release(string? Region, string? Code);

    private sealed record Title(string Id, string Name, string? Code, List<Release> Releases);

    private sealed record ListedUpdate(int Version, string? Region);

    private sealed record Kept(DateTime Read, List<Title> Games, Dictionary<string, List<ListedUpdate>> Updates);

    private sealed class Index(Kept kept)
    {
        public DateTime Read { get; } = kept.Read;
        public Dictionary<string, Title> Games { get; } = kept.Games.ToDictionary(t => t.Id, StringComparer.Ordinal);
        public Dictionary<string, List<ListedUpdate>> Updates { get; } = kept.Updates;
        public Dictionary<string, List<Title>> ByCode { get; } = kept.Games
            .SelectMany(g => g.Releases.Select(r => r.Code).Append(g.Code).OfType<string>().Select(CodeOf).OfType<string>().Distinct().Select(c => (Code: c, Game: g)))
            .GroupBy(x => x.Code).ToDictionary(x => x.Key, x => x.Select(y => y.Game).ToList(), StringComparer.Ordinal);
    }

    private const string IndexFile = "index.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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
            if (kept is null || DateTime.UtcNow - kept.Read >= every)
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

    // Reads the cartridges and the eShop's lists, then lets them go: only the index is kept.
    private async Task<Kept> ReadListsAsync(CancellationToken ct)
    {
        var games = new Dictionary<string, Title>(StringComparer.Ordinal);
        var updates = new Dictionary<string, List<ListedUpdate>>(StringComparer.Ordinal);

        void AddGame(ulong id, string name, string? code, string? region)
        {
            var key = Hex(id);
            if (!games.TryGetValue(key, out var title))
                games[key] = title = new Title(key, ListNames.Clean(name), code, []);
            if (title.Releases.All(r => r.Region != region || r.Code != code))
                title.Releases.Add(new Release(region, code));
        }

        void AddUpdate(ulong id, int version, string? region)
        {
            var key = Hex(id);
            if (!updates.TryGetValue(key, out var list))
                updates[key] = list = [];
            if (list.All(u => u.Version != version))
                list.Add(new ListedUpdate(version, region));
        }

        var cartridges = await _files.FetchAsync("cartridges.xml", cartridgesUrl, ct);
        try
        {
            foreach (var release in XDocument.Load(cartridges).Root?.Elements("release") ?? [])
            {
                // Only what's used: never the release's scene name or file name. A demo isn't a game, and the update a
                // cartridge carries is known by its version only from the eShop and the CDN.
                if (Parse((string?)release.Element("titleid") ?? "") is not { } id || (string?)release.Element("name") is not { Length: > 0 } name
                    || (string?)release.Element("type") == "2")
                    continue;
                var code = (string?)release.Element("serial") is { } serial && CodeOf(serial) is not null ? serial.Trim() : null;
                var region = RegionOf((string?)release.Element("region"));
                if (id >> 32 == Game >> 32)
                    AddGame(id, name, code, region);
            }
        }
        catch (System.Xml.XmlException e)
        {
            File.Delete(cartridges);
            throw new CatalogueUnavailableException($"3dsdb's list isn't one: {e.Message}", e);
        }
        File.Delete(cartridges);

        foreach (var (eshop, region) in Eshops)
        {
            var name = $"list_{eshop}.json";
            var path = await _files.FetchAsync(name, $"{eshopUrl}/{name}", ct);
            List<Dictionary<string, JsonElement>>? listed;
            try
            {
                await using var stream = File.OpenRead(path);
                listed = await JsonSerializer.DeserializeAsync<List<Dictionary<string, JsonElement>>>(stream, Json, ct);
            }
            catch (JsonException e)
            {
                File.Delete(path);
                throw new CatalogueUnavailableException($"{name} isn't a list of titles: {e.Message}", e);
            }
            File.Delete(path);
            foreach (var entry in listed ?? [])
            {
                string? Text(string key) => entry.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
                if (Parse(Text("TitleID") ?? "") is not { } id || Text("Name") is not { } title)
                    continue;
                if (id >> 32 == Game >> 32)
                    AddGame(id, title, Text("Product Code"), region);
                else if (id >> 32 == Update >> 32 && int.TryParse(Text("Version"), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                    AddUpdate(id, version, region);
            }
        }
        return new Kept(DateTime.UtcNow, games.Values.ToList(), updates);
    }

    private static string? RegionOf(string? region) => region?.ToUpperInvariant() switch
    {
        "USA" => CatalogueRegions.NorthAmerica,
        "JPN" => CatalogueRegions.Japan,
        "KOR" => CatalogueRegions.Korea,
        "CHN" => CatalogueRegions.China,
        "TWN" => CatalogueRegions.Asia,
        "WLD" or "ALL" => CatalogueRegions.Worldwide,
        null or "" => null,
        _ => CatalogueRegions.Europe,
    };
}
