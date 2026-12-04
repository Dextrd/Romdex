namespace Romdex.Client;

/// <summary>A game on your wishlist: a game on a platform, as the catalogue has it.</summary>
/// <param name="EditionId">Romdex's ID for the game on the platform.</param>
/// <param name="CatalogueId">The catalogue's ID for the game: what its page is found by.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="PlatformName">The platform's name, such as <c>PlayStation 2</c>.</param>
/// <param name="Name">The game's name.</param>
/// <param name="Region">The catalogue's region wished for, such as <c>europe</c>; null for any you want.</param>
/// <param name="Status">Missing, or partial when the library has a copy of it that isn't in a region wished for.</param>
/// <param name="Fit">How well what the library has of it fits your regions, as its dot shows; null with nothing whole.</param>
public sealed record WishlistItem(
    Guid Id,
    Guid EditionId,
    string CatalogueId,
    string Platform,
    string PlatformName,
    string Name,
    string? Region,
    string? Cover,
    TitleStatus Status,
    RegionFit? Fit,
    IReadOnlyList<string>? WantedMissing,
    DateTime AddedAt);

/// <summary>Your wishlist, newest first, without what the library has now.</summary>
/// <param name="CanFetch">A retriever that searches is on, so what's on it can be got now.</param>
public sealed record Wishlist(bool CanFetch, IReadOnlyList<WishlistItem> Items);

/// <summary>A game to put on your wishlist: a game on a platform, in a region or any.</summary>
/// <param name="CatalogueId">The catalogue's ID for the game, such as IGDB's.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Region">The catalogue's region wished for, such as <c>europe</c>; null for any you want.</param>
public sealed record AddToWishlist(string CatalogueId, string Platform, string? Region = null);

/// <summary>How many games went on your wishlist, of those asked to.</summary>
public sealed record AddedToWishlist(int Added);
