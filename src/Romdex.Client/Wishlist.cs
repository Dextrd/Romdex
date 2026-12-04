namespace Romdex.Client;

/// <summary>A game on your wishlist, as the catalogue has it.</summary>
/// <param name="TitleId">
/// The DAT title Get asks for: before the catalogue, the game on one system; for a game on a platform, the DAT title
/// that's it in the region wished for. Null when no DAT lists it, so it can't be got yet.
/// </param>
/// <param name="DumpId">The one dump wished for, if one was; else the game in every region you want.</param>
/// <param name="Name">The game's name, or the dump's when one was wished for.</param>
/// <param name="Fit">How well what the library has of it fits your regions, as its dot shows; null with nothing whole.</param>
/// <param name="EditionId">Romdex's ID for the game on the platform; null for one wished for before the catalogue.</param>
/// <param name="CatalogueId">The catalogue's ID for the game: what its page is found by.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Region">The catalogue's region wished for, such as <c>europe</c>; null for any you want.</param>
public sealed record WishlistItem(
    Guid Id,
    Guid? TitleId,
    Guid? DumpId,
    string Name,
    Guid? SystemId,
    string System,
    string? Cover,
    TitleStatus Status,
    RegionFit? Fit,
    IReadOnlyList<string>? WantedMissing,
    DateTime AddedAt,
    Guid? EditionId = null,
    string? CatalogueId = null,
    string? Platform = null,
    string? Region = null);

/// <summary>Your wishlist, newest first, without what the library has now.</summary>
/// <param name="CanFetch">A retriever that searches is on, so what's on it can be got now.</param>
public sealed record Wishlist(bool CanFetch, IReadOnlyList<WishlistItem> Items);

/// <summary>A game to put on your wishlist: a game on a platform, in a region or any; or, before the catalogue, a DAT title or one of its dumps.</summary>
/// <param name="CatalogueId">The catalogue's ID for the game, such as IGDB's, with <paramref name="Platform"/>.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Region">The catalogue's region wished for, such as <c>europe</c>; null for any you want.</param>
public sealed record AddToWishlist(Guid? TitleId = null, Guid? DumpId = null, string? CatalogueId = null, string? Platform = null, string? Region = null);

/// <summary>How many games went on your wishlist, of those asked to.</summary>
public sealed record AddedToWishlist(int Added);
