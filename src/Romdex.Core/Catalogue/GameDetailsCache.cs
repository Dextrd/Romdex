using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Metadata;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Plugins;

namespace Romdex.Core.Catalogue;

/// <summary>
/// What each game is, for its page: the details the metadata plugins give by the IDs its dumps were found with, such
/// as Wikipedia's by the article Hasheous links it to, with the links and description the lookups found. Kept, and
/// given at once each time a page asks, while the game is looked up again: what a source knows of a game grows, and
/// a lookup that found little, such as by a DAT's checksums a source didn't know, isn't kept as all there is. What's
/// new replaces what's kept as it comes; what a lookup didn't find stays as it was.
/// </summary>
public sealed partial class GameDetailsCache(IServiceScopeFactory scopes, ILogger<GameDetailsCache> logger) : IDisposable
{
    /// <summary>
    /// How soon a game's page can be opened again without it being looked up again: what's kept is the answer within it,
    /// so going back and forth, and the page looking up the game's other versions, don't ask the sources over and over.
    /// </summary>
    public static readonly TimeSpan CheckedLately = TimeSpan.FromMinutes(10);

    // Changed when what's kept of a game changes, such as when its series' games were added, so it's looked up again.
    private const int KeptVersion = 6;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<Guid, Task<GameInfo>> _finding = new();
    // What's been found of each game being looked up, so far.
    private readonly ConcurrentDictionary<Guid, GameInfo> _soFar = new();
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// A game on a platform, as far as the plugins know it, by the catalogue's IDs for it and the DAT titles that are it,
    /// if it's found within <paramref name="patience"/>; else what's been found so far, marked as loading.
    /// </summary>
    public Task<GameInfo> GetSoFarAsync(EditionAbout edition, TimeSpan patience, CancellationToken ct) =>
        SoFarAsync(edition.Key, EditionSubject(edition), patience, ct);

    private async Task<GameInfo> SoFarAsync(Guid key, Func<RomdexDbContext, CancellationToken, Task<Subject?>> subject, TimeSpan patience, CancellationToken ct)
    {
        var finding = _finding.GetOrAdd(key, id => FindOnceAsync(id, subject));
        if (await Task.WhenAny(finding, Task.Delay(patience, ct)) == finding)
            return await finding;
        return (_soFar.GetValueOrDefault(key) ?? GameInfo.Empty) with { Loading = true };
    }

    /// <summary>A game on a platform, to say what it is.</summary>
    /// <param name="Key">What it's kept by: Romdex's ID for the edition, or one made from the catalogue's IDs for one not kept.</param>
    /// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
    /// <param name="Ids">The catalogue's IDs for the game, such as IGDB's and its slug.</param>
    /// <param name="TitleIds">The DAT titles that are the game on the platform, whose dumps a metadata plugin may know.</param>
    /// <param name="OtherTitleIds">
    /// The DAT titles that are the game on its other platforms: their dumps' IDs to look it up by, such as its Wikipedia
    /// article, are borrowed where its own have none.
    /// </param>
    /// <param name="Name">The catalogue's name for a game Romdex doesn't keep, to find pictures of by; a kept one's is read.</param>
    /// <param name="Regions">The catalogue's regions a game Romdex doesn't keep came out in on the platform.</param>
    /// <param name="CatalogueId">The catalogue's ID for the game, for its screenshots.</param>
    public sealed record EditionAbout(Guid Key, string Platform, IReadOnlyDictionary<string, string> Ids, IReadOnlyList<Guid> TitleIds,
        IReadOnlyList<Guid>? OtherTitleIds = null, string? Name = null, IReadOnlyList<string>? Regions = null, string? CatalogueId = null);

