using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Library;

/// <summary>
/// The library as the catalogue sees it: the games you have on each platform, each one an edition of a catalogue game,
/// from the links between your files and the games. Only files Romdex reads count: not hidden ones, not BIOS.
/// </summary>
public sealed class LibraryEditions(RomdexDbContext db, LibraryIdentifier identifier, Preferences preferences, Marks.MarkService marks, CatalogueGames catalogue)
{
    // An edition you have, with what's known of your copies of it: each copy's regions, the DATs' where they said, else
    // the catalogue's.
    private sealed record Held(Guid EditionId, Guid GameId, string CatalogueId, string Name, string OtherNamesJson, string Platform, IReadOnlyList<string> Regions,
        int Files, int Verified, DateTime AddedAt, bool HasCover, IReadOnlyList<IReadOnlyList<string>> Copies, int Bad);

    private async Task<List<Held>> HeldAsync(CancellationToken ct)
    {
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        // A game's updates and DLC are on its page, not games of their own; but one the core catalogue has an entry for,
        // such as a big expansion, has a page of its own, so it's here too. An update never has.
        var addOns = AddOnNames.Kinds;
        var core = (await catalogue.PluginAsync(ct))?.Scheme ?? "";
        var links = (await db.CopyLinks.AsNoTracking()
                .Where(l => l.Edition!.Game!.ParentGameId == null || !addOns.Contains(l.Edition.Game.Kind)
                    || l.Edition.Game.Kind != Contracts.Plugins.Catalogue.CatalogueGameKind.Update
                    && (l.Edition.Game.Scheme == core || l.Edition.Game.ExternalIds.Any(x => x.Scheme == core)))
                .Select(l => new
                {
                    l.Sha1, l.EditionId, l.Regions, l.DatRegions, l.Check, l.LinkedAt, l.Edition!.GameId, l.Edition.Game!.SourceId, l.Edition.Game.Name, l.Edition.Game.OtherNamesJson,
                    l.Edition.Game.CoverUrl, Platform = l.Edition.Platform!.Key,
                })
                .ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1));
        return links.GroupBy(l => l.EditionId)
            .Select(g => new Held(g.Key, g.First().GameId, g.First().SourceId, g.First().Name, g.First().OtherNamesJson, g.First().Platform,
                Order(g.SelectMany(l => l.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries))),
                g.Count(), g.Count(l => l.Check == LinkCheck.Confirmed), g.Max(l => l.LinkedAt), g.First().CoverUrl is not null,
                g.Select(l => FineRegions(l.DatRegions, l.Regions)).Where(r => r.Count > 0).ToList(), g.Count(l => l.Check == LinkCheck.Contradicted)))
            .ToList();
    }

    /// <summary>
    /// Regions as the region tiers name them: the DATs' finer ones where there are some, else each of the catalogue's
    /// as the DATs call it, such as USA for north-america.
    /// </summary>
    public static IReadOnlyList<string> FineRegions(string datRegions, string regions)
    {
        var fine = datRegions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return fine.Length > 0 ? fine : regions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(DatRegion).ToList();
    }

    /// <summary>A catalogue region as the DATs call it, such as USA for north-america.</summary>
    public static string DatRegion(string region) => region switch
    {
        Contracts.Plugins.Catalogue.CatalogueRegions.Worldwide => SystemPreferences.World,
        Contracts.Plugins.Catalogue.CatalogueRegions.NorthAmerica => "USA",
        Contracts.Plugins.Catalogue.CatalogueRegions.Europe => "Europe",
        Contracts.Plugins.Catalogue.CatalogueRegions.Japan => "Japan",
        "asia" => "Asia",
        "australia" => "Australia",
        "new-zealand" => "New Zealand",
        "korea" => "Korea",
        "china" => "China",
        "brazil" => "Brazil",
        _ => region,
    };

    private static List<string> Order(IEnumerable<string> regions) =>
        regions.Distinct(StringComparer.Ordinal).OrderBy(r => Array.IndexOf(RegionOrder, r) is var i and >= 0 ? i : RegionOrder.Length).ThenBy(r => r, StringComparer.Ordinal).ToList();

    private static readonly string[] RegionOrder =
    [
        Contracts.Plugins.Catalogue.CatalogueRegions.Worldwide, Contracts.Plugins.Catalogue.CatalogueRegions.NorthAmerica,
        Contracts.Plugins.Catalogue.CatalogueRegions.Europe, Contracts.Plugins.Catalogue.CatalogueRegions.Japan,
    ];

    /// <summary>
    /// What you have of one game on a platform, against the platform's region tiers: the regions it came out in, each
    /// copy's there is (the verifiers' dumps, and the catalogue's releases where no dump has the region); each copy's you
    /// have; how well they fit; the wanted regions you're missing; and your copies' hashes.
    /// </summary>
    public sealed record Standing(Guid EditionId, string Platform, SystemPreferences Prefs, IReadOnlyList<IReadOnlyList<string>> Released,
        IReadOnlyList<IReadOnlyList<string>> Copies, RegionFit? Fit, IReadOnlyList<string> WantedMissing, IReadOnlySet<string> Keys);

    /// <summary>What you have of one game on a platform; null for no such edition.</summary>
    public async Task<Standing?> StandingAsync(Guid editionId, CancellationToken ct)
    {
        if (await db.Editions.AsNoTracking().Where(e => e.Id == editionId).Select(e => e.Platform!.Key).FirstOrDefaultAsync(ct) is not { } platform)
            return null;
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var links = (await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => new { l.Sha1, l.Regions, l.DatRegions }).ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1)).ToList();
        var copies = links.Select(l => FineRegions(l.DatRegions, l.Regions)).Where(r => r.Count > 0).ToList();
        var released = (await ReleasedAsync([editionId], ct))[editionId].ToList();
        var prefs = (await preferences.GetPlatformAsync(platform, ct)).Preferences;
        var (fit, missing) = LibraryViewBuilder.FitOf(released, copies, prefs);
        // A copy whose region nothing says still counts as one.
        if (fit is null && links.Count > 0)
            fit = RegionFit.Some;
        return new Standing(editionId, platform, prefs, released, copies, fit, missing, links.Select(l => l.Sha1).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The platforms you have each of the games on, by Romdex's IDs for them; a game you have on none isn't there.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> HaveAsync(IReadOnlyCollection<Guid> gameIds, CancellationToken ct)
    {
        if (gameIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        return (await db.CopyLinks.AsNoTracking().Where(l => gameIds.Contains(l.Edition!.GameId))
                .Select(l => new { l.Sha1, l.Edition!.GameId, l.Edition.Platform!.Key }).ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1))
            .GroupBy(l => l.GameId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(l => l.Key).Distinct().Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>Each platform you have a game on, with how many, and how many of those a verifier vouches for a copy of.</summary>
    public async Task<IReadOnlyList<LibraryPlatform>> PlatformsAsync(CancellationToken ct)
    {
        var held = await HeldAsync(ct);
        var names = await db.Platforms.AsNoTracking().ToDictionaryAsync(p => p.Key, p => p.Name, StringComparer.Ordinal, ct);
        var verifiers = await Plugins.IndexPlugins.AnyOnAsync(db, ct);
        return held.GroupBy(h => h.Platform)
            .Select(g => new LibraryPlatform(g.Key, names.GetValueOrDefault(g.Key) ?? g.Key, g.Count(), g.Count(h => h.Verified > 0), g.Sum(h => h.Files),
                Api.LibraryEndpoints.PlatformArtPath(g.Key), verifiers))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The games you have, one for each platform, or on the one given: those named as <paramref name="q"/> is, in any of
    /// their names, sorted by name (the default), platform, or when the latest copy of each was added.
    /// </summary>
    public async Task<LibraryEditionPage> EditionsAsync(string? platform, string? q, string? sort, bool descending, int skip, int take, CancellationToken ct,
        Guid? user = null, bool starred = false)
    {
        IEnumerable<Held> held = await HeldAsync(ct);
        var stars = user is { } u ? await marks.StarredEditionsAsync(u, ct) : [];
        if (starred)
            held = held.Where(h => stars.Contains(h.EditionId));
        if (platform is { Length: > 0 })
            held = held.Where(h => h.Platform.Equals(platform, StringComparison.OrdinalIgnoreCase));
        if (Games.Key(q ?? "") is { Length: > 0 } key)
            held = held.Where(h => GameNames.Of(h.Name, h.OtherNamesJson).Keys.Any(k => k.Contains(key, StringComparison.Ordinal)));
        var text = StringComparer.CurrentCultureIgnoreCase;
        var ordered = sort switch
        {
            "platform" => descending ? held.OrderByDescending(h => h.Platform, text) : held.OrderBy(h => h.Platform, text),
            "added" => descending ? held.OrderByDescending(h => h.AddedAt) : held.OrderBy(h => h.AddedAt),
            _ => descending ? held.OrderByDescending(h => h.Name, text) : held.OrderBy(h => h.Name, text),
        };
        var all = ordered.ThenBy(h => h.Name, text).ThenBy(h => h.Platform, text).ToList();
        var page = all.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToList();
        var ids = page.Select(h => h.EditionId).ToList();
        // A cover from a metadata plugin, by a DAT title that's the game on the platform, or by your copies of it or its
        // name, where the catalogue has none.
        var titled = (await db.DatLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId)).Select(l => l.EditionId).ToListAsync(ct)).ToHashSet();
        var looked = await db.PluginInstances.AnyAsync(p => p.Type == Contracts.Plugins.PluginType.Metadata && p.Enabled, ct);
        var released = await ReleasedAsync(ids, ct);
        var tiers = new Dictionary<string, SystemPreferences>(StringComparer.Ordinal);
        foreach (var shown in page.Select(h => h.Platform).Distinct())
            tiers[shown] = (await preferences.GetPlatformAsync(shown, ct)).Preferences;
        return new LibraryEditionPage(
            page.Select(h =>
            {
                var (fit, missing) = LibraryViewBuilder.FitOf(released[h.EditionId].ToList(), h.Copies, tiers[h.Platform]);
                return new LibraryEdition(h.EditionId, h.GameId, h.Name, h.Platform, h.Regions, h.Files, h.Verified,
                    h.HasCover || looked || titled.Contains(h.EditionId) ? Api.LibraryEndpoints.EditionCoverPath(h.EditionId) : null, h.CatalogueId,
                    fit, missing, stars.Contains(h.EditionId), h.Bad);
            }).ToList(),
            all.Count, await Plugins.IndexPlugins.AnyOnAsync(db, ct));
    }

    // Each edition's copies there are, by their regions: the DATs' dumps of it, and the catalogue's releases where no
    // DAT has the region.
    internal async Task<ILookup<Guid, IReadOnlyList<string>>> ReleasedAsync(IReadOnlyCollection<Guid> editionIds, CancellationToken ct)
    {
        var dumps = await (from l in db.DatLinks.AsNoTracking().Where(l => editionIds.Contains(l.EditionId))
                           join d in db.Dumps.AsNoTracking() on l.TitleId equals d.TitleId
                           select new { l.EditionId, d.Regions }).ToListAsync(ct);
        var releases = await db.EditionReleases.AsNoTracking().Where(r => editionIds.Contains(r.EditionId) && r.Region != null)
            .Select(r => new { r.EditionId, r.Region }).ToListAsync(ct);
        var fine = dumps.Select(d => (d.EditionId, Regions: (IReadOnlyList<string>)d.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            .ToList();
        var covered = fine.SelectMany(d => d.Regions.Select(r => (d.EditionId, Coarse: LibraryIdentifier.CatalogueRegion(r)))).ToHashSet();
        return fine.Concat(releases.Where(r => !covered.Contains((r.EditionId, r.Region))).Select(r => (r.EditionId, Regions: (IReadOnlyList<string>)[DatRegion(r.Region!)])))
            .ToLookup(x => x.EditionId, x => x.Regions);
    }
}
