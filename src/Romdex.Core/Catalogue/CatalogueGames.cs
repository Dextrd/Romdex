using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Catalogue;

/// <summary>
/// Which of a catalogue's platforms are which of Romdex's (<see cref="KnownSystems"/>), by their names: the
/// catalogue's name, short name and other names against the system's short name, DAT names and other names, compared
/// as <see cref="Games.Key"/> compares game names. Several of a catalogue's platforms can be one of Romdex's, as IGDB's
/// NES and Family Computer both are the NES; one that's as like two of Romdex's as each other is neither.
/// </summary>
public static class PlatformMatcher
{
    public static IReadOnlyDictionary<string, KnownSystem> Map(IEnumerable<CataloguePlatform> platforms)
    {
        var keys = KnownSystems.All.ToDictionary(s => s, Keys);
        var mapped = new Dictionary<string, KnownSystem>(StringComparer.Ordinal);
        foreach (var platform in platforms)
        {
            var names = Names(platform).Select(Games.Key).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
            var scored = keys.Select(k => (System: k.Key, Score: k.Value.Count(names.Contains), Named: k.Value.Contains(Games.Key(platform.Name))))
                .Where(s => s.Score > 0)
                // A system the platform's own name is one of wins over one it only shares a short name with.
                .OrderByDescending(s => s.Named).ThenByDescending(s => s.Score).ToList();
            if (scored.Count == 0 || scored.Count > 1 && scored[1].Named == scored[0].Named && scored[1].Score == scored[0].Score)
                continue;
            mapped[platform.Id] = scored[0].System;
        }
        return mapped;
    }