    // What's looked up about one game: its platform's names, the IDs, links and description it's found by, what to ask
    // for its pictures by, and where its pictures are served.
    private sealed record Subject(
        IReadOnlyList<string> System,
        Func<CancellationToken, Task<(Dictionary<string, string> Ids, Dictionary<string, string> Links, string? Description)>> Art,
        Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<GameImageQuery?>> Images,
        string ImagePath,
        IReadOnlySet<string> Self,
        Func<CoverCache, CancellationToken, Task>? LookUp = null,
        Func<IServiceProvider, CancellationToken, Task<IReadOnlyList<GameImage>>>? Shots = null);

    private Func<RomdexDbContext, CancellationToken, Task<Subject?>> EditionSubject(EditionAbout edition) => (db, ct) =>
    {
        var dat = KnownSystems.All.FirstOrDefault(s => s.Short == edition.Platform)?.Dats.FirstOrDefault();
        return Task.FromResult<Subject?>(new Subject(SystemNames.Names(dat ?? edition.Platform),
            async c =>
            {
                // The catalogue's IDs first, then what a metadata plugin found of the DAT titles' dumps.
                var ids = new Dictionary<string, string>(edition.Ids);
                var links = new Dictionary<string, string>();
                string? description = null;
                foreach (var titleId in edition.TitleIds)
                {
                    var art = await ArtAsync(db, titleId, c);
                    foreach (var (key, value) in art.Ids)
                        ids.TryAdd(key, value);
                    foreach (var (key, value) in art.Links)
                        links.TryAdd(key, value);
                    description ??= art.Description;
                }
                // Then what they found by the library's own copies of it, with no verifier needed.
                var own = await CoverCache.EditionArtAsync(db, edition.Key, c);
                foreach (var (key, value) in own.Ids)
                    ids.TryAdd(key, value);
                foreach (var (key, value) in own.Links)
                    links.TryAdd(key, value);
                description ??= own.Description;
                // The game on its other platforms is the same game: what it's looked up by there does here too.
                foreach (var titleId in edition.OtherTitleIds ?? [])
                {
                    if (CoverCache.DetailIds.All(ids.ContainsKey))
                        break;
                    foreach (var (key, value) in (await ArtAsync(db, titleId, c)).Ids)
                        if (CoverCache.DetailIds.Contains(key))
                            ids.TryAdd(key, value);
                }
                return (ids, links, description);
            },
            async (ids, c) =>
            {
                if (dat is null)
                    return null;
                // The DAT's dumps of it, the library's first; then the names its dumps would have, by the library's copies
                // and the catalogue's name, for a plugin that finds pictures by them, such as libretro's.
                var names = await db.Dumps.AsNoTracking().Where(d => edition.TitleIds.Contains(d.TitleId))
                    .OrderByDescending(d => db.LibraryMatches.Any(m => m.DumpFile!.DumpId == d.Id)).ThenBy(d => d.Name).Select(d => d.Name).ToListAsync(c);
                if (await CoverCache.EditionImageQueryAsync(db, edition.Key, c, ids) is { } kept)
                    return kept with { System = dat, DumpNames = names.Concat(kept.DumpNames).Distinct(StringComparer.Ordinal).ToList() };
                if (edition.Name is { } name)
                    names.AddRange(CoverCache.DumpNamesOf(name, edition.Regions ?? []));
                return new GameImageQuery(dat, names.Distinct(StringComparer.Ordinal).ToList(), ids);
            },
            $"api/v1/about/{edition.Key}/images", edition.Ids.Values.ToHashSet(StringComparer.Ordinal),
            // Each DAT title's dumps, and the library's copies of it, looked up by their checksums unless they were lately.
            async (covers, c) =>
            {
                foreach (var titleId in edition.TitleIds)
                    await covers.LookUpTitleAsync(titleId, c);
                try
                {
                    await covers.LookUpEditionAsync(edition.Key, c);
                }
                catch (MetadataUnavailableException e)
                {
                    logger.LogInformation("Couldn't look up a game for now: {Message}", e.Message);
                }
            },
            // The catalogue's own screenshots of it, where a metadata plugin has none.
            async (services, c) =>
            {
                if (edition.CatalogueId is not { } id)
                    return [];
                try
                {
                    var (source, urls) = await services.GetRequiredService<CatalogueGames>().ScreenshotsAsync(id, c);
                    return urls.Select(u => new GameImage(ScreenshotKind, u, source)).ToList();
                }
                catch (Exception e) when (e is CatalogueUnavailableException or HttpRequestException)
                {
                    logger.LogInformation("Couldn't ask the catalogue for a game's screenshots for now: {Message}", e.Message);
                    return [];
                }
            }));
    };

