using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Index;
using Romdex.Contracts.Plugins.Metadata;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Plugins;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A game's cover and what the metadata plugins know of it on a platform, without a verifier: by the checksums of the
/// library's own copies of it, as a verifier's dump would be looked up, and else a picture of its box found by its name,
/// such as libretro's. Kept per game on a platform (<see cref="EditionArt"/>).
/// </summary>
public sealed partial class CoverCache
{
    private readonly ConcurrentDictionary<Guid, Task<CachedCover?>> _editionCovers = new();
    private readonly ConcurrentDictionary<Guid, Task<bool>> _editionLookups = new();

    /// <summary>A game's cover on a platform from the metadata plugins, looking it up if it's due. Null when none has one.</summary>
    public async Task<CachedCover?> GetEditionAsync(Guid editionId, CancellationToken ct)
    {
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            if (await EditionCachedAsync(db, editionId, ct) is { } cached)
                return cached;
            if (!await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Metadata && p.Enabled, ct) || !await EditionDueAsync(db, editionId, ct))
                return null;
        }
        // Not cancelled with a request, so a page that moves on doesn't waste what was found.
        return await _editionCovers.GetOrAdd(editionId, FindEditionOnceAsync).WaitAsync(ct);
    }

    /// <summary>
    /// Looks a game on a platform up by its copies' checksums, unless it was lately with the same copies: for what the
    /// plugins say of it, such as the IDs its details are found by. True when a cover was found. Throws
    /// <see cref="MetadataUnavailableException"/> when a source is busy.
    /// </summary>
    public Task<bool> LookUpEditionAsync(Guid editionId, CancellationToken ct) =>
        _editionLookups.GetOrAdd(editionId, LookUpEditionOnceAsync).WaitAsync(ct);

    /// <summary>What the plugins found of a game on a platform: the IDs, links and description, for its page.</summary>
    public static async Task<(Dictionary<string, string> Ids, Dictionary<string, string> Links, string? Description)> EditionArtAsync(
        RomdexDbContext db, Guid editionId, CancellationToken ct)
    {
        var art = await db.EditionArt.AsNoTracking().FirstOrDefaultAsync(a => a.EditionId == editionId, ct);
        return art is null ? ([], [], null) : (Read(art.IdsJson), Read(art.LinksJson), art.Description);
    }

    private static Dictionary<string, string> Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<CachedCover?> EditionCachedAsync(RomdexDbContext db, Guid editionId, CancellationToken ct)
    {
        if (await db.EditionArt.AsNoTracking().Where(a => a.EditionId == editionId).Select(a => a.CoverFile).FirstOrDefaultAsync(ct) is not { } file
            || CoverPath(file) is not { } path)
            return null;
        return new CachedCover(path, ContentType(file), File.GetLastWriteTimeUtc(path));
    }

    // Whether it's due a lookup: never looked up, or not lately, or since with other copies.
    internal static async Task<bool> EditionDueAsync(RomdexDbContext db, Guid editionId, CancellationToken ct)
    {
        var art = await db.EditionArt.AsNoTracking().FirstOrDefaultAsync(a => a.EditionId == editionId, ct);
        if (art is null)
            return true;
        var now = DateTime.UtcNow;
        var fresh = art.Error is null ? art.CoverFile is not null || art.LookedUpAt > now - NotFoundAgain : art.LookedUpAt > now - FailedAgain;
        return !fresh || !art.Copies.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            .IsSupersetOf((await CopiesAsync(db, editionId, ct)).Select(c => c.Sha1!));
    }

    // The library's copies of a game on a platform to look it up by: each copy's largest file, a few at most. Not those
    // a verifier's dump is, which are looked up as that dump.
    private static async Task<List<IndexDumpFile>> CopiesAsync(RomdexDbContext db, Guid editionId, CancellationToken ct)
    {
        var keys = await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId)
            .Where(l => !db.LibraryContents.Any(c => c.Sha1 == l.Sha1 && c.Matches.Any()))
            .Select(l => l.Sha1).OrderBy(k => k).Take(MostDumps).ToListAsync(ct);
        var contents = await db.LibraryContents.AsNoTracking().Where(c => keys.Contains(c.Sha1) && c.File!.HiddenAt == null)
            .Select(c => new { c.Sha1, c.Entry, c.File!.Path, c.Size, c.Crc32, c.Md5 }).ToListAsync(ct);
        return contents.GroupBy(c => c.Sha1, StringComparer.Ordinal).Select(g => g.First())
            .Select(c => new IndexDumpFile(Path.GetFileName(c.Entry ?? c.Path), c.Size, c.Crc32, c.Md5, c.Sha1))
            .OrderBy(f => f.Sha1, StringComparer.Ordinal).ToList();
    }

    private async Task<CachedCover?> FindEditionOnceAsync(Guid editionId)
    {
        try
        {
            await Task.Yield();
            var ct = _stopping.Token;
            // Someone is waiting on these: they go ahead of background lookups under the sources' rate limits.
            PluginHttp.Interactive.Value = true;
            await LookUpEditionAsync(editionId, ct);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            return await EditionCachedAsync(db, editionId, ct) ?? await EditionBoxAsync(editionId, ct);
        }
        catch (MetadataUnavailableException e)
        {
            logger.LogInformation("Couldn't look up a cover for now: {Message}", e.Message);
            return null;
        }
        finally
        {
            _editionCovers.TryRemove(editionId, out _);
        }
    }

    private async Task<bool> LookUpEditionOnceAsync(Guid editionId)
    {
        try
        {
            await Task.Yield();
            var ct = _stopping.Token;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            if (!await EditionDueAsync(db, editionId, ct))
                return false;
            var lookups = await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct);
            var copies = await CopiesAsync(db, editionId, ct);
            if (lookups.Count == 0 || !await db.Editions.AnyAsync(e => e.Id == editionId, ct))
                return false;

            var art = await db.EditionArt.FindAsync([editionId], ct) ?? db.EditionArt.Add(new EditionArt { EditionId = editionId }).Entity;
            art.LookedUpAt = DateTime.UtcNow;
            art.Copies = string.Join(',', copies.Select(c => c.Sha1));
            // As a dump is: every plugin asked, in your order, for each copy, what each knows put together, the first to
            // say each thing winning, until there's a cover and an ID its details are found by.
            var results = new List<DumpMetadata>();
            string? error = null;
            foreach (var copy in copies)
            {
                foreach (var (instance, lookup) in lookups)
                {
                    try
                    {
                        if (await lookup.LookUpAsync(copy, ct) is { } result)
                            results.Add(result);
                    }
                    catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
                    {
                        logger.LogInformation("{Plugin} couldn't look up {File}: {Message}", instance.Name, copy.Name, e.Message);
                        error ??= e.Message;
                    }
                    if (results.Any(r => r.CoverUrl is not null) && results.Any(r => r.Ids?.Keys.Any(DetailIds.Contains) == true))
                        break;
                }
                if (results.Any(r => r.CoverUrl is not null) && results.Any(r => r.Ids?.Keys.Any(DetailIds.Contains) == true))
                    break;
            }
            // Else by its name on the platform, from the plugins that find games so, such as one with no copies no
            // source has seen; not one a verifier's dump of it already has a cover for.
            if ((!results.Any(r => r.CoverUrl is not null) || !results.Any(r => r.Ids?.Keys.Any(DetailIds.Contains) == true))
                && !await db.DumpArt.AnyAsync(a => a.CoverFile != null
                    && db.Dumps.Any(d => d.Id == a.DumpId && db.DatLinks.Any(l => l.TitleId == d.TitleId && l.EditionId == editionId)), ct)
                && await NameQueryAsync(db, editionId, ct) is { } query)
                foreach (var (instance, lookup) in lookups)
                {
                    try
                    {
                        if (await lookup.FindAsync(query, ct) is { } result)
                            results.Add(result);
                    }
                    catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
                    {
                        logger.LogInformation("{Plugin} couldn't find {Game} by its name: {Message}", instance.Name, query.Name, e.Message);
                        error ??= e.Message;
                    }
                    if (results.Any(r => r.CoverUrl is not null) && results.Any(r => r.Ids?.Keys.Any(DetailIds.Contains) == true))
                        break;
                }
            art.Name = results.Select(r => r.Title).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? art.Name;
            art.Description = results.Select(r => r.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) ?? art.Description;
            art.IdsJson = Joined(art.IdsJson, results.Select(r => r.Ids));
            art.LinksJson = Joined(art.LinksJson, results.Select(r => r.Links));
            art.Error = results.Count == 0 ? error : null;
            var found = false;
            foreach (var cover in results.Select(r => r.CoverUrl).OfType<string>())
            {
                try
                {
                    if (await DownloadAsync(editionId, cover, art.CoverFile, ct) is { } saved)
                    {
                        (art.CoverFile, found) = (saved, true);
                        break;
                    }
                }
                catch (HttpRequestException e)
                {
                    logger.LogInformation("Couldn't download a cover: {Message}", e.Message);
                }
            }
            await db.SaveChangesAsync(ct);
            return found || art.CoverFile is not null && CoverPath(art.CoverFile) is not null;
        }
        finally
        {
            _editionLookups.TryRemove(editionId, out _);
        }
    }

    /// <summary>A game on a platform as a metadata plugin finds it by its name: its names, the platform's and the year it came out there.</summary>
    public static async Task<GameNameQuery?> NameQueryAsync(RomdexDbContext db, Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new { e.Game!.Name, e.Game.OtherNamesJson, e.Platform!.Key, Dates = e.Releases.Where(r => r.Date != null).Select(r => r.Date!).ToList() })
            .FirstOrDefaultAsync(ct);
        if (edition is null || KnownSystems.All.FirstOrDefault(s => s.Short == edition.Key) is not { } platform)
            return null;
        var year = edition.Dates.Where(d => d.Length >= 4 && int.TryParse(d[..4], out _)).Select(d => int.Parse(d[..4])).DefaultIfEmpty().Min();
        return new GameNameQuery(edition.Name, GameNames.OtherNames(edition.OtherNamesJson), [.. platform.Dats, .. platform.Also ?? [], platform.Short], year > 0 ? year : null);
    }

    // A picture of its box, from a plugin that finds one by its name, such as libretro's, kept as its cover.
    private async Task<CachedCover?> EditionBoxAsync(Guid editionId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        if (await EditionImageQueryAsync(db, editionId, ct) is not { } game)
            return null;
        foreach (var (instance, plugin) in await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct))
        {
            IReadOnlyList<GameImage> images;
            try
            {
                images = await plugin.ImagesAsync(game, ct);
            }
            catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("{Plugin} couldn't look for a game's box: {Message}", instance.Name, e.Message);
                continue;
            }
            if (images.FirstOrDefault(i => i.Kind == BoxKind) is not { } box)
                continue;
            var art = await db.EditionArt.FindAsync([editionId], ct) ?? db.EditionArt.Add(new EditionArt { EditionId = editionId }).Entity;
            try
            {
                if (await DownloadAsync(editionId, box.Url, art.CoverFile, ct) is not { } saved)
                    continue;
                art.CoverFile = saved;
            }
            catch (HttpRequestException e)
            {
                logger.LogInformation("Couldn't download a box from {Plugin}: {Message}", instance.Name, e.Message);
                continue;
            }
            await db.SaveChangesAsync(ct);
            return await EditionCachedAsync(db, editionId, ct);
        }
        return null;
    }

    /// <summary>
    /// What to ask for pictures of a game on a platform by, without a verifier's dumps: the platform's DAT name, and the
    /// names its dumps would have, the library's copies' first, then the catalogue's name with each region it came out
    /// in, as No-Intro and Redump write them; with the IDs given and those the plugins found. Null when it isn't kept.
    /// </summary>
    public static async Task<GameImageQuery?> EditionImageQueryAsync(RomdexDbContext db, Guid editionId, CancellationToken ct,
        IReadOnlyDictionary<string, string>? ids = null)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new { e.Game!.Name, e.Platform!.Key, Regions = e.Releases.Where(r => r.Region != null).Select(r => r.Region!).ToList() })
            .FirstOrDefaultAsync(ct);
        if (edition is null || KnownSystems.All.FirstOrDefault(s => s.Short == edition.Key) is not { } platform)
            return null;
        var names = new List<string>();
        var keys = await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.Sha1).ToListAsync(ct);
        foreach (var path in await db.LibraryContents.AsNoTracking().Where(c => keys.Contains(c.Sha1)).Select(c => c.Entry ?? c.File!.Path).ToListAsync(ct))
            names.Add(Path.GetFileNameWithoutExtension(path));
        names.AddRange(DumpNamesOf(edition.Name, edition.Regions));
        var all = new Dictionary<string, string>(ids ?? new Dictionary<string, string>());
        foreach (var (key, value) in (await EditionArtAsync(db, editionId, ct)).Ids)
            all.TryAdd(key, value);
        return new GameImageQuery(platform.Dats[0], names.Distinct(StringComparer.Ordinal).ToList(), all);
    }

    /// <summary>
    /// The names a game's dumps would likely have, as No-Intro and Redump write them, from the catalogue's name and the
    /// regions it came out in: <c>The Legend of Kites: Return</c> in North America as <c>Legend of Kites, The - Return (USA)</c>
    /// and <c>The Legend of Kites - Return (USA)</c>; with those of several regions, and the World's.
    /// </summary>
    internal static IReadOnlyList<string> DumpNamesOf(string name, IReadOnlyCollection<string> catalogueRegions)
    {
        var titles = new List<string>();
        var dashed = name.Replace(": ", " - ").Trim();
        foreach (var article in new[] { "The ", "A ", "An " })
            if (dashed.StartsWith(article, StringComparison.Ordinal))
            {
                var rest = dashed[article.Length..];
                var dash = rest.IndexOf(" - ", StringComparison.Ordinal);
                titles.Add(dash < 0 ? $"{rest}, {article.Trim()}" : $"{rest[..dash]}, {article.Trim()}{rest[dash..]}");
            }
        titles.Add(dashed);
        var regions = catalogueRegions.Distinct().Select(LibraryEditions.DatRegion).ToList();
        var tags = regions.Select(r => $"({r})").ToList();
        if (regions.Count > 1)
            tags.Insert(0, $"({string.Join(", ", regions.Where(r => r != "World"))})");
        tags.Add("(World)");
        return titles.SelectMany(t => tags.Select(tag => $"{t} {tag}")).Distinct(StringComparer.Ordinal).ToList();
    }
}
