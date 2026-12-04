using Romdex.Client;

namespace Romdex.Web;

/// <summary>
/// Your wishlist as the app knows it, shared by every page, so a game's star can say whether it's on it. Loaded once
/// when first needed, and again when the Wishlist view opens.
/// </summary>
public sealed class WishlistStore(RomdexClient api)
{
    private Task? _loading;
    private HashSet<Guid> _ids = [];

    /// <summary>Raised whenever it's loaded or changed.</summary>
    public event Action? Changed;

    public IReadOnlyList<WishlistItem> Items { get; private set; } = [];

    /// <summary>A retriever that searches is on; until it's known, it's taken to be.</summary>
    public bool CanFetch { get; private set; } = true;

    public bool Loaded { get; private set; }

    /// <summary>Whether it's on the wishlist, by its edition's ID or, before the catalogue, its title's.</summary>
    public bool Contains(Guid targetId) => _ids.Contains(targetId);

    /// <summary>What an item is known by: its edition's ID, or before the catalogue, its title's.</summary>
    public static Guid Target(WishlistItem item) => item.EditionId ?? item.TitleId ?? item.Id;

    public Task EnsureLoadedAsync() => _loading ??= RefreshAsync();

    public async Task RefreshAsync()
    {
        try
        {
            var wishlist = await api.GetWishlistAsync();
            Items = wishlist.Items;
            CanFetch = wishlist.CanFetch;
            _ids = wishlist.Items.Select(Target).ToHashSet();
            Loaded = true;
        }
        catch (Exception e) when (e is HttpRequestException or RomdexApiException)
        {
            // A key without a user, which has no wishlist: nothing's on it.
        }
        Changed?.Invoke();
    }

    /// <summary>Puts a game on a platform on the wishlist, in a region or any.</summary>
    public async Task AddAsync(string catalogueId, string platform, string? region)
    {
        await api.AddToWishlistAsync(new AddToWishlist(CatalogueId: catalogueId, Platform: platform, Region: region));
        await RefreshAsync();
    }

    public async Task AddAsync(Guid titleId, Guid? dumpId = null)
    {
        await api.AddToWishlistAsync(new AddToWishlist(titleId, dumpId));
        _ids.Add(titleId);
        await RefreshAsync();
    }

    public async Task RemoveAsync(Guid targetId)
    {
        await api.RemoveFromWishlistAsync(targetId);
        _ids.Remove(targetId);
        Items = Items.Where(i => Target(i) != targetId).ToList();
        Changed?.Invoke();
    }
}