    private const string ScreenshotKind = "screenshot";

    private async Task<GameInfo> FindOnceAsync(Guid key, Func<RomdexDbContext, CancellationToken, Task<Subject?>> find)
    {
        try
        {
            await Task.Yield();
            // Not cancelled with a request, so a page that moves on doesn't waste what was found.
            var ct = _stopping.Token;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            var plugins = await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct);
            if (await find(db, ct) is not { } subject)
                return GameInfo.Empty;
            var system = subject.System;

            // What's kept, at once, while the game is looked up again.
            var (_, links, description) = await subject.Art(ct);
            var kept = await db.GameAbout.AsNoTracking().FirstOrDefaultAsync(a => a.TitleId == key, ct);
            var keptDetails = ReadFound(kept?.DetailsJson);
            var keptImages = Read<List<GameImage>>(kept?.ImagesJson) ?? [];
            var series = new Series(scope.ServiceProvider, subject.Self);
            _soFar[key] = Info(subject.ImagePath, keptDetails, keptImages, links, description, system) with { InSeries = await series.OfAsync(keptDetails?.Details, ct) };

            // What the game's copies and dumps are found as, looked up first where they're due, for the IDs its details
            // are found by.
            if (subject.LookUp is { } lookUp)
                await lookUp(scope.ServiceProvider.GetRequiredService<CoverCache>(), ct);

            // Each plugin's details as they come, where nothing was kept; what was kept stays until they're all in.
            var (details, images) = await DetailsAsync(db, key, (await subject.Art(ct)).Ids, plugins, subject.Images,
                subject.Shots is { } shots ? c => shots(scope.ServiceProvider, c) : null, soFar =>
            {
                if (keptDetails is null)
                    _soFar[key] = Info(subject.ImagePath, soFar, keptImages, links, description, system);
            }, ct);
            return Info(subject.ImagePath, details, images, links, description, system) with { InSeries = await series.OfAsync(details?.Details, ct, search: true) };
        }
        catch (OperationCanceledException)
        {
            return GameInfo.Empty;
        }
        finally
        {
            _finding.TryRemove(key, out _);
            _soFar.TryRemove(key, out _);
        }
    }

    // The IDs, links and description the title's dumps were found with, the best dump's first: one the library has,
    // then one with a cover.
    private static async Task<(Dictionary<string, string> Ids, Dictionary<string, string> Links, string? Description)> ArtAsync(
        RomdexDbContext db, Guid titleId, CancellationToken ct)
    {
        var found = await db.DumpArt.AsNoTracking()
            .Join(db.Dumps.Where(d => d.TitleId == titleId), a => a.DumpId, d => d.Id, (a, d) => new { Art = a, d.Id })
            .OrderByDescending(x => db.LibraryMatches.Any(m => m.DumpFile!.DumpId == x.Id))
            .ThenByDescending(x => x.Art.CoverFile != null)
            .Select(x => x.Art)
            .ToListAsync(ct);
        return (Merge(found.Select(a => a.IdsJson)), Merge(found.Select(a => a.LinksJson)),
            found.Select(a => a.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)));
    }

    // The plugins' details and pictures, kept from last time when it was within CheckedLately and the game is known by
    // the same IDs with the same plugins on; else asked again. The first plugin to say each thing wins. The plugins are
    // asked all at once, and what they've said so far is told as each answers.
    private async Task<(Found?, IReadOnlyList<GameImage>)> DetailsAsync(RomdexDbContext db, Guid key, IReadOnlyDictionary<string, string> ids,
        IReadOnlyList<(PluginInstance Instance, IMetadataPlugin Plugin)> plugins, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<GameImageQuery?>> query,
        Func<CancellationToken, Task<IReadOnlyList<GameImage>>>? shots, Action<Found?> found, CancellationToken ct)
    {
        var idsJson = JsonSerializer.Serialize(new
        {
            kept = KeptVersion,
            ids = ids.OrderBy(i => i.Key, StringComparer.Ordinal).ToDictionary(),
            plugins = plugins.Select(p => p.Instance.Id),
        });
        var about = await db.GameAbout.FindAsync([key], ct);
        var now = DateTime.UtcNow;
        if (about is not null && about.IdsJson == idsJson && about.ImagesJson is not null && about.LookedUpAt > now - CheckedLately)
            return (ReadFound(about.DetailsJson), Read<List<GameImage>>(about.ImagesJson) ?? []);

        about ??= db.GameAbout.Add(new GameAbout { TitleId = key }).Entity;
        var game = await query(ids, ct);
        // Each plugin's answer in its place, so the first plugin's still wins whichever answers first.
        var answers = new GameDetails?[plugins.Count];
        var pictures = new IReadOnlyList<GameImage>[plugins.Count];
        string? error = null;
        var gate = new object();
        await Task.WhenAll(plugins.Select(async (p, i) =>
        {
            try
            {
                if (ids.Count > 0 && await p.Plugin.DetailsAsync(ids, ct) is { } details)
                    lock (gate)
                    {
                        answers[i] = details;
                        found(Merge(answers.OfType<GameDetails>().Select(Found.Of).ToList()));
                    }
                if (game is not null)
                    pictures[i] = await p.Plugin.ImagesAsync(game, ct);
            }
            catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or JsonException)
            {
                logger.LogInformation("Couldn't look up a game's details for now: {Message}", e.Message);
                error = e.Message;
            }
        }));
        var merged = Merge(answers.OfType<GameDetails>().Select(Found.Of).ToList());
        // A box is the game's cover, not one of its pictures (CoverCache).
        var images = pictures.Where(p => p is not null).SelectMany(p => p).Where(i => i.Kind != CoverCache.BoxKind).ToList();
        // What was found before fills in what a lookup that failed didn't find, until it can be looked up again.
        if (error is not null)
        {
            if (ReadFound(about.DetailsJson) is { } before)
                merged = Merge(merged is null ? [before] : [merged, before]);
            if (images.Count == 0 && Read<List<GameImage>>(about.ImagesJson) is { Count: > 0 } pictured)
                images = pictured;
        }
        // Each kind from the first plugin that has it, which may have several, such as screenshots; then the catalogue's
        // own screenshots, which are of the game as it's played rather than of one dump.
        images = images.GroupBy(i => i.Kind).SelectMany(kind => kind.Where(i => i.Source == kind.First().Source)).DistinctBy(i => i.Url).ToList();
        if (shots is not null)
            images = [.. images, .. (await shots(ct)).Where(s => images.All(i => i.Url != s.Url))];
        (about.LookedUpAt, about.IdsJson, about.Error) = (now, idsJson, error);
        about.DetailsJson = merged is null ? null : JsonSerializer.Serialize(merged, Json);
        about.ImagesJson = JsonSerializer.Serialize(images, Json);
        await db.SaveChangesAsync(ct);
        return (merged, images);
    }

    /// <summary>The pictures of a game on a platform, as the plugins gave them, by their place in the list its page is given.</summary>
    public static async Task<GameImage?> ImageAsync(RomdexDbContext db, Guid key, int index, CancellationToken ct) =>
        await db.GameAbout.AsNoTracking().Where(a => a.TitleId == key).Select(a => a.ImagesJson).FirstOrDefaultAsync(ct) is { } json
        && Read<List<GameImage>>(json) is { } images && index >= 0 && index < images.Count
            ? images[index]
            : null;

    // The title's system and dumps, as its DAT names them: those the library has first, then the one preferred, so
    // pictures are of the version people have.
    internal static async Task<GameImageQuery?> ImageQueryAsync(RomdexDbContext db, Guid titleId, IReadOnlyDictionary<string, string> ids, CancellationToken ct)
    {
        var title = await db.Titles.AsNoTracking().Where(t => t.Id == titleId)
            .Select(t => new { System = t.System!.Name, t.PreferredDumpId }).FirstOrDefaultAsync(ct);
        if (title is null)
            return null;
        var dumps = await db.Dumps.AsNoTracking().Where(d => d.TitleId == titleId)
            .OrderByDescending(d => db.LibraryMatches.Any(m => m.DumpFile!.DumpId == d.Id))
            .ThenByDescending(d => d.Id == title.PreferredDumpId)
            .ThenBy(d => d.Name)
            .Select(d => d.Name)
            .ToListAsync(ct);
        return new GameImageQuery(title.System, dumps, ids);
    }

    // The details with where their reviews are from, which may not be where the rest is from: to credit them.
    internal sealed record Found(GameDetails Details, string? ScoresSource = null, string? ScoresUrl = null)
    {
        public static Found Of(GameDetails details) => details.Scores is { Count: > 0 }
            ? new(details, details.Source, details.SourceUrl)
            : new(details);
    }

    private static Found? ReadFound(string? json) => Read<Found>(json) is { Details: not null } found ? found : null;

    private static Found? Merge(IReadOnlyList<Found> found)
    {
        if (found.Count == 0)
            return null;
        var all = found.Select(f => f.Details).ToList();
        IReadOnlyList<T>? First<T>(Func<GameDetails, IReadOnlyList<T>?> pick) => all.Select(pick).FirstOrDefault(l => l is { Count: > 0 });
        var summary = all.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Summary));
        var scored = found.FirstOrDefault(f => f.Details.Scores is { Count: > 0 });
        return new Found(new GameDetails(summary?.Source ?? all[0].Source, summary?.SourceUrl ?? all[0].SourceUrl, summary?.Summary,
            First(d => d.Released), First(d => d.Developers), First(d => d.Publishers), First(d => d.Genres), First(d => d.Modes), First(d => d.Series),
            First(d => d.Credits), First(d => d.Scores), First(d => d.Ratings), First(d => d.SeriesGames)), scored?.ScoresSource, scored?.ScoresUrl);
    }

    private static T? Read<T>(string? json) where T : class
    {
        try
        {
            return json is null ? null : JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Each lookup's IDs or links together, the first to give each one winning.
    private static Dictionary<string, string> Merge(IEnumerable<string> json)
    {
        var merged = new Dictionary<string, string>();
        foreach (var one in json)
        {
            Dictionary<string, string>? found;
            try
            {
                found = JsonSerializer.Deserialize<Dictionary<string, string>>(one);
            }
            catch (JsonException)
            {
                continue;
            }
            foreach (var (key, value) in found ?? [])
                if (value.Length > 0)
                    merged.TryAdd(key, value);
        }
        return merged;
    }

    // Whether a platform, or one of a list of them such as "Xbox, PS2", is the system.
    private static bool IsSystem(string platforms, IReadOnlyList<string> system) =>
        platforms.Split(',', StringSplitOptions.TrimEntries).Any(p => system.Contains(p, StringComparer.OrdinalIgnoreCase));

    // Magazines about one maker's systems, whose scores are for those even where they don't say so.
    private static readonly string[] Nintendo = ["GB", "GBC", "GBA", "NES", "FDS", "SNES", "N64", "64DD", "GC", "Wii", "Wii U", "DS", "DSi", "3DS", "VB"];
    private static readonly string[] PlayStation = ["PS1", "PS2", "PS3", "PSP", "PSV"];
    private static readonly Dictionary<string, string[]> MagazinesFor = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Nintendo Power"] = Nintendo,
        ["Nintendo Life"] = Nintendo,
        ["Nintendo World Report"] = Nintendo,
        ["NGamer"] = Nintendo,
        ["N64 Magazine"] = ["N64"],
        ["NGC Magazine"] = ["GC"],
        ["Official Xbox Magazine"] = ["XBOX", "X360"],
        ["Official Xbox Magazine (UK)"] = ["XBOX", "X360"],
        ["Official PlayStation Magazine"] = PlayStation,
        ["Official PlayStation Magazine (UK)"] = PlayStation,
        ["PlayStation Magazine"] = PlayStation,
    };

    /// <summary>A reviewer's score as given for the system, as <see cref="ScoreHere(string, IReadOnlyList{string})"/>; none from a magazine about others.</summary>
    public static string? ScoreHere(string reviewer, string score, IReadOnlyList<string> system) =>
        MagazinesFor.TryGetValue(reviewer, out var only) && !only.Any(s => system.Contains(s, StringComparer.OrdinalIgnoreCase))
            ? null
            : ScoreHere(score, system);

    /// <summary>
    /// A score as given for the system: of one given for each platform, such as <c>(GC &amp; Xbox) 4.8/10 · (PS2) 4.7/10</c>
    /// or <c>XBOX: 73/100 · GCN: 72/100</c>, the system's alone, and none when it's only for others; one given without
    /// platforms as it is.
    /// </summary>
    public static string? ScoreHere(string score, IReadOnlyList<string> system)
    {
        var parts = Parts(score).Select(Tagged).ToList();
        if (parts.All(p => p.Platforms is null))
            return score;
        var mine = parts.Where(p => p.Platforms?.Any(t => system.Contains(t, StringComparer.OrdinalIgnoreCase)) == true).ToList();
        // Else what it gave without saying for which, which is more likely all of them than one it didn't name.
        if (mine.Count == 0)
            mine = parts.Where(p => p.Platforms is null).ToList();
        return mine.Count == 0 ? null : string.Join(" · ", mine.Select(p => p.Score));
    }

    /// <summary>
    /// One score of what a reviewer gave the game on the platform: of reviews in several years, such as
    /// <c>9.75/10 (1996) · 9/10 (2007)</c>, the last given by a year after the platform's release, else the first; of
    /// several reviewers' scores out of the same, such as <c>9.5/10, 9/10, 9.5/10, 9.5/10</c>, their average.
    /// </summary>
    /// <param name="released">The year the game came out on the platform, if it's known.</param>
    public static string Settle(string score, int? released)
    {
        var parts = Parts(score);
        var dated = parts.Select(p => (Match: Dated().Match(p), Part: p)).ToList();
        if (dated.Count > 1 && dated.All(d => d.Match.Success))
        {
            var byYear = dated.Select(d => (Year: int.Parse(d.Match.Groups["year"].Value, System.Globalization.CultureInfo.InvariantCulture),
                Score: d.Match.Groups["score"].Value.Trim())).OrderBy(d => d.Year).ToList();
            score = (released is { } year && byYear.LastOrDefault(d => d.Year <= year + 1) is { Score: not null } nearest ? nearest : byYear[0]).Score;
        }
        var each = score.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => OutOf().Match(p)).ToList();
        if (each.Count > 1 && each.All(m => m.Success) && each.Select(m => m.Groups["of"].Value).Distinct().Count() == 1)
        {
            var average = each.Average(m => double.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture));
            score = $"{Math.Round(average, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}/{each[0].Groups["of"].Value}";
        }
        return score;
    }

    // A score's parts, as Wikipedia's lines of it are joined, without what ended each line, such as a comma before the
    // next: "9.75/10 (1996), · 9/10 (2007)" is "9.75/10 (1996)" and "9/10 (2007)".
    private static string[] Parts(string score) =>
        score.Split(" · ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd(',', ';', ' ')).Where(p => p.Length > 0).ToArray();

    [GeneratedRegex(@"^(?<score>.+?)\s*\((?<year>(?:19|20)\d\d)\)$")]
    private static partial Regex Dated();

    [GeneratedRegex(@"^(?<n>\d+(?:\.\d+)?)\s*/\s*(?<of>\d+)$")]
    private static partial Regex OutOf();

    // One platform's part of a score: "(GC & Xbox) 4.8/10", "4.8/10 (GC)" or "GC: 4.8/10", with its platforms; none
    // when it names none, such as "8/10 (Japan)".
    private static (IReadOnlyList<string>? Platforms, string Score) Tagged(string part)
    {
        foreach (var pattern in new[] { @"^\((?<on>[^)]+)\)\s*(?<score>.+)$", @"^(?<score>.+?)\s*\((?<on>[^)]+)\)$", @"^(?<on>[^:]{1,40}):\s*(?<score>.+)$" })
        {
            var match = Regex.Match(part, pattern);
            if (!match.Success)
                continue;
            var on = Regex.Split(match.Groups["on"].Value, @"\s*(?:&|,|/|\band\b)\s*").Where(p => p.Length > 0).ToList();
            if (on.Count > 0 && on.All(SystemNames.IsPlatform))
                return (on, match.Groups["score"].Value.Trim());
        }
        return (null, part);
    }

    private static GameInfo Info(string imagePath, Found? found, IReadOnlyList<GameImage> images, IReadOnlyDictionary<string, string> links,
        string? description, IReadOnlyList<string> system)
    {
        var details = found?.Details;
        // The releases on this platform, where the plugins say which were where.
        var released = details?.Released ?? [];
        var here = released.Where(r => r.Platform is { } platform && IsSystem(platform, system)).ToList();
        if (here.Count > 0)
            released = here;
        // The year it first came out on the platform, for the review of it then.
        var year = here.Select(r => r.Date is { Length: >= 4 } d && int.TryParse(d[..4], out var y) ? y : (int?)null).Min();
        var (summary, source, url) = details?.Summary is { } text ? (text, details.Source, details.SourceUrl)
            : description is not null ? (description, "Hasheous, written by AI", (string?)null)
            : (null, null, null);
        var allLinks = links.Select(l => new GameLink(l.Key, l.Value)).ToList();
        // The page the details came from, in place of a link to the same site's, which may be written another way.
        if (details?.SourceUrl is { } page && allLinks.All(l => l.Url != page))
        {
            allLinks.RemoveAll(l => l.Site.Equals(details.Source, StringComparison.OrdinalIgnoreCase));
            allLinks.Add(new GameLink(details.Source, page));
        }
        return new GameInfo(summary, source, url,
            released.OrderBy(r => r.Date, StringComparer.Ordinal).Select(r => new ReleaseDate(r.Region, r.Date, here.Count > 0 ? null : r.Platform)).ToList(),
            details?.Developers ?? [], details?.Publishers ?? [], details?.Genres ?? [], details?.Modes ?? [], details?.Series ?? [],
            (details?.Credits ?? []).Select(c => new Credit(c.Role, c.Names)).ToList(),
            (details?.Scores ?? []).Select(s => ScoreHere(s.Reviewer, s.Score, system) is { } score
                ? Settle(score, year) is var one && one != score ? new ReviewScore(s.Reviewer, one, score) : new ReviewScore(s.Reviewer, score)
                : null).OfType<ReviewScore>().ToList(),
            allLinks.OrderBy(l => l.Site, StringComparer.OrdinalIgnoreCase).ToList(),
            (details?.Ratings ?? []).Select(r => new AgeRating(r.Board, r.Rating, r.Name)).ToList(),
            // Served by the core, which fetches and keeps each the first time it's shown.
            images.Select((image, i) => new Screenshot(image.Kind, $"{imagePath}/{i}", image.Source)).ToList())
        {
            ScoresSource = found?.ScoresSource,
            ScoresUrl = found?.ScoresUrl,
        };
    }

    // The games of each series the game is in, as tiles: those kept, else found by searching the catalogue for the
    // names the series gives, and kept only as tiles. Searched for only when asked to, as once the details are in.
    // Listed as Search lists games: on every platform, without the game itself, the most widely released first, and each
    // game once, in the first series it's in, such as Sonic Adventure before the Sonic the Hedgehog games.
    private sealed class Series(IServiceProvider services, IReadOnlySet<string> self)
    {
        private sealed record Tile(string SourceId, string Name, string Kind, IReadOnlyList<string> Platforms, string? Released,
            IReadOnlyList<string> OtherNames, Guid? KeptId, bool Cover);

        public async Task<IReadOnlyList<SeriesGames>> OfAsync(GameDetails? details, CancellationToken ct, bool search = false)
        {
            if (details?.SeriesGames is not { Count: > 0 } all)
                return [];
            var db = services.GetRequiredService<RomdexDbContext>();
            var kept = await db.Games.AsNoTracking().Where(g => !g.Local)
                .Select(g => new
                {
                    g.Id, g.SourceId, g.Name, g.Kind, g.OtherNamesJson, g.CoverUrl,
                    Platforms = g.Editions.Select(e => e.Platform!.Key).ToList(),
                    Released = g.Editions.SelectMany(e => e.Releases).Where(r => r.Date != null).Select(r => r.Date).Min(),
                })
                .ToListAsync(ct);
            var byName = new Dictionary<string, Tile>(StringComparer.Ordinal);
            foreach (var g in kept)
            {
                var tile = new Tile(g.SourceId, g.Name, g.Kind.ToString(), g.Platforms.Distinct().Order(StringComparer.Ordinal).ToList(), g.Released,
                    GameNames.OtherNames(g.OtherNamesJson), g.Id, CatalogueGames.SafeCover(g.CoverUrl) is not null);
                foreach (var name in tile.OtherNames.Prepend(g.Name))
                    byName.TryAdd(Games.Key(name), tile);
            }

            // Those not kept, from the catalogue.
            var names = all.SelectMany(s => s.Games).Where(n => !byName.ContainsKey(Games.Key(n))).ToList();
            if (names.Count > 0)
                foreach (var (key, tile) in await services.GetRequiredService<CatalogueGames>().TilesAsync(names, search, ct))
                    byName[key] = new Tile(tile.Game.Id, tile.Game.Name, tile.Game.Kind.ToString(), tile.Platforms.Order(StringComparer.Ordinal).ToList(),
                        tile.Game.Releases.Where(r => r.Date is not null).Select(r => r.Date!).Order(StringComparer.Ordinal).FirstOrDefault(),
                        (tile.Game.OtherNames ?? []).Select(n => n.Name).ToList(), tile.KeptId, CatalogueGames.SafeCover(tile.Game.Cover) is not null);

            var shown = new HashSet<string>(self, StringComparer.Ordinal);
            var found = new List<(string Name, List<Tile> Games)>();
            foreach (var series in all)
            {
                var listed = series.Games.Select(name => byName.GetValueOrDefault(Games.Key(name))).OfType<Tile>()
                    .Where(t => t.Platforms.Count > 0 && shown.Add(t.SourceId))
                    .OrderByDescending(t => t.Platforms.Count).ToList();
                if (listed.Count > 0)
                    found.Add((series.Name, listed));
            }
            if (found.Count == 0)
                return [];
            var have = await services.GetRequiredService<Library.LibraryEditions>()
                .HaveAsync(found.SelectMany(f => f.Games).Select(t => t.KeptId).OfType<Guid>().ToList(), ct);
            return found.Select(f => new SeriesGames(f.Name, f.Games.Select(t => new CatalogueGameResult(t.SourceId, t.Name, t.Kind,
                    t.Platforms, t.Released, t.OtherNames, [], t.KeptId,
                    t.Cover ? Api.CatalogueEndpoints.CatalogueCoverPath(t.SourceId) : null, t.KeptId is { } id ? have.GetValueOrDefault(id) ?? [] : []))
                .ToList())).ToList();
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
