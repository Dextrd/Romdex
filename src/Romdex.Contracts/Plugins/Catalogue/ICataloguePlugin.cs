namespace Romdex.Contracts.Plugins.Catalogue;

/// <summary>
/// Catalogue plugin contract (version 1.3): what games exist, on which platforms, released where and when and under what
/// names. One entry for each game, however many platforms, regions and dumps it has. Romdex asks live: to say what a
/// file in the library is, and to find a game to get; it keeps only the games something of the user's points to. Whether some bytes are a good dump
/// of one isn't a catalogue's job: that's a verifier's, an <see cref="Index.IIndexPlugin"/>'s. Nor are covers and
/// reviews: see <see cref="Metadata.IMetadataPlugin"/>. Caching and rate limiting live in the core, so implementations
/// should ask their source directly and not keep answers on their own.
/// </summary>
/// <remarks>
/// Methods return <c>null</c> when something doesn't exist and throw for anything else, such as an upstream error;
/// <see cref="CatalogueUnavailableException"/> says to try again later. IDs, of platforms and games alike, are the
/// source's own, as strings. Two plugins with the same <see cref="Scheme"/>, such as one that asks IGDB directly and one
/// that asks it through a proxy, must give the same IDs, so either can take over from the other.
/// <para>
/// Several catalogue plugins can be on at once (since 1.3). The first in the user's order is the core catalogue, such as
/// IGDB: its games are Romdex's games. Those after it fill in what it lacks, as Melodex's do for MusicBrainz: each game
/// of the core's is looked for in them, by a serial its releases share (<see cref="ICatalogueSerials"/>) or else by its
/// name on its platforms, and what they know is added to the one game rather than making another: their IDs, the
/// serials and dates of releases, and the game's add-ons (<see cref="ICatalogueAddOns"/>), such as updates. Where two
/// catalogues know one add-on, it's one add-on too. Plugins only give what's public about a game, such as names, IDs,
/// versions, sizes, dates and checksums: never keys, licences or links to download from.
/// </para>
/// </remarks>
public interface ICataloguePlugin : IPlugin
{
    /// <summary>The scheme of the source's IDs, lowercased, such as <c>igdb</c>: the same for every plugin of one source.</summary>
    string Scheme { get; }

    /// <summary>Every platform the source has games for.</summary>
    Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// One page of the games with a release on a platform, in an order that stays the same between pages, with how to
    /// ask for the next: for browsing a platform. Romdex asks live and doesn't keep what's listed.
    /// </summary>
    /// <param name="platformId">A <see cref="CataloguePlatform.Id"/>.</param>
    /// <param name="changedSince">Only games that changed after this, for a refresh; null for all of them.</param>
    /// <param name="cursor">The <see cref="CataloguePage.Next"/> of the page before; null for the first page.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken);

    /// <summary>One game, by its ID. Null when the source doesn't have it.</summary>
    Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken);

    /// <summary>Games whose name, or one of their other names, is like the text, the likeliest first.</summary>
    /// <param name="text">What to look for, such as a name as a DAT gives it.</param>
    /// <param name="platformIds">Only games with a release on one of these platforms; null or empty for any.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken);
}

/// <summary>A platform as the source has it, such as <c>PlayStation 2</c>.</summary>
/// <param name="Id">The source's ID for it.</param>
/// <param name="Name">Its name.</param>
/// <param name="Abbreviation">How the source writes it for short, such as <c>PS2</c>.</param>
/// <param name="AlsoKnownAs">Its other names, such as <c>Famicom</c> for the NES.</param>
public sealed record CataloguePlatform(string Id, string Name, string? Abbreviation = null, IReadOnlyList<string>? AlsoKnownAs = null);

/// <summary>One page of a platform's games.</summary>
/// <param name="Games">The games on it.</param>
/// <param name="Next">What to pass to get the next page; null on the last.</param>
public sealed record CataloguePage(IReadOnlyList<CatalogueGame> Games, string? Next);

