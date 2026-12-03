using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// What the verifiers know of an edition, for its game page: the DAT titles on its platform's systems named as the game
/// is (or one of its other names, in any word order), or whose dumps a metadata plugin gave the game's IGDB ID, or that
/// hold a file linked to the edition. It lays the DATs' dumps beside a game, with their own regions, revisions and
/// languages; it never says what a file is. Where no DAT has the edition, the catalogue's coarse releases stand instead.
/// </summary>
public sealed class EditionDumps(RomdexDbContext db, LibraryViewBuilder views)
{
    /// <summary>The DAT titles that are the edition; empty when no DAT has it, or there's no such edition.</summary>
    public async Task<IReadOnlyList<Guid>> TitlesAsync(Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new
            {
                e.Platform!.Key, e.Game!.Name, e.Game.OtherNamesJson,
                Igdb = e.Game.ExternalIds.Where(i => i.Scheme == "igdb").Select(i => i.Value).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        if (edition is null)
            return [];
        var systems = (await db.Systems.AsNoTracking().Where(s => s.BiosForId == null).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
            .Where(s => KnownSystems.Find(s.Name)?.Short == edition.Key).Select(s => s.Id).ToList();
        if (systems.Count == 0)
            return [];

        var names = GameNames.Of(edition.Name, edition.OtherNamesJson);
        var titles = (await db.Titles.AsNoTracking().Where(t => systems.Contains(t.SystemId)).Select(t => new { t.Id, t.Name }).ToListAsync(ct))
            .Where(t => names.Matches(DumpNames.Display(t.Name))).Select(t => t.Id).ToHashSet();

        // Dumps a metadata plugin, such as Hasheous, gave the game's IGDB ID.
        if (edition.Igdb is { } igdb)
        {
            var art = await db.DumpArt.AsNoTracking().Where(a => a.IdsJson.Contains(igdb))
                .Join(db.Dumps.Where(d => systems.Contains(d.SystemId)), a => a.DumpId, d => d.Id, (a, d) => new { d.TitleId, a.IdsJson })
                .ToListAsync(ct);
            titles.UnionWith(art.Where(a => Igdb(a.IdsJson) == igdb).Select(a => a.TitleId));
        }

        // Titles holding a file linked to the edition.
        var keys = await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.Sha1).ToListAsync(ct);
        if (keys.Count > 0)
            titles.UnionWith(await db.LibraryMatches.AsNoTracking()
                .Where(m => m.ManualMatchId == null && (keys.Contains(m.Content!.Sha1) || keys.Contains(m.Content.HeaderlessSha1!)))
                .Where(m => systems.Contains(m.DumpFile!.Dump!.SystemId))
                .Select(m => m.DumpFile!.Dump!.TitleId).Distinct().ToListAsync(ct));
        return titles.ToList();
    }

    /// <summary>
    /// The edition's dumps from the verifiers, wanted first, each with whether the library has it; and its releases from
    /// the catalogue, for where no DAT has it. Null when there's no such edition.
    /// </summary>
    public async Task<EditionDumpList?> ListAsync(Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new { e.Id, e.GameId, e.Platform!.Key, Releases = e.Releases.Select(r => new { r.Region, r.Date, r.Status }).ToList() })
            .FirstOrDefaultAsync(ct);
        if (edition is null)
            return null;
        var titleIds = await TitlesAsync(editionId, ct);
        var dumps = new List<DumpView>();
        var preferred = new HashSet<Guid>();
        if (titleIds.Count > 0)
        {
            var systemIds = await db.Titles.AsNoTracking().Where(t => titleIds.Contains(t.Id)).Select(t => t.SystemId).Distinct().ToListAsync(ct);
            foreach (var systemId in systemIds)
                if (await views.GetAsync(systemId, ct) is { } view)
                    foreach (var title in titleIds.Select(view.ById.GetValueOrDefault).OfType<TitleView>())
                    {
                        dumps.AddRange(title.Dumps);
                        preferred.UnionWith(title.Dumps.Where(d => d.Release == title.Preferred.Release).Select(d => d.Id));
                    }
        }
        var ordered = dumps.DistinctBy(d => d.Id).OrderBy(d => !preferred.Contains(d.Id)).ThenBy(d => d.Tier).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase);
        return new EditionDumpList(edition.Id, edition.GameId, edition.Key,
            await Api.CatalogueEndpoints.DumpInfosAsync(db, ordered, preferred, ct),
            edition.Releases.OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
                .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString())).ToList());
    }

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
