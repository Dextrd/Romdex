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
    /// On a platform, not those that came out on another, such as a DS game's <c>(Wii U Virtual Console)</c> dump, but
    /// those of <paramref name="guests"/>, the game's titles on other platforms, that came out on this one.
    /// </summary>
    public async Task<(IReadOnlyList<DumpInfo> Dumps, IReadOnlyDictionary<Guid, Guid> Titles, IReadOnlyList<string> Regions)> DumpsAsync(
        IReadOnlyCollection<Guid> titleIds, CancellationToken ct, string? platform = null, IReadOnlyCollection<Guid>? guests = null)
    {
        var dumps = new List<DumpView>();
        var preferred = new HashSet<Guid>();
        var titleOf = new Dictionary<Guid, Guid>();
        var own = titleIds.ToHashSet();
        var all = own.Concat(guests ?? []).ToHashSet();
        if (all.Count > 0)
        {
            var systems = await db.Titles.AsNoTracking().Where(t => all.Contains(t.Id)).Select(t => new { t.SystemId, t.System!.Name }).Distinct().ToListAsync(ct);
            foreach (var system in systems)
            {
                if (await views.GetAsync(system.SystemId, ct) is not { } view)
                    continue;
                var source = KnownSystems.Find(system.Name)?.Short;
                foreach (var title in all.Select(view.ById.GetValueOrDefault).OfType<TitleView>())
                {
                    var host = own.Contains(title.Id) ? null : platform;
                    var listed = platform is null ? title.Dumps : title.Dumps.Where(d => VirtualConsole.HostOf(d.Name, source) == host).ToList();
                    dumps.AddRange(listed);
                    foreach (var dump in listed)
                        titleOf.TryAdd(dump.Id, title.Id);
                    preferred.UnionWith(listed.Where(d => d.Release == title.Preferred.Release).Select(d => d.Id));
                }
            }
        }
        var ordered = dumps.DistinctBy(d => d.Id).OrderBy(d => !preferred.Contains(d.Id)).ThenBy(d => d.Tier).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return (await Api.CatalogueEndpoints.DumpInfosAsync(db, ordered, preferred, ct), titleOf, ordered.SelectMany(d => d.Regions).ToList());
    }

    /// <summary>A kept game's DAT titles on its other platforms, as <see cref="GuestTitlesAsync"/> finds them for its edition.</summary>
    public async Task<IReadOnlyList<Guid>> GuestsAsync(Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new
            {
                e.GameId, e.Platform!.Key, e.Game!.Name, e.Game.OtherNamesJson, Platforms = e.Game.Editions.Select(o => o.Platform!.Key).ToList(),
                Igdb = e.Game.ExternalIds.Where(i => i.Scheme == "igdb").Select(i => i.Value).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        return edition is null || !VirtualConsole.IsHost(edition.Key)
            ? []
            : await GuestTitlesAsync(edition.Key, edition.Platforms, edition.GameId, edition.Name, edition.OtherNamesJson, edition.Igdb, ct);
    }

    /// <summary>
    /// A game's DAT titles on its other platforms, for a platform that sold other platforms' games, such as the Wii U's
    /// Virtual Console: their dumps that came out on it are its own. Empty for any other platform.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> GuestTitlesAsync(string platform, IEnumerable<string> platforms, Guid? gameId, string name, string otherNamesJson,
        string? igdb, CancellationToken ct)
    {
        if (!VirtualConsole.IsHost(platform))
            return [];
        var found = new HashSet<Guid>();
        if (gameId is { } id)
            found.UnionWith(await db.DatLinks.AsNoTracking().Where(l => l.Edition!.GameId == id && l.Edition.Platform!.Key != platform)
                .Select(l => l.TitleId).ToListAsync(ct));
        foreach (var other in platforms.Where(p => p != platform).Distinct(StringComparer.Ordinal))
            found.UnionWith(await FindTitlesAsync(other, name, otherNamesJson, igdb, ct));
        return [.. found];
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
        var (dumps, _, datRegions) = await DumpsAsync(titleIds, ct, edition.Key, await GuestsAsync(editionId, ct));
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
