using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A game's page on one platform, whether or not you have it. A game Romdex keeps is read from what's kept, with the
/// DAT titles linked to it; one it doesn't is looked up in the catalogue live, and its DAT titles found as linking would
/// find them, without keeping anything.
/// </summary>
public sealed class GamePages(RomdexDbContext db, CatalogueGames games, EditionDumps dumps, LibraryIdentifier identifier)
{
    /// <summary>The game on the platform, by the catalogue's ID for it. Null when there's no such game, or it isn't on the platform.</summary>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now, for a game Romdex doesn't keep.</exception>
    public async Task<CatalogueGamePage?> GetAsync(string catalogueId, string platform, CancellationToken ct)
    {
        var scheme = (await games.PluginAsync(ct))?.Scheme;
        var editionId = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.SourceId == catalogueId && (scheme == null || e.Game.Scheme == scheme) && e.Platform!.Key == platform)
            .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (editionId is { } id)
            return await GetAsync(id, ct);
        if (await games.LookUpAsync(catalogueId, ct) is not { } found
            || found.Platforms.FirstOrDefault(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase)) is not { } key)
            return null;
        var game = found.Game;
        var releases = game.Releases.Where(r => found.PlatformOf?.GetValueOrDefault(r.PlatformId) == key)
            .Select(r => new { r.Region, r.Date, r.Status }).Distinct().OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
            .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString(), key)).ToList();
        var otherNames = System.Text.Json.JsonSerializer.Serialize(game.OtherNames ?? [], new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var igdb = game.Ids?.GetValueOrDefault("igdb") ?? (scheme == "igdb" ? game.Id : null);
        var titleIds = await dumps.FindTitlesAsync(key, game.Name, otherNames, igdb, ct);
        var (list, titles, datRegions) = await dumps.DumpsAsync(titleIds, ct);
        return new CatalogueGamePage(game.Id, game.Name, game.Kind.ToString(), (game.OtherNames ?? []).Select(n => n.Name).ToList(), key,
            await PlatformNameAsync(key, ct), found.Platforms, SafeCoverPath(game.Id, game.Cover), releases,
            EditionDumps.Regions(releases.Select(r => r.Region).OfType<string>(), datRegions), list, titles, [], found.KeptId);
    }

    /// <summary>A game Romdex keeps, on a platform, by Romdex's ID for it there. Null when there's no such edition.</summary>
    public async Task<CatalogueGamePage?> GetAsync(Guid editionId, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new
            {
                e.Id, e.GameId, e.Game!.SourceId, e.Game.Name, e.Game.Kind, e.Game.OtherNamesJson, e.Platform!.Key, PlatformName = e.Platform.Name,
                Platforms = e.Game.Editions.Select(o => o.Platform!.Key).ToList(),
                Releases = e.Releases.Select(r => new { r.Region, r.Date, r.Status }).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (edition is null)
            return null;
        var titleIds = await db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.TitleId).ToListAsync(ct);
        var (list, titles, datRegions) = await dumps.DumpsAsync(titleIds, ct);
        var releases = edition.Releases.OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
            .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString(), edition.Key)).ToList();
        var files = (await identifier.FactsAsync(ct)).GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var copies = (await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId).ToListAsync(ct))
            .SelectMany(l => files.GetValueOrDefault(l.Sha1) is { } held
                ? held.Select(f => new GameCopy(f.Id, f.Path, Split(l.Regions), Split(l.DatRegions), l.Method.ToString(), l.Check.ToString(), l.CheckedAs))
                : [])
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new CatalogueGamePage(edition.SourceId, edition.Name, edition.Kind.ToString(), GameNames.OtherNames(edition.OtherNamesJson), edition.Key,
            edition.PlatformName, edition.Platforms.Distinct().Order(StringComparer.Ordinal).ToList(), Api.LibraryEndpoints.EditionCoverPath(edition.Id), releases,
            EditionDumps.Regions(releases.Select(r => r.Region).OfType<string>(), datRegions), list, titles, copies, edition.GameId, edition.Id);
    }

    private static List<string> Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private async Task<string> PlatformNameAsync(string key, CancellationToken ct) =>
        await db.Platforms.AsNoTracking().Where(p => p.Key == key).Select(p => p.Name).FirstOrDefaultAsync(ct)
        ?? KnownSystems.All.FirstOrDefault(s => s.Short == key)?.Name ?? key;

    private static string? SafeCoverPath(string id, string? cover) => CatalogueGames.SafeCover(cover) is null ? null : Api.CatalogueEndpoints.CatalogueCoverPath(id);
}