/// <summary>A game: one work, across every platform and region it came out on.</summary>
/// <param name="Id">The source's ID for it.</param>
/// <param name="Name">The name people know it by.</param>
/// <param name="Kind">What sort of game it is: a game proper, a DLC, a bundle and so on.</param>
/// <param name="Releases">Where and when it came out, on each platform. A platform it's known to be on without a date still has one, without one.</param>
/// <param name="OtherNames">Its other names, such as what it's called in Japan, which DATs often go by.</param>
/// <param name="ParentId">The game it belongs to, for a DLC, expansion, update or other part of another game; null otherwise.</param>
/// <param name="VersionOfId">The game it's a version of, for an edition such as a Game of the Year edition; null otherwise.</param>
/// <param name="Ids">Its IDs, by scheme, lowercased: the source's own and any it knows elsewhere, such as an IGDB slug.</param>
/// <param name="Changed">When the source last changed it, if it says.</param>
/// <param name="Cover">Where its cover is, as an absolute https address; null when the source has none. Since 1.1.</param>
/// <param name="Screenshots">
/// Pictures of it being played, as absolute https addresses; empty when the source has none, null when it doesn't say.
/// Since 1.2.
/// </param>
/// <param name="Version">
/// For an update, its version as the platform numbers it, such as <c>01.02</c> or <c>v65536</c>; null otherwise, or when
/// the source doesn't say. Since 1.3.
/// </param>
/// <param name="Files">
/// The files it's made of, as the platform's own store has them, such as an update's package: what lets a file in the
/// library be known as it. Null when the source doesn't say. Since 1.3.
/// </param>
public sealed record CatalogueGame(
    string Id,
    string Name,
    CatalogueGameKind Kind,
    IReadOnlyList<CatalogueRelease> Releases,
    IReadOnlyList<CatalogueName>? OtherNames = null,
    string? ParentId = null,
    string? VersionOfId = null,
    IReadOnlyDictionary<string, string>? Ids = null,
    DateTimeOffset? Changed = null,
    string? Cover = null,
    IReadOnlyList<string>? Screenshots = null,
    string? Version = null,
    IReadOnlyList<CatalogueFile>? Files = null);

/// <summary>A file a game, update or DLC is made of, as its platform's store has it. Only what's public: never a key.</summary>
/// <param name="Name">Its name, or its ID in the store, such as a package's content ID.</param>
/// <param name="Size">Its size in bytes, if the source says.</param>
/// <param name="Hashes">Its checksums, by algorithm, lowercased hex: <c>crc32</c>, <c>md5</c>, <c>sha1</c> or <c>sha256</c>.</param>
public sealed record CatalogueFile(string Name, long? Size = null, IReadOnlyDictionary<string, string>? Hashes = null);

/// <summary>
/// A catalogue that knows a game's add-ons: its DLC, expansions, updates and other parts. Optional; since 1.3.
/// </summary>
public interface ICatalogueAddOns
{
    /// <summary>
    /// A game's add-ons, each with <see cref="CatalogueGame.ParentId"/> the game's ID: an update with its
    /// <see cref="CatalogueGame.Version"/>, one entry for each version the source knows. Empty when it has none, or the
    /// source doesn't have the game.
    /// </summary>
    Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken);
}

/// <summary>
/// A catalogue that can find a game by a serial, the ID a platform gives each release, such as a title ID or product
/// code (<see cref="CatalogueRelease.Serial"/>). Optional; since 1.3.
/// </summary>
public interface ICatalogueSerials
{
    /// <summary>
    /// The games with a release of this serial, given as letters and digits only, upper-cased, such as <c>BLUS30001</c>;
    /// empty when there's none.
    /// </summary>
    Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken);
}

/// <summary>Another name a game has.</summary>
/// <param name="Name">The name.</param>
/// <param name="Note">What it is, as the source says, such as <c>Japanese title</c> or <c>Acronym</c>.</param>
public sealed record CatalogueName(string Name, string? Note = null);

