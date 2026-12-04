using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// The verifiers' DATs laid beside the catalogue's games: each DAT title that's a game on a platform is linked to it
/// (<see cref="DatLink"/>), so its dumps, with their finer regions, fall under the game's regions. A title is linked
/// when it's named as the game is (or one of its other names, in any word order), or a metadata plugin gave its dumps
/// the game's IGDB ID; identifying links one too when only its DAT could say what a file is. A DAT's titles linked to
/// nothing are ignored.
/// </summary>
public sealed class EditionDumps(RomdexDbContext db, LibraryViewBuilder views)
{
    /// <summary>Links the DAT titles that are each kept edition, or the ones given; those already linked stay.</summary>
    /// <returns>How many titles were linked now.</returns>
    public async Task<int> LinkAsync(CancellationToken ct, IReadOnlyCollection<Guid>? editionIds = null)
    {
        var editions = await db.Editions.AsNoTracking().Where(e => editionIds == null || editionIds.Contains(e.Id))
            .Select(e => new
            {
                e.Id, e.Platform!.Key, e.Game!.Name, e.Game.OtherNamesJson,
                Igdb = e.Game.ExternalIds.Where(i => i.Scheme == "igdb").Select(i => i.Value).FirstOrDefault(),
            })
            .ToListAsync(ct);
        if (editions.Count == 0)
            return 0;
        var linked = (await db.DatLinks.AsNoTracking().Select(l => l.TitleId).ToListAsync(ct)).ToHashSet();
        var added = 0;
        foreach (var platform in editions.GroupBy(e => e.Key))
        {
            if (await IndexAsync(platform.Key, ct) is not { } index)
                continue;
            foreach (var edition in platform)
                foreach (var titleId in (await index.FindAsync(edition.Name, edition.OtherNamesJson, edition.Igdb, ct)).Where(linked.Add))
                {
                    db.DatLinks.Add(new DatLink { TitleId = titleId, EditionId = edition.Id });
                    added++;
                }
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>
    /// The DAT titles that are a game on a platform, by its names or its IGDB ID, as linking finds them, without linking
    /// them: for a game Romdex doesn't keep. Empty when no DAT has the platform.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> FindTitlesAsync(string platform, string name, string otherNamesJson, string? igdb, CancellationToken ct) =>
        await IndexAsync(platform, ct) is { } index ? (await index.FindAsync(name, otherNamesJson, igdb, ct)).ToList() : [];

    // A platform's titles by their names' keys and words, so each game finds its own without reading them all.
    private async Task<TitleIndex?> IndexAsync(string platform, CancellationToken ct)
    {
        var systemIds = (await db.Systems.AsNoTracking().Where(s => s.BiosForId == null).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
            .Where(s => KnownSystems.Find(s.Name)?.Short == platform).Select(s => s.Id).ToList();
        if (systemIds.Count == 0)
            return null;
        var titles = await db.Titles.AsNoTracking().Where(t => systemIds.Contains(t.SystemId)).Select(t => new { t.Id, t.Name }).ToListAsync(ct);
        return new TitleIndex(db, systemIds,
            titles.ToLookup(t => Games.Key(DumpNames.Display(t.Name)), t => t.Id, StringComparer.Ordinal),
            titles.ToLookup(t => GameNames.Words(DumpNames.Display(t.Name)), t => t.Id, StringComparer.Ordinal));
    }

    private sealed record TitleIndex(RomdexDbContext Db, List<Guid> SystemIds, ILookup<string, Guid> ByKey, ILookup<string, Guid> ByWords)
    {
        public async Task<HashSet<Guid>> FindAsync(string name, string otherNamesJson, string? igdb, CancellationToken ct)
        {
            var names = GameNames.Of(name, otherNamesJson);
            var found = names.Keys.SelectMany(k => ByKey[k]).Concat(names.WordSets.SelectMany(w => ByWords[w])).ToHashSet();
            if (igdb is not null)
                found.UnionWith((await Db.DumpArt.AsNoTracking().Where(a => a.IdsJson.Contains(igdb))
                        .Join(Db.Dumps.Where(d => SystemIds.Contains(d.SystemId)), a => a.DumpId, d => d.Id, (a, d) => new { d.TitleId, a.IdsJson })
                        .ToListAsync(ct))
                    .Where(a => Igdb(a.IdsJson) == igdb).Select(a => a.TitleId));
            return found;
        }
    }

    /// <summary>
    /// The dumps of DAT titles, the ones your tiers want first, each with the title it's of; and the DATs' regions they're from.
    /// </summary>
    public async Task<(IReadOnlyList<DumpInfo> Dumps, IReadOnlyDictionary<Guid, Guid> Titles, IReadOnlyList<string> Regions)> DumpsAsync(
        IReadOnlyCollection<Guid> titleIds, CancellationToken ct)
    {
        var dumps = new List<DumpView>();
        var preferred = new HashSet<Guid>();
        var titleOf = new Dictionary<Guid, Guid>();
        if (titleIds.Count > 0)
        {
            var systemIds = await db.Titles.AsNoTracking().Where(t => titleIds.Contains(t.Id)).Select(t => t.SystemId).Distinct().ToListAsync(ct);
            foreach (var systemId in systemIds)
                if (await views.GetAsync(systemId, ct) is { } view)
                    foreach (var title in titleIds.Select(view.ById.GetValueOrDefault).OfType<TitleView>())
                    {
                        dumps.AddRange(title.Dumps);
                        foreach (var dump in title.Dumps)
                            titleOf.TryAdd(dump.Id, title.Id);
                        preferred.UnionWith(title.Dumps.Where(d => d.Release == title.Preferred.Release).Select(d => d.Id));
                    }
        }
        var ordered = dumps.DistinctBy(d => d.Id).OrderBy(d => !preferred.Contains(d.Id)).ThenBy(d => d.Tier).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return (await Api.CatalogueEndpoints.DumpInfosAsync(db, ordered, preferred, ct), titleOf, ordered.SelectMany(d => d.Regions).ToList());
    }

    /// <summary>
    /// The edition's dumps from the verifiers, wanted first, each with whether the library has it; its releases from the
    /// catalogue; and its regions, the two combined: each DAT region under the catalogue's, and a catalogue region no
    /// DAT has still there, so neither loses one. Null when there's no such edition.
    /// </summary>
    public async Task<EditionDumpList?> ListAsync(Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new { e.Id, e.GameId, e.Game!.Name, e.Platform!.Key, Releases = e.Releases.Select(r => new { r.Region, r.Date, r.Status }).ToList() })
            .FirstOrDefaultAsync(ct);
        if (edition is null)
            return null;
        var titleIds = await db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.TitleId).ToListAsync(ct);
        var (dumps, _, datRegions) = await DumpsAsync(titleIds, ct);
        var releases = edition.Releases.OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
            .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString())).ToList();
        return new EditionDumpList(edition.Id, edition.GameId, edition.Key,
            dumps, releases, Regions(releases.Select(r => r.Region).OfType<string>(), datRegions),
            edition.Name, Api.LibraryEndpoints.EditionCoverPath(edition.Id));
    }

    /// <summary>
    /// The catalogue's regions and the DATs' combined: each DAT region under the catalogue region it's part of, such as
    /// France under Europe, and every region either has. In the catalogue's order of the commonest.
    /// </summary>
    public static IReadOnlyList<EditionRegion> Regions(IEnumerable<string> catalogue, IEnumerable<string> dats)
    {
        var fromCatalogue = catalogue.ToHashSet(StringComparer.Ordinal);
        var fine = dats.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(r => (Fine: r, Coarse: LibraryIdentifier.CatalogueRegion(r))).Where(r => r.Coarse is not null)
            .ToLookup(r => r.Coarse!, r => r.Fine, StringComparer.Ordinal);
        return fromCatalogue.Concat(fine.Select(f => f.Key)).Distinct(StringComparer.Ordinal)
            .OrderBy(r => Array.IndexOf(Order, r) is var i and >= 0 ? i : Order.Length).ThenBy(r => r, StringComparer.Ordinal)
            .Select(r => new EditionRegion(r, fine[r].ToList(), fromCatalogue.Contains(r)))
            .ToList();
    }

    private static readonly string[] Order =
    [
        Contracts.Plugins.Catalogue.CatalogueRegions.Worldwide, Contracts.Plugins.Catalogue.CatalogueRegions.NorthAmerica,
        Contracts.Plugins.Catalogue.CatalogueRegions.Europe, Contracts.Plugins.Catalogue.CatalogueRegions.Japan,
    ];

    private static string? Igdb(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)?.GetValueOrDefault("igdb");
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
