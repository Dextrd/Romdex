using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Shared;

namespace Romdex.Plugins.PlayStation;

/// <summary>Entry point for the PlayStation catalogue plugin.</summary>
public sealed class PlayStationFactory : IPluginFactory
{
    public const string PluginId = "romdex.catalogue.playstation";

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "PlayStation Network",
        Version = "0.1.0",
        Type = PluginType.Catalogue,
        ContractVersion = ContractVersions.Catalogue.ToString(),
        Description = "Fills in PS3, PS Vita and PSP games with their title IDs, DLC and updates: the PlayStation Network titles NoPayStation lists, "
                      + "and each PS3 game's latest update from Sony's update server, disc games included. It reads only names, IDs, versions, sizes "
                      + "and checksums: never licences, keys or download links.",
        Homepage = "https://nopaystation.com",
        Access = new PluginAccess { Network = ["nopaystation.com", "a0.ww.np.dl.playstation.net"] },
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
                  "description": "How often NoPayStation's lists are read again."
                },
                "listsUrl": {
                  "type": "string",
                  "default": "https://nopaystation.com/tsv",
                  "title": "Lists address",
                  "description": "Where NoPayStation's lists are. Change it only to use a mirror."
                },
                "updatesUrl": {
                  "type": "string",
                  "default": "https://a0.ww.np.dl.playstation.net/tpl/np",
                  "title": "PS3 updates address",
                  "description": "Where Sony lists each PS3 game's updates."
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
        var sony = PlayStation.SonyClient();
        foreach (var product in context.HttpClient.DefaultRequestHeaders.UserAgent)
            sony.DefaultRequestHeaders.UserAgent.Add(product);
        return new PlayStation(context.HttpClient, sony, context.DataDirectory, Text("listsUrl", "https://nopaystation.com/tsv"),
            Text("updatesUrl", "https://a0.ww.np.dl.playstation.net/tpl/np"), TimeSpan.FromDays(days));
    }
}