/// <summary>A game coming out on one platform, in one region.</summary>
/// <param name="PlatformId">A <see cref="CataloguePlatform.Id"/>.</param>
/// <param name="Region">Where, as one of <see cref="CatalogueRegions"/>; null when the source doesn't say.</param>
/// <param name="Date">When, as <c>yyyy-MM-dd</c>, <c>yyyy-MM</c> or <c>yyyy</c>, as precisely as the source knows; null when it doesn't.</param>
/// <param name="Status">Whether it came out, or only as far as a beta, or was cancelled.</param>
/// <param name="Serial">
/// The ID the platform gave this release, as the platform writes it, such as a title ID (<c>0100000000010000</c>,
/// <c>BLUS30001</c>) or a product code (<c>CTR-P-AXXE</c>): what pins two catalogues' games, and a dump, to one another.
/// Null when the source doesn't say. Since 1.3. Serials are compared by their letters and digits only, upper-cased, so
/// <c>BLUS-30001</c> is <c>BLUS30001</c>.
/// </param>
public sealed record CatalogueRelease(string PlatformId, string? Region = null, string? Date = null,
    CatalogueReleaseStatus Status = CatalogueReleaseStatus.Released, string? Serial = null);

/// <summary>What sort of game an entry is.</summary>
public enum CatalogueGameKind
{
    /// <summary>A game proper.</summary>
    Game,
    /// <summary>Downloadable content for another game.</summary>
    Dlc,
    /// <summary>An expansion that needs the game.</summary>
    Expansion,
    /// <summary>An expansion that plays on its own.</summary>
    StandaloneExpansion,
    /// <summary>Several games sold as one.</summary>
    Bundle,
    /// <summary>A game made again.</summary>
    Remake,
    /// <summary>A game brought up to date.</summary>
    Remaster,
    /// <summary>A game with more in it than it first had, sold again.</summary>
    ExpandedGame,
    /// <summary>A game brought to another platform as a game of its own.</summary>
    Port,
    /// <summary>A game made from another, by its players.</summary>
    Mod,
    /// <summary>One episode of an episodic game.</summary>
    Episode,
    /// <summary>A season of an episodic game.</summary>
    Season,
    /// <summary>A pack of add-ons.</summary>
    Pack,
    /// <summary>An update to a game.</summary>
    Update,
    /// <summary>A game made from another's code.</summary>
    Fork,
    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>Whether a release came out.</summary>
public enum CatalogueReleaseStatus
{
    /// <summary>It came out.</summary>
    Released,
    /// <summary>Only as early access.</summary>
    EarlyAccess,
    /// <summary>Only as an alpha or beta.</summary>
    Prerelease,
    /// <summary>It was to come out, but didn't.</summary>
    Cancelled,
    /// <summary>It's to come out.</summary>
    Upcoming,
    /// <summary>It came out, and was taken off sale since.</summary>
    Delisted,
}

/// <summary>
/// The regions a release can be in. Coarser than the DATs', which name countries: Romdex puts each of its own regions
/// under one of these, such as France under Europe.
/// </summary>
public static class CatalogueRegions
{
    /// <summary>Everywhere at once.</summary>
    public const string Worldwide = "worldwide";
    /// <summary>The USA and Canada.</summary>
    public const string NorthAmerica = "north-america";
    /// <summary>Europe.</summary>
    public const string Europe = "europe";
    /// <summary>Japan.</summary>
    public const string Japan = "japan";
    /// <summary>Asia outside Japan, Korea and China.</summary>
    public const string Asia = "asia";
    /// <summary>Australia.</summary>
    public const string Australia = "australia";
    /// <summary>New Zealand.</summary>
    public const string NewZealand = "new-zealand";
    /// <summary>South Korea.</summary>
    public const string Korea = "korea";
    /// <summary>China.</summary>
    public const string China = "china";
    /// <summary>Brazil.</summary>
    public const string Brazil = "brazil";

    /// <summary>Every region, in this order.</summary>
    public static readonly IReadOnlyList<string> All = [Worldwide, NorthAmerica, Europe, Japan, Asia, Australia, NewZealand, Korea, China, Brazil];
}

/// <summary>
/// Thrown by a catalogue plugin when its source can't answer right now: overloaded, rate-limiting, down or unreachable.
/// The core treats it as "try again later", and keeps the catalogue it has.
/// </summary>
public sealed class CatalogueUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);
