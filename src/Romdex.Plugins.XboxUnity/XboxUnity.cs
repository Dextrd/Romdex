using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Plugins.XboxUnity;

/// <summary>Entry point for the Xbox Unity catalogue plugin.</summary>
public sealed class XboxUnityFactory : IPluginFactory
{
    public const string PluginId = "romdex.catalogue.xboxunity";

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "Xbox Unity",
        Version = "0.1.0",
        Type = PluginType.Catalogue,
        ContractVersion = ContractVersions.Catalogue.ToString(),
        Description = "Fills in Xbox 360 games with their title IDs and their title updates, each with its version, size and SHA-1, "
                      + "from Xbox Unity, which Aurora and FreeStyle Dash ask. It reads only names, IDs, versions, sizes and checksums.",
        Homepage = "https://xboxunity.net",
        Access = new PluginAccess { Network = ["xboxunity.net"] },
        SettingsSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "url": {
                  "type": "string",
                  "default": "https://xboxunity.net/Resources/Lib",
                  "title": "Address"
                }
              }
            }
            """).RootElement,
    };

    public IPlugin Create(PluginContext context)
    {
        var url = context.Settings.TryGetProperty("url", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s.Trim().TrimEnd('/') : "https://xboxunity.net/Resources/Lib";
        return new XboxUnity(context.HttpClient, url);
    }
}

/// <summary>
/// Xbox 360 games by their title IDs, as Xbox Unity has them, asked as each is looked up. A title ID is its publisher's
/// two letters and a number, so a disc's serial gives it: <c>MS-2022</c> is <c>4D5307E6</c>. A game's title updates are
/// listed for each of its discs' media IDs, with their versions, sizes and SHA-1s.
/// </summary>
public sealed class XboxUnity(HttpClient http, string url) : ICataloguePlugin, ICatalogueAddOns, ICatalogueSerials
{
    /// <summary>The scheme of Xbox 360 title IDs.</summary>
    public const string IdScheme = "xboxunity";

    public const string Platform = "x360";

    private readonly ConcurrentDictionary<string, CatalogueGame?> _games = new(StringComparer.Ordinal);

    public string Scheme => IdScheme;

    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var page = await ListAsync(0, 1, "", cancellationToken);
            return new HealthReport(HealthStatus.Healthy, $"{page.Count:N0} titles.");
        }
        catch (CatalogueUnavailableException e)
        {
            return new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
    }

    public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguePlatform>>([new CataloguePlatform(Platform, "Xbox 360", "X360", ["360"])]);

    public async Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
    {
        if (platformId != Platform)
            return new CataloguePage([], null);
        var page = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0;
        var listed = await ListAsync(page, 100, "", cancellationToken);
        return new CataloguePage(listed.Items.Select(Remember).ToList(),
            page + 1 < listed.Pages ? (page + 1).ToString(CultureInfo.InvariantCulture) : null);
    }

    public async Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken)
    {
        if (TitleId(gameId) is not { } id)
            return null;
        if (_games.TryGetValue(id, out var known))
            return known;
        var listed = await ListAsync(0, 10, id, cancellationToken);
        var game = listed.Items.Where(t => t.TitleId == id).Select(Remember).FirstOrDefault();
        _games[id] = game;
        return game;
    }

    public async Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        if (platformIds is { Count: > 0 } && !platformIds.Contains(Platform) || string.IsNullOrWhiteSpace(text))
            return [];
        var listed = await ListAsync(0, Math.Clamp(limit, 1, 100), text.Trim(), cancellationToken);
        return listed.Items.Select(Remember).Take(limit).ToList();
    }

    public async Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken) =>
        (TitleId(serial) ?? FromSerial(serial)) is { } id && await GetGameAsync(id, cancellationToken) is { } game ? [game] : [];

    public async Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken)
    {
        if (TitleId(gameId) is not { } id || await GetGameAsync(id, cancellationToken) is not { } game)
            return [];
        using var json = await GetJsonAsync($"{url}/TitleUpdateInfo.php?titleid={id}", cancellationToken);
        return ReadUpdates(json.RootElement, game);
    }

    /// <summary>
    /// A title's updates, one for each version, oldest first, with a file for each media ID it's made for: every disc
    /// and region of a game has its own build of an update.
    /// </summary>
    internal static IReadOnlyList<CatalogueGame> ReadUpdates(JsonElement root, CatalogueGame game)
    {
        var versions = new SortedDictionary<int, (List<CatalogueFile> Files, HashSet<string> Media, string? Date)>();
        if (!root.TryGetProperty("MediaIDS", out var media) || media.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var disc in media.EnumerateArray())
        {
            var mediaId = Text(disc, "MediaID");
            if (!disc.TryGetProperty("Updates", out var list) || list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var update in list.EnumerateArray())
            {
                if (Text(update, "TitleUpdateID") is not { } tu || !int.TryParse(Text(update, "Version"), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                    continue;
                if (!versions.TryGetValue(version, out var known))
                    versions[version] = known = ([], [], null);
                var name = mediaId is null ? $"TU {tu}" : $"TU {tu} for media {mediaId}";
                if (known.Files.Any(f => f.Name == name))
                    continue;
                var hashes = Text(update, "hash") is { Length: 40 } sha1 ? new Dictionary<string, string> { ["sha1"] = sha1.ToLowerInvariant() } : null;
                // Xbox Unity gives a title update's size in KB.
                long? size = long.TryParse(Text(update, "Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var kb) ? kb * 1024 : null;
                known.Files.Add(new CatalogueFile(name, size, hashes));
                if (mediaId is not null)
                    known.Media.Add(mediaId);
                // When it first came out, for any disc.
                if (DateTime.TryParse(Text(update, "UploadDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year > 2000
                    && d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) is var date && (known.Date is null || string.CompareOrdinal(date, known.Date) < 0))
                    versions[version] = known with { Date = date };
            }
        }
        return versions.Select(v => new CatalogueGame($"{game.Id}:v{v.Key}", game.Name, CatalogueGameKind.Update,
                [new CatalogueRelease(Platform, Date: v.Value.Date, Serial: game.Id)], ParentId: game.Id,
                Ids: new Dictionary<string, string> { ["x360-title"] = game.Id, ["x360-media"] = string.Join(",", v.Value.Media.Order(StringComparer.Ordinal)) },
                Version: $"v{v.Key}", Files: v.Value.Files))
            .ToList();
    }

    // ---- IDs ----

    /// <summary>An Xbox 360 title ID, upper-cased, from its eight hex digits; null when it isn't one.</summary>
    internal static string? TitleId(string text)
    {
        var hex = string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        return hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) && v >> 16 != 0 ? hex : null;
    }

    /// <summary>
    /// A title ID from a disc's serial, which is its publisher's letters and its number: <c>MS-2022</c> is <c>4D5307E6</c>.
    /// Null when it isn't one.
    /// </summary>
    internal static string? FromSerial(string serial)
    {
        var plain = string.Concat(serial.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        if (plain.Length is < 5 or > 7 || !char.IsAsciiLetterUpper(plain[0]) || !char.IsAsciiLetterUpper(plain[1])
            || !plain[2..].All(char.IsAsciiDigit) || !int.TryParse(plain[2..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 0xFFFF)
            return null;
        return $"{(int)plain[0]:X2}{(int)plain[1]:X2}{number:X4}";
    }

    // ---- Xbox Unity ----

    private sealed record Title(string TitleId, string Name);

    private sealed record Listed(IReadOnlyList<Title> Items, int Count, int Pages);

    private CatalogueGame Remember(Title title)
    {
        var game = new CatalogueGame(title.TitleId, title.Name, CatalogueGameKind.Game, [new CatalogueRelease(Platform, Serial: title.TitleId)],
            Ids: new Dictionary<string, string> { ["x360-title"] = title.TitleId });
        _games[title.TitleId] = game;
        return game;
    }

    private async Task<Listed> ListAsync(int page, int count, string search, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{url}/TitleList.php?page={page}&count={count}&search={Uri.EscapeDataString(search)}"
                                            + "&sort=3&direction=1&category=0&filter=0", ct);
        var root = json.RootElement;
        var items = new List<Title>();
        if (root.TryGetProperty("Items", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var item in list.EnumerateArray())
                // Only the 360's own games: not the original Xbox's, nor homebrew.
                if (Text(item, "TitleType") == "360" && TitleId(Text(item, "TitleID") ?? "") is { } id && Text(item, "Name") is { } name)
                    items.Add(new Title(id, name.Trim()));
        return new Listed(items, Number(root, "Count"), Number(root, "Pages"));
    }

    private async Task<JsonDocument> GetJsonAsync(string address, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(address, ct);
            if (!response.IsSuccessStatusCode)
                throw new CatalogueUnavailableException($"Xbox Unity answered {(int)response.StatusCode}");
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (HttpRequestException e)
        {
            throw new CatalogueUnavailableException($"Xbox Unity can't be reached: {e.Message}", e);
        }
        catch (JsonException e)
        {
            throw new CatalogueUnavailableException($"Xbox Unity's answer isn't JSON: {e.Message}", e);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

    private static int Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
}