/// <summary>
/// The PlayStation Network's titles, by their title IDs, such as <c>NPUB30024</c> or a disc's <c>BLUS30443</c>: the
/// games, DLC and updates NoPayStation lists for the PS3, PS Vita and PSP, read once a week, and each PS3 game's updates
/// as Sony's update server lists them, asked as they're needed. A game here is one title ID: one region of a game, as
/// PlayStation gives each its own. Only names, IDs, versions, sizes and checksums are read, never a licence (NoPayStation's
/// RAP and zRIF columns) or a download link.
/// </summary>
public sealed partial class PlayStation(HttpClient http, HttpClient sony, string folder, string listsUrl, string updatesUrl, TimeSpan every)
    : ICataloguePlugin, ICatalogueAddOns, ICatalogueSerials
{
    /// <summary>The scheme of the PlayStation Network's IDs: title IDs.</summary>
    public const string IdScheme = "psn";

    public const string Ps3 = "ps3";
    public const string Vita = "psv";
    public const string Psp = "psp";

    // Sony's update server is signed by Sony's own root, as a PS3 expects, not one a browser trusts: it's trusted for that
    // server alone, as RPCS3 does. Public: a PS3 is given it, and the server sends it to everyone who asks.
    private const string SceiDnasRoot05 = """
        -----BEGIN CERTIFICATE-----
        MIID0jCCArqgAwIBAgIBADANBgkqhkiG9w0BAQUFADBUMQswCQYDVQQGEwJKUDEp
        MCcGA1UEChMgU29ueSBDb21wdXRlciBFbnRlcnRhaW5tZW50IEluYy4xGjAYBgNV
        BAMTEVNDRUkgRE5BUyBSb290IDA1MB4XDTA0MDcxMjA5MDExOVoXDTM3MTIwNjA5
        MDExOVowVDELMAkGA1UEBhMCSlAxKTAnBgNVBAoTIFNvbnkgQ29tcHV0ZXIgRW50
        ZXJ0YWlubWVudCBJbmMuMRowGAYDVQQDExFTQ0VJIEROQVMgUm9vdCAwNTCCASIw
        DQYJKoZIhvcNAQEBBQADggEPADCCAQoCggEBANmPeza8PwCqlI7esOGIkoSESnIN
        g72ZD3Ut63jy7SdothPIvGBqVZWYkIpqJYJd1I4Nh//IpXQCQL0PnJLrh9BBeowq
        Muf5NNq3Us80Ihiu9CvNEAEO18g3OFV1TYdSwQ5zUsk33OUeI7h4aBPDVcZXYeHt
        dbPLqe4K8igian5prrAD5S6h28t8aAm+qMWRo+bW25B/841XwDGBP7/IxZv8Yoio
        rCo80CVYe6lGoU08eeqQiaHI5zAF281DWZSoVfLjJUEWmEnxqr8aOhszRGePi+Ei
        7UQjHDuZX9rLhDI1zAND+BA259tn/iwOqVXe20OccJllHJcG4Ecmd98f5qMCAwEA
        AaOBrjCBqzAdBgNVHQ4EFgQUxlahM1tPzoN3YgVEhm0gV7Wv2twwfAYDVR0jBHUw
        c4AUxlahM1tPzoN3YgVEhm0gV7Wv2tyhWKRWMFQxCzAJBgNVBAYTAkpQMSkwJwYD
        VQQKEyBTb255IENvbXB1dGVyIEVudGVydGFpbm1lbnQgSW5jLjEaMBgGA1UEAxMR
        U0NFSSBETkFTIFJvb3QgMDWCAQAwDAYDVR0TBAUwAwEB/zANBgkqhkiG9w0BAQUF
        AAOCAQEACZPihjwXA27wJ03tEKcHAeFLi8aBw2ysH4GwuH1dWb3UpuznWOB0iQT1
        wQocnEFYCJx5XFEnj4aLWpSHLEq/sSO+my+aPoTEsy20ajF+YLYZm0bZxH50CJYh
        rkET4C2aC0XvhGp9k1JQ1o0W6+cFT5LTlXapsq8Btt31t+XDPX7RqGV4WGekt3hM
        T7xRc7JWXdAQijIrbYi8mtbM07KEGnPU6IT8C47+0mSurpwLOoWL1tPgo6ePpLNi
        c4quUMgh9RXVjeTyXOMmyYdeUm2gt7qErvQONli+6Epmhm0A2khpIMHSpQjTE8gV
        rZp42a6+zg1iYy2vFBOmiQ17GRUl0A==
        -----END CERTIFICATE-----
        """;

    /// <summary>A client for Sony's update server, trusting Sony's root for it alone.</summary>
    public static HttpClient SonyClient(HttpMessageHandler? inner = null) =>
        new(inner ?? new SocketsHttpHandler { SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = TrustSony } })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

    private static readonly Lazy<X509Certificate2> SonyRoot = new(() => X509Certificate2.CreateFromPem(SceiDnasRoot05));

    // A certificate for the right name, from Sony's root: the name is still checked, and only Sony's root is trusted.
    internal static bool TrustSony(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
            return false;
        if (errors == SslPolicyErrors.None)
            return true;
        using var pinned = new X509Chain();
        pinned.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        pinned.ChainPolicy.CustomTrustStore.Add(SonyRoot.Value);
        pinned.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
            pinned.ChainPolicy.ExtraStore.AddRange(chain.ChainElements.Select(e => e.Certificate).ToArray());
        using var leaf = new X509Certificate2(certificate);
        return pinned.Build(leaf) && pinned.ChainElements[^1].Certificate.Thumbprint == SonyRoot.Value.Thumbprint;
    }

    private readonly ListFiles _files = new(http, folder, every);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Index? _index;

    public string Scheme => IdScheme;

    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var index = await IndexAsync(cancellationToken);
            return new HealthReport(HealthStatus.Healthy,
                $"{index.Games.Count:N0} games, {index.AddOns.Values.Sum(a => a.Count):N0} DLC and updates, read {index.Read:d MMM yyyy}.");
        }
        catch (CatalogueUnavailableException e)
        {
            return new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
    }

    public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguePlatform>>(
        [
            new CataloguePlatform(Ps3, "PlayStation 3", "PS3"),
            new CataloguePlatform(Vita, "PlayStation Vita", "PSV", ["PS Vita"]),
            new CataloguePlatform(Psp, "PlayStation Portable", "PSP"),
        ]);

    public async Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
    {
        var index = await IndexAsync(cancellationToken);
        var games = index.Games.Values.Where(g => g.Platform == platformId).OrderBy(g => g.Id, StringComparer.Ordinal).ToList();
        var from = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 0;
        const int size = 500;
        return new CataloguePage(games.Skip(from).Take(size).Select(Game).ToList(),
            from + size < games.Count ? (from + size).ToString(CultureInfo.InvariantCulture) : null);
    }

    public async Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken)
    {
        var id = Normal(gameId);
        var index = await IndexAsync(cancellationToken);
        if (index.Games.TryGetValue(id, out var listed))
            return Game(listed);
        // A disc game NoPayStation doesn't list, as Sony's update server names it.
        if (!IsPs3Disc(id) || (await UpdatesAsync(id, cancellationToken)).Name is not { } name)
            return null;
        return new CatalogueGame(id, name, CatalogueGameKind.Game, [new CatalogueRelease(Ps3, RegionOf(id), Serial: id)]);
    }

    public async Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        var index = await IndexAsync(cancellationToken);
        var games = index.Games.Values.Where(g => platformIds is not { Count: > 0 } || platformIds.Contains(g.Platform));
        return ListNames.Search(games, g => g.Name, text, limit).Select(Game).ToList();
    }

    public async Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken) =>
        await GetGameAsync(serial, cancellationToken) is { } game ? [game] : [];

    public async Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken)
    {
        var id = Normal(gameId);
        var index = await IndexAsync(cancellationToken);
        var game = index.Games.GetValueOrDefault(id);
        var platform = game?.Platform ?? (IsPs3Disc(id) ? Ps3 : null);
        var addOns = (index.AddOns.GetValueOrDefault(id) ?? []).Select(a => AddOn(a, id)).ToList();
        if (platform == Ps3)
        {
            var (name, packages) = await UpdatesAsync(id, cancellationToken);
            foreach (var package in packages)
                addOns.Add(new CatalogueGame($"{id}:{package.Version}", game?.Name ?? name ?? id, CatalogueGameKind.Update,
                    [new CatalogueRelease(Ps3, game?.Region ?? RegionOf(id), Serial: id)], ParentId: id, Version: package.Version,
                    Files: [new CatalogueFile($"{id}-{package.Version}", package.Size, package.Sha1 is { } sha1 ? new Dictionary<string, string> { ["sha1"] = sha1 } : null)]));
        }
        return addOns;
    }

    private static CatalogueGame Game(Title game) =>
        new(game.Id, game.Name, CatalogueGameKind.Game, [new CatalogueRelease(game.Platform, game.Region, Serial: game.Id)],
            Ids: game.ContentId is { } content ? new Dictionary<string, string> { ["psn-content"] = content } : null,
            Files: game.Size is > 0 || game.Sha256 is not null ? [File(game)] : null);

    private static CatalogueGame AddOn(Title addOn, string parent) =>
        new(addOn.Kind == CatalogueGameKind.Update ? $"{parent}:{addOn.Version ?? addOn.ContentId ?? addOn.Name}" : addOn.ContentId ?? $"{parent}:{addOn.Name}",
            addOn.Name, addOn.Kind, [new CatalogueRelease(addOn.Platform, addOn.Region)], ParentId: parent, Version: addOn.Version,
            Ids: addOn.ContentId is { } content ? new Dictionary<string, string> { ["psn-content"] = content } : null, Files: [File(addOn)]);

    private static CatalogueFile File(Title title) =>
        new(title.ContentId ?? title.Id, title.Size, title.Sha256 is { } sha ? new Dictionary<string, string> { ["sha256"] = sha } : null);

    // ---- Title IDs ----

    internal static string Normal(string id) => string.Concat(id.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    [GeneratedRegex("^B[CL][A-Z]{2}[0-9]{5}$")]
    private static partial Regex Ps3Disc();

    private static bool IsPs3Disc(string id) => Ps3Disc().IsMatch(id);

    // A title ID's region, by its third letter, where NoPayStation doesn't say: BLUS is America's, BLES Europe's.
    internal static string? RegionOf(string id) => id.Length < 3 ? null : id[2] switch
    {
        'U' => CatalogueRegions.NorthAmerica,
        'E' => CatalogueRegions.Europe,
        'J' => CatalogueRegions.Japan,
        'A' or 'H' => CatalogueRegions.Asia,
        'K' => CatalogueRegions.Korea,
        _ => null,
    };

    private static string? RegionOfList(string? region) => region?.ToUpperInvariant() switch
    {
        "US" => CatalogueRegions.NorthAmerica,
        "EU" => CatalogueRegions.Europe,
        "JP" => CatalogueRegions.Japan,
        "ASIA" => CatalogueRegions.Asia,
        "INT" => CatalogueRegions.Worldwide,
        _ => null,
    };

    // ---- Sony's PS3 update server ----

    private sealed record Package(string Version, long? Size, string? Sha1);

    // A PS3 title's updates, as Sony lists them: its latest, and any it needs first. Nothing when it has none.
    private async Task<(string? Name, List<Package> Packages)> UpdatesAsync(string id, CancellationToken ct)
    {
        using var response = await sony.GetAsync($"{updatesUrl}/{id}/{id}-ver.xml", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return (null, []);
        if (!response.IsSuccessStatusCode)
            throw new CatalogueUnavailableException($"Sony's update server answered {(int)response.StatusCode} for {id}");
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text))
            return (null, []);
        XDocument xml;
        try
        {
            xml = XDocument.Parse(text);
        }
        catch (System.Xml.XmlException e)
        {
            throw new CatalogueUnavailableException($"Sony's update server didn't list {id}'s updates: {e.Message}", e);
        }
        var packages = xml.Descendants("package")
            .Select(p => (Element: p, Version: (string?)p.Attribute("version")))
            .Where(p => p.Version is { Length: > 0 })
            .Select(p => new Package(p.Version!, long.TryParse((string?)p.Element.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                ((string?)p.Element.Attribute("sha1sum"))?.ToLowerInvariant()))
            .DistinctBy(p => p.Version).ToList();
        // The title its latest update gives the game, without the update's version: "The Last of Us™ 1.11".
        var title = xml.Descendants("TITLE").Select(t => t.Value).LastOrDefault(t => t.Length > 0);
        var name = title is null ? null : ListNames.Clean(TrailingVersion().Replace(title, ""));
        return (name is { Length: > 0 } ? name : null, packages);
    }

    [GeneratedRegex(@"\s+v?\d+(\.\d+)+\s*$")]
    private static partial Regex TrailingVersion();

    // ---- NoPayStation's lists ----

    private sealed record Title(string Id, string Platform, CatalogueGameKind Kind, string Name, string? Region, string? ContentId, long? Size, string? Sha256,
        string? Version);

    private sealed record Kept(DateTime Read, List<Title> Titles);

    private sealed class Index(Kept kept)
    {
        public DateTime Read { get; } = kept.Read;
        public Dictionary<string, Title> Games { get; } = kept.Titles.Where(t => t.Kind == CatalogueGameKind.Game).DistinctBy(t => t.Id)
            .ToDictionary(t => t.Id, StringComparer.Ordinal);
        public Dictionary<string, List<Title>> AddOns { get; } = kept.Titles.Where(t => t.Kind != CatalogueGameKind.Game)
            .GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }

    // Each list, with the platform and kind of what it lists.
    private static readonly (string Name, string Platform, CatalogueGameKind Kind)[] Lists =
    [
        ("PS3_GAMES", Ps3, CatalogueGameKind.Game), ("PS3_DLCS", Ps3, CatalogueGameKind.Dlc),
        ("PSV_GAMES", Vita, CatalogueGameKind.Game), ("PSV_DLCS", Vita, CatalogueGameKind.Dlc), ("PSV_UPDATES", Vita, CatalogueGameKind.Update),
        ("PSP_GAMES", Psp, CatalogueGameKind.Game), ("PSP_DLCS", Psp, CatalogueGameKind.Dlc), ("PSP_UPDATES", Psp, CatalogueGameKind.Update),
    ];

    // The PSP list's types that are PSP games: not the PC Engine's or Neo Geo's, sold for it.
    private static readonly HashSet<string> PspTypes = new(["PSP", "Minis", "Go", "Normal", ""], StringComparer.OrdinalIgnoreCase);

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
            if (System.IO.File.Exists(path))
            {
                await using var stream = System.IO.File.OpenRead(path);
                kept = await JsonSerializer.DeserializeAsync<Kept>(stream, Json, ct);
            }
            if (kept is null || DateTime.UtcNow - kept.Read >= every)
            {
                try
                {
                    kept = await ReadListsAsync(ct);
                    Directory.CreateDirectory(folder);
                    await using (var to = System.IO.File.Create(path + ".part"))
                        await JsonSerializer.SerializeAsync(to, kept, Json, ct);
                    System.IO.File.Move(path + ".part", path, overwrite: true);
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

    private async Task<Kept> ReadListsAsync(CancellationToken ct)
    {
        var titles = new List<Title>();
        foreach (var (list, platform, kind) in Lists)
        {
            var name = $"{list}.tsv";
            var path = await _files.FetchAsync(name, $"{listsUrl}/{name}", ct);
            titles.AddRange(ReadList(await System.IO.File.ReadAllLinesAsync(path, ct), platform, kind));
            System.IO.File.Delete(path);
        }
        return new Kept(DateTime.UtcNow, titles);
    }

    // A list's rows, by its header's column names; only the columns Romdex uses are read.
    private static IEnumerable<Title> ReadList(IEnumerable<string> lines, string platform, CatalogueGameKind kind)
    {
        string[]? header = null;
        foreach (var line in lines)
        {
            var cells = line.TrimEnd('\r').Split('\t');
            if (header is null)
            {
                header = cells;
                continue;
            }
            string? Cell(string column) => Array.IndexOf(header, column) is var i and >= 0 && i < cells.Length && cells[i].Trim() is { Length: > 0 } v
                                           && v != "MISSING" ? v : null;
            if (Cell("Title ID") is not { } rawId || Cell("Name") is not { } name)
                continue;
            if (platform == Psp && kind == CatalogueGameKind.Game && !PspTypes.Contains(Cell("Type") ?? ""))
                continue;
            var version = Cell("Update Version") ?? (kind == CatalogueGameKind.Update ? ContentVersion().Match(name) is { Success: true } m ? m.Groups[1].Value : null : null);
            var sha = Cell("SHA256")?.ToLowerInvariant();
            yield return new Title(Normal(rawId), platform, kind, ListNames.Clean(name), RegionOfList(Cell("Region")), Cell("Content ID"),
                long.TryParse(Cell("File Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null,
                sha is { Length: 64 } ? sha : null, version);
        }
    }

    [GeneratedRegex(@"v\.?\s*(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase)]
    private static partial Regex ContentVersion();
}
