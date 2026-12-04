using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Plugins;

namespace Romdex.Core.Wishlists;

/// <summary>
/// Each user's wishlist, as Melodex's: games on a platform they'd like, kept for when something can fetch them. A game
/// leaves it once the library has a copy of it from the region wished for, or any copy when none was.
/// </summary>
public sealed class WishlistService(RomdexDbContext db, RetrievalPlugins retrieval, Catalogue.CatalogueGames games,
    LibraryIdentifier identifier)
{
    public async Task<Wishlist> GetAsync(Guid userId, CancellationToken ct)
    {
        // Those wished for by a DAT title before the catalogue wait for the catalogue's migration to move them.
        var entries = await db.WishlistEntries.Where(w => w.UserId == userId && w.EditionId != null).ToListAsync(ct);
        var (items, gone) = await ItemsAsync(entries, ct);
        if (gone.Count > 0)
        {
            db.WishlistEntries.RemoveRange(gone);
            await db.SaveChangesAsync(ct);
        }
        return new Wishlist(await CanFetchAsync(ct), items.OrderByDescending(i => i.AddedAt).ThenByDescending(i => i.Id).ToList());
    }

    // Games on a platform wished for, less those the library has now: a copy from the region wished for, or any copy
    // when none was.
    private async Task<(List<WishlistItem> Items, List<WishlistEntry> Gone)> ItemsAsync(List<WishlistEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0)
            return ([], []);
        var ids = entries.Select(e => e.EditionId!.Value).ToList();
        var editions = await db.Editions.AsNoTracking().Where(e => ids.Contains(e.Id))
            .Select(e => new { e.Id, e.Game!.SourceId, e.Game.Name, Platform = e.Platform!.Key, PlatformName = e.Platform.Name }).ToDictionaryAsync(e => e.Id, ct);
        var keys = (await identifier.FactsAsync(ct)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var held = (await db.CopyLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId)).Select(l => new { l.EditionId, l.Sha1, l.Regions }).ToListAsync(ct))
            .Where(l => keys.Contains(l.Sha1)).ToLookup(l => l.EditionId, l => l.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries));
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
            items.Add(new WishlistItem(entry.Id, edition.Id, edition.SourceId, edition.Platform, edition.PlatformName, edition.Name, entry.Region,
                Api.LibraryEndpoints.EditionCoverPath(edition.Id), copies.Count > 0 ? TitleStatus.Partial : TitleStatus.Missing, null, null, entry.AddedAt));
        }
        return (items, gone);
    }

    /// <summary>Whether a retriever that searches is on, so what's wished for can be got now.</summary>
    public async Task<bool> CanFetchAsync(CancellationToken ct) => (await retrieval.WithAsync(RetrievalCapabilities.Search, ct)).Count > 0;

    /// <summary>
    /// Puts a game on a platform on the wishlist, in a region or any, keeping the game. Once only: adding it again
    /// changes the region. A problem when there's no such game.
    /// </summary>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now.</exception>
    public async Task<string?> AddAsync(Guid userId, AddToWishlist add, CancellationToken ct)
    {
        if (await games.EditionAsync(add.CatalogueId, add.Platform, ct) is not { } editionId)
            return "There's no such game on that platform.";
        if (await db.WishlistEntries.FirstOrDefaultAsync(w => w.UserId == userId && w.EditionId == editionId, ct) is { } wished)
            wished.Region = add.Region;
        else
            db.WishlistEntries.Add(new WishlistEntry { UserId = userId, EditionId = editionId, Region = add.Region });
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Takes the game on a platform off the wishlist, by its edition's ID; false if it wasn't on it.</summary>
    public async Task<bool> RemoveAsync(Guid userId, Guid editionId, CancellationToken ct) =>
        await db.WishlistEntries.Where(w => w.UserId == userId && w.EditionId == editionId).ExecuteDeleteAsync(ct) > 0;
}
