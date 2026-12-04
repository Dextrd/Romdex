using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Library;

/// <summary>
/// The library as the catalogue sees it: the games you have on each platform, each one an edition of a catalogue game,
/// from the links between your files and the games. Only files Romdex reads count: not hidden ones, not BIOS.
/// </summary>
public sealed class LibraryEditions(RomdexDbContext db, LibraryIdentifier identifier)
{
    // An edition you have, with what's known of your copies of it.
    private sealed record Held(Guid EditionId, Guid GameId, string CatalogueId, string Name, string OtherNamesJson, string Platform, IReadOnlyList<string> Regions,
        int Files, int Verified, DateTime AddedAt, bool HasCover);

    private async Task<List<Held>> HeldAsync(CancellationToken ct)
    {
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var links = (await db.CopyLinks.AsNoTracking()
                .Select(l => new
                {
                    l.Sha1, l.EditionId, l.Regions, l.Check, l.LinkedAt, l.Edition!.GameId, l.Edition.Game!.SourceId, l.Edition.Game.Name, l.Edition.Game.OtherNamesJson,
                    l.Edition.Game.CoverUrl, Platform = l.Edition.Platform!.Key,
                })
                .ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1));
        return links.GroupBy(l => l.EditionId)
            .Select(g => new Held(g.Key, g.First().GameId, g.First().SourceId, g.First().Name, g.First().OtherNamesJson, g.First().Platform,
                Order(g.SelectMany(l => l.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries))),
                g.Count(), g.Count(l => l.Check == LinkCheck.Confirmed), g.Max(l => l.LinkedAt), g.First().CoverUrl is not null))
            .ToList();
    }

    private static List<string> Order(IEnumerable<string> regions) =>
        regions.Distinct(StringComparer.Ordinal).OrderBy(r => Array.IndexOf(RegionOrder, r) is var i and >= 0 ? i : RegionOrder.Length).ThenBy(r => r, StringComparer.Ordinal).ToList();

    private static readonly string[] RegionOrder =
    [
        Contracts.Plugins.Catalogue.CatalogueRegions.Worldwide, Contracts.Plugins.Catalogue.CatalogueRegions.NorthAmerica,
        Contracts.Plugins.Catalogue.CatalogueRegions.Europe, Contracts.Plugins.Catalogue.CatalogueRegions.Japan,
    ];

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
        return held.GroupBy(h => h.Platform)
            .Select(g => new LibraryPlatform(g.Key, names.GetValueOrDefault(g.Key) ?? g.Key, g.Count(), g.Count(h => h.Verified > 0), g.Sum(h => h.Files),
                Api.LibraryEndpoints.PlatformArtPath(g.Key)))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The games you have, one for each platform, or on the one given: those named as <paramref name="q"/> is, in any of
    /// their names, sorted by name (the default), platform, or when the latest copy of each was added.
    /// </summary>
    public async Task<LibraryEditionPage> EditionsAsync(string? platform, string? q, string? sort, bool descending, int skip, int take, CancellationToken ct)
    {
        IEnumerable<Held> held = await HeldAsync(ct);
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
        // A cover from a metadata plugin, by a DAT title that's the game on the platform, where the catalogue has none.
        var titled = (await db.DatLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId)).Select(l => l.EditionId).ToListAsync(ct)).ToHashSet();
        return new LibraryEditionPage(
            page.Select(h => new LibraryEdition(h.EditionId, h.GameId, h.Name, h.Platform, h.Regions, h.Files, h.Verified,
                h.HasCover || titled.Contains(h.EditionId) ? Api.LibraryEndpoints.EditionCoverPath(h.EditionId) : null, h.CatalogueId)).ToList(),
            all.Count);
    }
}