    private static IEnumerable<string> Names(CataloguePlatform platform)
    {
        IEnumerable<string> all = [platform.Name, .. platform.Abbreviation is { } a ? new[] { a } : [], .. platform.AlsoKnownAs ?? []];
        // IGDB writes some as two names at once, such as Sega Mega Drive/Genesis.
        return all.SelectMany(n => n.Contains('/') ? [n, .. n.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : new[] { n });
    }

    private static HashSet<string> Keys(KnownSystem system)
    {
        IEnumerable<string> all =
        [
            system.Short, system.Name, .. system.Also ?? [],
            // A DAT's name with its maker, such as Sega - Mega Drive - Genesis, and without, such as Mega Drive - Genesis.
            .. system.Dats, .. system.Dats.Select(d => d.Contains(" - ", StringComparison.Ordinal) ? d[(d.IndexOf(" - ", StringComparison.Ordinal) + 3)..] : d),
        ];
        return all.Select(Games.Key).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>A game the catalogue has, as a live search or look-up found it.</summary>
/// <param name="Game">The game, as the catalogue gives it.</param>
/// <param name="Platforms">The platforms of Romdex's it came out on, by their short names, such as <c>PS2</c>.</param>
/// <param name="KeptId">Romdex's ID for it, when Romdex keeps it.</param>
/// <param name="PlatformOf">Romdex's short name for each of the catalogue's platforms it came out on that's one of Romdex's.</param>
public sealed record FoundGame(CatalogueGame Game, IReadOnlyList<string> Platforms, Guid? KeptId, IReadOnlyDictionary<string, string>? PlatformOf = null);

/// <summary>
/// The catalogue of games, asked live through the first catalogue plugin that's on: searched, browsed and looked up as
/// they're needed, never synced. Romdex keeps only the games something of the user's points to, such as a file in the
/// library, and looks those up again now and then. Games are updated in place by the catalogue's IDs, so Romdex's IDs for
/// them never change. Which of the catalogue's platforms are which of Romdex's is read once, and again now and then.
/// </summary>
public sealed partial class CatalogueGames
{
    private readonly RomdexDbContext db;
    private readonly Func<CancellationToken, Task<IReadOnlyList<ICataloguePlugin>>> all;
    private readonly ILogger<CatalogueGames> logger;

    public CatalogueGames(RomdexDbContext db, CataloguePlugins plugins, ILogger<CatalogueGames> logger)
        : this(db, plugins.GetAllAsync, logger)
    {
    }

    /// <summary>With the catalogue plugin in use given, such as a made-up one in tests.</summary>
    internal CatalogueGames(RomdexDbContext db, Func<CancellationToken, Task<ICataloguePlugin?>> active, ILogger<CatalogueGames> logger)
        : this(db, async ct => await active(ct) is { } plugin ? [plugin] : [], logger)
    {
    }

    /// <summary>With the catalogues that are on given, the core one first, such as made-up ones in tests.</summary>
    internal CatalogueGames(RomdexDbContext db, Func<CancellationToken, Task<IReadOnlyList<ICataloguePlugin>>> all, ILogger<CatalogueGames> logger)
    {
        this.db = db;
        this.all = all;
        this.logger = logger;
    }

    /// <summary>How long a kept game goes before it's looked up again, for renames and new releases.</summary>
    public static readonly TimeSpan LookUpEvery = TimeSpan.FromDays(30);

    /// <summary>How long the catalogue's platforms go before they're read again.</summary>
    public static readonly TimeSpan PlatformsEvery = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string PairedSetting(string scheme) => $"catalogue.platforms:{scheme}";

    /// <summary>The core catalogue plugin, if one is on: the first in the user's order, whose games are Romdex's.</summary>
    public async Task<ICataloguePlugin?> PluginAsync(CancellationToken ct) => (await all(ct)).FirstOrDefault();

    /// <summary>The schemes of the catalogues that are on, the core one first.</summary>
    public async Task<IReadOnlyList<string>> SchemesAsync(CancellationToken ct) => (await all(ct)).Select(p => p.Scheme).ToList();

    /// <summary>
    /// Pairs the catalogue's platforms with Romdex's and saves them; nothing about their games. Done when they've never
    /// been read or <see cref="PlatformsEvery"/> has gone by, unless <paramref name="force"/>d.
    /// </summary>
    /// <returns>How many of the catalogue's platforms are Romdex's.</returns>
    public async Task<int> PairPlatformsAsync(ICataloguePlugin plugin, CancellationToken ct, bool force = false)
    {
        var setting = await db.Settings.FindAsync([PairedSetting(plugin.Scheme)], ct);
        if (!force && setting is not null && JsonSerializer.Deserialize<DateTime>(setting.ValueJson) is var at && DateTime.UtcNow - at < PlatformsEvery)
            return await db.PlatformSources.CountAsync(s => s.Scheme == plugin.Scheme, ct);

        var listed = await plugin.ListPlatformsAsync(ct);
        var mapped = PlatformMatcher.Map(listed);
        var platforms = await db.Platforms.ToDictionaryAsync(p => p.Key, StringComparer.OrdinalIgnoreCase, ct);
        var sources = await db.PlatformSources.Where(s => s.Scheme == plugin.Scheme).ToDictionaryAsync(s => s.SourceId, StringComparer.Ordinal, ct);
        foreach (var platform in listed)
        {
            if (!mapped.TryGetValue(platform.Id, out var system))
            {
                logger.LogDebug("{Scheme} platform {Platform} ({Id}) isn't one Romdex knows", plugin.Scheme, platform.Name, platform.Id);
                continue;
            }
            if (!platforms.TryGetValue(system.Short, out var row))
            {
                row = new Platform { Key = system.Short, Name = system.Name };
                platforms[system.Short] = row;
                db.Platforms.Add(row);
            }
            if (!sources.TryGetValue(platform.Id, out var source))
            {
                source = new PlatformSource { Scheme = plugin.Scheme, SourceId = platform.Id, Name = platform.Name, PlatformId = row.Id };
                sources[platform.Id] = source;
                db.PlatformSources.Add(source);
            }
            source.Name = platform.Name;
            source.PlatformId = row.Id;
        }
        // One the catalogue no longer has, or that's no longer taken for any of Romdex's.
        db.PlatformSources.RemoveRange(sources.Values.Where(s => !mapped.ContainsKey(s.SourceId)));
        var now = JsonSerializer.Serialize(DateTime.UtcNow);
        if (setting is null)
            db.Settings.Add(new Setting { Key = PairedSetting(plugin.Scheme), ValueJson = now });
        else
            setting.ValueJson = now;
        await db.SaveChangesAsync(ct);
        return mapped.Count;
    }

    /// <summary>
    /// Searches the catalogue live, on one of Romdex's platforms or any. Nothing found is kept. Null when no catalogue
    /// plugin is on.
    /// </summary>
    /// <param name="platform">A platform's short name, such as <c>PS2</c>; null for any.</param>
    public async Task<IReadOnlyList<FoundGame>?> SearchAsync(string text, string? platform, int limit, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return null;
        await PairPlatformsAsync(plugin, ct);
        List<string>? platformIds = null;
        if (platform is not null)
        {
            platformIds = await db.PlatformSources.Where(s => s.Scheme == plugin.Scheme && s.Platform!.Key == platform).Select(s => s.SourceId).ToListAsync(ct);
            if (platformIds.Count == 0)
                return [];
        }
        return await DescribeAsync(plugin.Scheme, await plugin.SearchAsync(text, platformIds, limit, ct), ct);
    }

    /// <summary>How long a game a series names, found or not, goes before it's looked for again.</summary>
    public static readonly TimeSpan TileLookUpEvery = TimeSpan.FromDays(30);

    // How many a search for a series' game looks through.
    private const int TileSearchLimit = 10;

    /// <summary>
    /// The games a series names, found by searching the catalogue for each name and kept as tiles, not as games: what
    /// shows on another game's page. A name is taken to be a game only when it's the game's name, or one of its other
    /// names, word for word. What was found before is given again until <see cref="TileLookUpEvery"/> has gone by.
    /// Empty when no catalogue plugin is on.
    /// </summary>
    /// <param name="names">The names, as the series gives them.</param>
    /// <param name="search">Whether to search for those not found yet, or due; else only what was found before is given.</param>
    /// <returns>The games found, by each name's <see cref="Games.Key"/>.</returns>
    public async Task<IReadOnlyDictionary<string, FoundGame>> TilesAsync(IReadOnlyCollection<string> names, bool search, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return new Dictionary<string, FoundGame>();
        var wanted = names.Select(n => (Name: n, Key: Games.Key(n))).Where(n => n.Key.Length > 0).DistinctBy(n => n.Key).ToList();
        var keys = wanted.Select(n => n.Key).ToList();
        var tiles = await db.SeriesTiles.Where(t => t.Scheme == plugin.Scheme && keys.Contains(t.NameKey))
            .ToDictionaryAsync(t => t.NameKey, StringComparer.Ordinal, ct);
        var due = DateTime.UtcNow - TileLookUpEvery;
        var paired = false;
        foreach (var (name, key) in wanted)
        {
            if (!search || tiles.TryGetValue(key, out var kept) && kept.LookedUpAt > due)
                continue;
            if (!paired)
            {
                await PairPlatformsAsync(plugin, ct);
                paired = true;
            }
            CatalogueGame? found;
            try
            {
                found = Named(name, await plugin.SearchAsync(name, null, TileSearchLimit, ct));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Those left are looked for next time.
                logger.LogInformation(e, "Couldn't look for {Name}, of a series, in {Scheme}", name, plugin.Scheme);
                break;
            }
            if (!tiles.TryGetValue(key, out var tile))
            {
                tile = new SeriesTile { Scheme = plugin.Scheme, NameKey = key };
                tiles[key] = tile;
                db.SeriesTiles.Add(tile);
            }
            tile.SourceId = found?.Id;
            tile.GameJson = found is null ? null : JsonSerializer.Serialize(found, Json);
            tile.LookedUpAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        var games = wanted.Select(n => (n.Key, Game: tiles.GetValueOrDefault(n.Key)?.GameJson is { } json ? JsonSerializer.Deserialize<CatalogueGame>(json, Json) : null))
            .Where(g => g.Game is not null).ToList();
        if (games.Count == 0)
            return new Dictionary<string, FoundGame>();
        var described = await DescribeAsync(plugin.Scheme, games.Select(g => g.Game!).ToList(), ct);
        return games.Select((g, i) => (g.Key, Found: described[i])).ToDictionary(g => g.Key, g => g.Found, StringComparer.Ordinal);
    }

    // Which of what a search found is the game named: one with the name, else with it as another name, word for word;
    // a game proper before a DLC, update and the like. A name such as "Sonic Adventure (2001 video game)", as an
    // encyclopedia gives it, is taken without what's in brackets when nothing has it with.
    internal static CatalogueGame? Named(string name, IReadOnlyList<CatalogueGame> found)
    {
        foreach (var key in new[] { Games.Key(name), Games.Key(TrailingBrackets().Replace(name, "")) }.Distinct())
        {
            if (key.Length == 0)
                continue;
            var named = found.Select((g, i) => (Game: g, Order: i,
                    Rank: Games.Key(g.Name) == key ? 0 : (g.OtherNames ?? []).Any(n => Games.Key(n.Name) == key) ? 1 : -1))
                .Where(x => x.Rank >= 0)
                .OrderBy(x => x.Game.Kind is CatalogueGameKind.Dlc or CatalogueGameKind.Update or CatalogueGameKind.Pack or CatalogueGameKind.Mod
                    or CatalogueGameKind.Episode or CatalogueGameKind.Season or CatalogueGameKind.Bundle ? 1 : 0)
                .ThenBy(x => x.Rank).ThenBy(x => x.Order)
                .Select(x => x.Game).FirstOrDefault();
            if (named is not null)
                return named;
        }
        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s*\([^()]*\)\s*$")]
    private static partial System.Text.RegularExpressions.Regex TrailingBrackets();

    /// <summary>One game, looked up live, without keeping it. Null when the catalogue doesn't have it, or none is on.</summary>
    public async Task<FoundGame?> LookUpAsync(string id, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return null;
        await PairPlatformsAsync(plugin, ct);
        return await plugin.GetGameAsync(id, ct) is { } game ? (await DescribeAsync(plugin.Scheme, [game], ct))[0] : null;
    }

    /// <summary>
    /// Keeps a game: looks it up live and saves it, with an edition on each of Romdex's platforms it came out on, unless
    /// it's kept already and was looked up within <see cref="LookUpEvery"/>. Its parent game, for a DLC, isn't kept with
    /// it, but is pointed at if it's kept. Null when the catalogue doesn't have it, or none is on.
    /// </summary>
    /// <returns>Romdex's ID for the game.</returns>
    public async Task<Guid?> KeepAsync(string id, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return null;
        if (await db.Games.AsNoTracking().Where(g => g.Scheme == plugin.Scheme && g.SourceId == id).Select(g => new { g.Id, g.LookedUpAt }).FirstOrDefaultAsync(ct)
                is { } kept && DateTime.UtcNow - kept.LookedUpAt < LookUpEvery)
            return kept.Id;
        await PairPlatformsAsync(plugin, ct);
        if (await plugin.GetGameAsync(id, ct) is not { } game)
            return null;
        await SaveAsync(plugin.Scheme, [game], ct);
        await FillAsync(plugin, [id], ct);
        await LinkParentsAsync(ct);
        return await db.Games.Where(g => g.Scheme == plugin.Scheme && g.SourceId == id).Select(g => (Guid?)g.Id).FirstAsync(ct);
    }

    /// <summary>
    /// Romdex's ID for a game on a platform, keeping the game when it isn't kept: what a wishlist entry, a star or an
    /// ignore points to. Null when there's no such game, it isn't on the platform, or no catalogue plugin is on.
    /// </summary>
    /// <param name="platform">The platform's short name, such as <c>PS2</c>.</param>
    public async Task<Guid?> EditionAsync(string catalogueId, string platform, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return null;
        var kept = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.Scheme == plugin.Scheme && e.Game.SourceId == catalogueId && e.Platform!.Key == platform).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (kept is not null || await KeepAsync(catalogueId, ct) is null)
            return kept;
        return await db.Editions.AsNoTracking()
            .Where(e => e.Game!.Scheme == plugin.Scheme && e.Game.SourceId == catalogueId && e.Platform!.Key == platform).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>What looking kept games up again did.</summary>
    /// <param name="LookedUp">Games looked up again.</param>
    /// <param name="Gone">Games the catalogue no longer has: kept as they were, as something points to them.</param>
    /// <param name="Error">Why it stopped before the end, if it did; what's left is tried next time.</param>
    public sealed record RefreshResult(int LookedUp, int Gone, string? Error = null);

    /// <summary>
    /// Looks up again each kept game not looked up within <see cref="LookUpEvery"/>, oldest first, and reads the
    /// catalogue's platforms again if they're due. A catalogue that can't answer stops it; the rest wait for next time.
    /// </summary>
    /// <param name="all">Whether to look up every kept game, as when someone asks, not only those due.</param>
    public async Task<RefreshResult> RefreshAsync(IProgress<int>? progress, CancellationToken ct, bool all = false)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return new RefreshResult(0, 0);
        int lookedUp = 0, gone = 0;
        try
        {
            await PairPlatformsAsync(plugin, ct);
            var due = all ? DateTime.MaxValue : DateTime.UtcNow - LookUpEvery;
            var ids = await db.Games.AsNoTracking().Where(g => g.Scheme == plugin.Scheme && !g.Local && g.LookedUpAt < due)
                .OrderBy(g => g.LookedUpAt).Select(g => g.SourceId).ToListAsync(ct);
            foreach (var id in ids)
            {
                if (await plugin.GetGameAsync(id, ct) is { } game)
                {
                    await SaveAsync(plugin.Scheme, [game], ct);
                    await FillAsync(plugin, [id], ct);
                }
                else
                {
                    // Kept as it was, but not asked about again until it's due.
                    gone++;
                    await db.Games.Where(g => g.Scheme == plugin.Scheme && g.SourceId == id)
                        .ExecuteUpdateAsync(s => s.SetProperty(g => g.LookedUpAt, DateTime.UtcNow), ct);
                    logger.LogInformation("{Scheme} no longer has game {Id}: kept as it was", plugin.Scheme, id);
                }
                lookedUp++;
                progress?.Report(lookedUp);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Couldn't look kept games up again in {Scheme}", plugin.Scheme);
            db.ChangeTracker.Clear();
            return new RefreshResult(lookedUp, gone, e.Message);
        }
        finally
        {
            await LinkParentsAsync(ct);
        }
        return new RefreshResult(lookedUp, gone);
    }

    /// <summary>
    /// Points each game at the game it belongs to or is a version of, where Romdex keeps that game: one of its own
    /// catalogue's, or another catalogue's game it was added to, such as the core catalogue's game for an update only a
    /// catalogue after it knows. One whose parent can't be found that way keeps the one it was given.
    /// </summary>
    public async Task LinkParentsAsync(CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Games SET
                ParentGameId = COALESCE(
                    (SELECT p.Id FROM Games p WHERE p.Scheme = Games.Scheme AND p.SourceId = Games.ParentSourceId),
                    (SELECT x.GameId FROM GameExternalIds x WHERE x.Scheme = Games.Scheme AND x.Value = Games.ParentSourceId
                        AND x.GameId <> Games.Id ORDER BY x.GameId LIMIT 1),
                    -- An add-on another catalogue gave a game it found as several of its own, pointed at it then.
                    CASE WHEN Games.ParentSourceId IS NOT NULL THEN Games.ParentGameId END),
                VersionOfGameId = COALESCE(
                    (SELECT v.Id FROM Games v WHERE v.Scheme = Games.Scheme AND v.SourceId = Games.VersionOfSourceId),
                    (SELECT x.GameId FROM GameExternalIds x WHERE x.Scheme = Games.Scheme AND x.Value = Games.VersionOfSourceId
                        AND x.GameId <> Games.Id ORDER BY x.GameId LIMIT 1));
            """, ct);

    /// <summary>A cover's address, when it's one Romdex fetches: only https, so a plugin can't point Romdex at a file or another scheme.</summary>
    public static string? SafeCover(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var cover) && cover.Scheme == Uri.UriSchemeHttps ? cover.AbsoluteUri : null;

    // The covers of games searched for or looked up and not kept, by scheme and ID, so their pictures needn't ask again.
    // Forgotten all at once when it gets big.
    private static readonly ConcurrentDictionary<string, string?> SeenCovers = new(StringComparer.Ordinal);
    private const int SeenCoversMost = 5000;

    /// <summary>
    /// Where a game's cover is: a kept game's, else a series tile's, else one a search found, else looked up live. Null when it has none, the
    /// catalogue doesn't have the game, or none is on.
    /// </summary>
    public async Task<string?> CoverUrlAsync(string id, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return null;
        if (await db.Games.AsNoTracking().Where(g => g.Scheme == plugin.Scheme && g.SourceId == id).Select(g => new { g.CoverUrl }).FirstOrDefaultAsync(ct) is { } kept)
            return kept.CoverUrl;
        if (await db.SeriesTiles.AsNoTracking().Where(t => t.Scheme == plugin.Scheme && t.SourceId == id).Select(t => t.GameJson).FirstOrDefaultAsync(ct)
                is { } tile)
            return SafeCover(JsonSerializer.Deserialize<CatalogueGame>(tile, Json)?.Cover);
        if (SeenCovers.TryGetValue($"{plugin.Scheme}:{id}", out var seen))
            return seen;
        return await LookUpAsync(id, ct) is { } found ? SafeCover(found.Game.Cover) : null;
    }

    /// <summary>
    /// The catalogue's screenshots of a game, by its ID there: as kept, else looked up live, and kept with the game when
    /// it's kept. Empty when it has none, or no catalogue is on.
    /// </summary>
    public async Task<(string Source, IReadOnlyList<string> Urls)> ScreenshotsAsync(string id, CancellationToken ct)
    {
        if (await PluginAsync(ct) is not { } plugin)
            return ("", []);
        var source = plugin.Scheme.ToUpperInvariant();
        var row = await db.Games.FirstOrDefaultAsync(g => g.Scheme == plugin.Scheme && g.SourceId == id, ct);
        if (row?.ScreenshotsJson is { } json)
            return (source, JsonSerializer.Deserialize<List<string>>(json, Json) ?? []);
        if (await plugin.GetGameAsync(id, ct) is not { Screenshots: { } shots })
            return (source, []);
        var urls = shots.Select(SafeCover).OfType<string>().ToList();
        if (row is not null)
        {
            row.ScreenshotsJson = JsonSerializer.Serialize(urls, Json);
            await db.SaveChangesAsync(ct);
        }
        return (source, urls);
    }

    // Each game with the platforms of Romdex's it came out on, and whether Romdex keeps it.
    private async Task<IReadOnlyList<FoundGame>> DescribeAsync(string scheme, IReadOnlyList<CatalogueGame> games, CancellationToken ct)
    {
        if (SeenCovers.Count > SeenCoversMost)
            SeenCovers.Clear();
        foreach (var game in games)
            SeenCovers[$"{scheme}:{game.Id}"] = SafeCover(game.Cover);
        var platformIds = games.SelectMany(g => g.Releases).Select(r => r.PlatformId).Distinct().ToList();
        var platforms = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme && platformIds.Contains(s.SourceId))
            .Select(s => new { s.SourceId, s.Platform!.Key }).ToDictionaryAsync(s => s.SourceId, s => s.Key, StringComparer.Ordinal, ct);
        var ids = games.Select(g => g.Id).ToList();
        var kept = await db.Games.AsNoTracking().Where(g => g.Scheme == scheme && ids.Contains(g.SourceId))
            .ToDictionaryAsync(g => g.SourceId, g => g.Id, StringComparer.Ordinal, ct);
        return games.Select(g => new FoundGame(g,
                g.Releases.Select(r => platforms.GetValueOrDefault(r.PlatformId)).OfType<string>().Distinct().ToList(),
                kept.TryGetValue(g.Id, out var id) ? id : null, platforms))
            .ToList();
    }

    /// <summary>
    /// Saves games: each with its other names and IDs, and an edition on each platform of Romdex's it came out on,
    /// holding its releases there. A platform the catalogue no longer lists it on loses its edition.
    /// </summary>
    internal async Task SaveAsync(string scheme, IReadOnlyList<CatalogueGame> games, CancellationToken ct)
    {
        var platformsBySource = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme)
            .ToDictionaryAsync(s => s.SourceId, s => s.PlatformId, StringComparer.Ordinal, ct);
        var ids = games.Select(g => g.Id).Distinct().ToList();
        var existing = await db.Games.Where(g => g.Scheme == scheme && ids.Contains(g.SourceId))
            .Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.Editions).ThenInclude(e => e.Serials).Include(g => g.ExternalIds)
            .AsSplitQuery().ToDictionaryAsync(g => g.SourceId, StringComparer.Ordinal, ct);
        // The IDs the catalogues after it added stay: they're how it's found in them again.
        var others = (await all(ct)).Select(p => p.Scheme).Where(s => s != scheme).ToHashSet(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        foreach (var game in games.DistinctBy(g => g.Id))
        {
            if (!existing.TryGetValue(game.Id, out var row))
            {
                row = new Game { Scheme = scheme, SourceId = game.Id, Name = game.Name };
                existing[game.Id] = row;
                db.Games.Add(row);
            }
            row.Name = game.Name;
            row.Kind = game.Kind;
            row.ParentSourceId = game.ParentId;
            row.VersionOfSourceId = game.VersionOfId;
            row.OtherNamesJson = JsonSerializer.Serialize(game.OtherNames ?? [], Json);
            row.ChangedAt = game.Changed?.UtcDateTime;
            // Only an https address is fetched: a plugin can't point Romdex at a file or another scheme.
            row.CoverUrl = SafeCover(game.Cover);
            if (game.Screenshots is { } shots)
                row.ScreenshotsJson = JsonSerializer.Serialize(shots.Select(SafeCover).OfType<string>().ToList(), Json);
            row.Version = game.Version;
            row.FilesJson = game.Files is { } files ? JsonSerializer.Serialize(files, Json) : null;
            row.LookedUpAt = now;

            var externalIds = (game.Ids ?? new Dictionary<string, string>()).Where(i => i.Value.Length > 0)
                .ToDictionary(i => i.Key.ToLowerInvariant(), i => i.Value, StringComparer.Ordinal);
            externalIds[scheme] = game.Id;
            foreach (var gone in row.ExternalIds.Where(i => !externalIds.ContainsKey(i.Scheme) && !others.Contains(i.Scheme)).ToList())
            {
                row.ExternalIds.Remove(gone);
                db.GameExternalIds.Remove(gone);
            }
            foreach (var (idScheme, value) in externalIds)
                if (row.ExternalIds.FirstOrDefault(i => i.Scheme == idScheme) is { } id)
                    id.Value = value;
                else
                {
                    // Added to the context, not only the list: a row whose key is already set would be taken for one to update.
                    var added = new GameExternalId { GameId = row.Id, Scheme = idScheme, Value = value };
                    row.ExternalIds.Add(added);
                    db.GameExternalIds.Add(added);
                }

            var byPlatform = game.Releases
                .Where(r => platformsBySource.ContainsKey(r.PlatformId))
                .GroupBy(r => platformsBySource[r.PlatformId]).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var gone in row.Editions.Where(e => !byPlatform.ContainsKey(e.PlatformId)).ToList())
            {
                row.Editions.Remove(gone);
                db.Editions.Remove(gone);
            }
            foreach (var (platformId, releases) in byPlatform)
            {
                if (row.Editions.FirstOrDefault(e => e.PlatformId == platformId) is not { } edition)
                {
                    edition = new Edition { GameId = row.Id, PlatformId = platformId };
                    row.Editions.Add(edition);
                    db.Editions.Add(edition);
                }
                // Its own releases are replaced; those a catalogue after it added stay until that one is asked again.
                foreach (var gone in edition.Releases.Where(r => r.Source is null).ToList())
                {
                    edition.Releases.Remove(gone);
                    db.EditionReleases.Remove(gone);
                }
                // A dateless, regionless release only says it's on the platform: kept only when there's nothing more.
                var known = releases.Where(r => r.Region is not null || r.Date is not null).ToList();
                foreach (var release in (known.Count > 0 ? known : releases.Take(1)).DistinctBy(r => (r.Region, r.Date, r.Status)))
                {
                    var added = new EditionRelease { EditionId = edition.Id, Region = release.Region, Date = release.Date, Status = release.Status };
                    edition.Releases.Add(added);
                    db.EditionReleases.Add(added);
                }
                SetSerials(edition, scheme, releases);
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}

/// <summary>
/// Looks the kept games up again in the catalogue, those not looked up in 30 days or, asked for from the Scan menu, all
/// of them; and reads its platforms again when they're due. Follows each matching of games. A catalogue that can't
/// answer stops it; the rest wait for next time.
/// </summary>
public sealed class CatalogueGamesRefreshTask(CatalogueGames games) : ITaskHandler
{
    public const string TaskKind = "catalogue-games-refresh";

    /// <summary>The payload that looks up every kept game, not only those due.</summary>
    public const string All = "all";

    public string Kind => TaskKind;

    public string Title(string? payload) => "Updating the catalogue";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        if (await games.PluginAsync(ct) is null)
        {
            progress.Report("No catalogue plugin is on");
            return;
        }
        var result = await games.RefreshAsync(new Progress<int>(n => progress.Report($"{n:N0} games looked up again")), ct, all: task.PayloadJson == All);
        progress.Report($"{result.LookedUp:N0} games looked up again" + (result.Gone > 0 ? $", {result.Gone:N0} the catalogue no longer has" : "")
                        + (result.Error is { } error ? $"; stopped: {error}" : ""));
    }
}
