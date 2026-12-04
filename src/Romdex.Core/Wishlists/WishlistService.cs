using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Plugins;

namespace Romdex.Core.Wishlists;

/// <summary>
/// Each user's wishlist, as Melodex's: games they'd like, kept for when something can fetch them. A game leaves it once
/// the library has it in every region you want, as Get would then have nothing to ask for; a dump wished for, once the
/// library has it.
/// </summary>
public sealed class WishlistService(RomdexDbContext db, LibraryViewBuilder views, RetrievalPlugins retrieval, Catalogue.CatalogueGames games,
    LibraryIdentifier identifier)
{
    public async Task<Wishlist> GetAsync(Guid userId, CancellationToken ct)
    {
        var all = await db.WishlistEntries.Where(w => w.UserId == userId).OrderByDescending(w => w.AddedAt).ThenByDescending(w => w.Id).ToListAsync(ct);
        var editions = await EditionItemsAsync(all.Where(e => e.EditionId is not null).ToList(), ct);
        var entries = all.Where(e => e.EditionId is null && e.TitleId is not null).ToList();
        var titleIds = entries.Select(e => e.TitleId!.Value).ToList();
        var titles = await db.Titles.AsNoTracking().Where(t => titleIds.Contains(t.Id))
            .Select(t => new { t.Id, t.SystemId, Owner = t.System!.BiosForId ?? t.SystemId, System = t.System.Name })
            .ToDictionaryAsync(t => t.Id, ct);
        var systems = new Dictionary<Guid, SystemView?>();
        foreach (var owner in titles.Values.Select(t => t.Owner).Distinct())
            systems[owner] = await views.GetAsync(owner, ct);

        var gone = new List<WishlistEntry>();
        var result = new List<WishlistItem>();
        foreach (var entry in entries)
        {
            var entryTitle = entry.TitleId!.Value;
            if (!titles.TryGetValue(entryTitle, out var title) || systems[title.Owner]?.ById.GetValueOrDefault(entryTitle) is not { } view
                || Has(view, entry.DumpId))
            {
                gone.Add(entry);
                continue;
            }
            var dump = entry.DumpId is { } id ? view.Dumps.FirstOrDefault(d => d.Id == id) : null;
            // By the short name people call its system, where it has one, as the library shows it.
            var system = (title.SystemId == title.Owner ? systems[title.Owner] : await views.GetAsync(title.SystemId, ct))?.Summary;
            result.Add(new WishlistItem(entry.Id, entryTitle, dump?.Id, dump?.Name ?? view.Name, title.SystemId, system?.ShortName ?? title.System,
                Api.CatalogueEndpoints.CoverPath(entryTitle), view.Status, view.Fit, view.WantedMissing, entry.AddedAt));
        }
        gone.AddRange(editions.Gone);
        if (gone.Count > 0)
        {
            db.WishlistEntries.RemoveRange(gone);
            await db.SaveChangesAsync(ct);
        }
        return new Wishlist(await CanFetchAsync(ct),
            editions.Items.Concat(result).OrderByDescending(i => i.AddedAt).ThenByDescending(i => i.Id).ToList());
    }

    // Games on a platform wished for, less those the library has now: a copy from the region wished for, or any copy
    // when none was. Each with the DAT title Get asks for, until retrievers are asked by name: the one with a dump from
    // the region wished for, or any.
    private async Task<(List<WishlistItem> Items, List<WishlistEntry> Gone)> EditionItemsAsync(List<WishlistEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0)
            return ([], []);
        var ids = entries.Select(e => e.EditionId!.Value).ToList();
        var editions = await db.Editions.AsNoTracking().Where(e => ids.Contains(e.Id))
            .Select(e => new { e.Id, e.Game!.SourceId, e.Game.Name, Platform = e.Platform!.Key }).ToDictionaryAsync(e => e.Id, ct);
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var held = (await db.CopyLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId)).Select(l => new { l.EditionId, l.Sha1, l.Regions }).ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1)).ToLookup(l => l.EditionId, l => l.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var titles = (await db.DatLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId))
                .Select(l => new { l.EditionId, l.TitleId, Regions = l.Title!.Dumps.Select(d => d.Regions).ToList() }).ToListAsync(ct))
            .ToLookup(l => l.EditionId);
        var items = new List<WishlistItem>();
        var gone = new List<WishlistEntry>();
        foreach (var entry in entries)
        {
            var copies = held[entry.EditionId!.Value].ToList();
            if (!editions.TryGetValue(entry.EditionId.Value, out var edition) || (entry.Region is null ? copies.Count > 0 : copies.Any(c => c.Contains(entry.Region))))
            {
                gone.Add(entry);
                continue;
            }
            var linked = titles[edition.Id].ToList();
            var title = linked.FirstOrDefault(t => entry.Region is null || t.Regions.SelectMany(r => r.Split(',')).Any(r => LibraryIdentifier.CatalogueRegion(r.Trim()) == entry.Region))
                ?? linked.FirstOrDefault();
            items.Add(new WishlistItem(entry.Id, title?.TitleId, null, edition.Name, null, edition.Platform, Api.LibraryEndpoints.EditionCoverPath(edition.Id),
                copies.Count > 0 ? TitleStatus.Partial : TitleStatus.Missing, null, null, entry.AddedAt, edition.Id, edition.SourceId, edition.Platform, entry.Region));
        }
        return (items, gone);
    }

    // The library has what was wished for: the dump, or the game as well as your regions allow.
    private static bool Has(TitleView view, Guid? dumpId) => dumpId is { } id
        ? view.Dumps.FirstOrDefault(d => d.Id == id) is not { } dump || dump.Status == DumpStatus.Good
        : view.Fit == RegionFit.Best || view.Status == TitleStatus.Owned && view.WantedMissing is not { Count: > 0 };

    /// <summary>Whether a retriever that searches is on, so what's wished for can be got now.</summary>
    public async Task<bool> CanFetchAsync(CancellationToken ct) => (await retrieval.WithAsync(RetrievalCapabilities.Search, ct)).Count > 0;

    /// <summary>
    /// Puts a game on a platform on the wishlist, in a region or any, keeping the game; or, before the catalogue, a DAT
    /// title or one of its dumps. Once only: adding it again changes the region or dump. A problem when there's no such game.
    /// </summary>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now.</exception>
    public async Task<string?> AddAsync(Guid userId, AddToWishlist add, CancellationToken ct)
    {
        if (add.CatalogueId is { } catalogueId)
        {
            if (add.Platform is not { } platform || await games.EditionAsync(catalogueId, platform, ct) is not { } editionId)
                return "There's no such game on that platform.";
            if (await db.WishlistEntries.FirstOrDefaultAsync(w => w.UserId == userId && w.EditionId == editionId, ct) is { } wished)
                wished.Region = add.Region;
            else
                db.WishlistEntries.Add(new WishlistEntry { UserId = userId, EditionId = editionId, Region = add.Region });
            await db.SaveChangesAsync(ct);
            return null;
        }
        if (add.TitleId is null || !await db.Titles.AnyAsync(t => t.Id == add.TitleId, ct))
            return "There's no such game.";
        if (add.DumpId is { } dumpId && !await db.Dumps.AnyAsync(d => d.Id == dumpId && d.TitleId == add.TitleId, ct))
            return "That dump isn't one of the game's.";
        if (await db.WishlistEntries.FirstOrDefaultAsync(w => w.UserId == userId && w.TitleId == add.TitleId, ct) is { } already)
            already.DumpId = add.DumpId;
        else
            db.WishlistEntries.Add(new WishlistEntry { UserId = userId, TitleId = add.TitleId, DumpId = add.DumpId });
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>
    /// Puts every game a system is missing on the wishlist, as the system's Missing list has them: those shown and not
    /// ignored that the library has no whole dump of. Null for no such system; else how many went on.
    /// </summary>
    public async Task<int?> AddMissingAsync(Guid userId, Guid systemId, CancellationToken ct)
    {
        if (await views.GetAsync(systemId, ct) is not { } view)
            return null;
        var missing = view.Titles.Where(t => t.Shown && !t.Ignored && t.Status != TitleStatus.Owned).Select(t => t.Id).ToList();
        var already = (await db.WishlistEntries.Where(w => w.UserId == userId && w.TitleId != null).Select(w => w.TitleId!.Value).ToListAsync(ct)).ToHashSet();
        var added = missing.Where(id => !already.Contains(id)).ToList();
        db.WishlistEntries.AddRange(added.Select(id => new WishlistEntry { UserId = userId, TitleId = id }));
        await db.SaveChangesAsync(ct);
        return added.Count;
    }

    /// <summary>Takes the game off the wishlist, by its edition's ID or, before the catalogue, its title's; false if it wasn't on it.</summary>
    public async Task<bool> RemoveAsync(Guid userId, Guid id, CancellationToken ct) =>
        await db.WishlistEntries.Where(w => w.UserId == userId && (w.EditionId == id || w.EditionId == null && w.TitleId == id)).ExecuteDeleteAsync(ct) > 0;
}
