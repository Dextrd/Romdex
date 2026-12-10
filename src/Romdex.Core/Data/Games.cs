using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Core.Data;

// The games Romdex keeps from the catalogue plugin, such as IGDB, which it otherwise asks live: those something of the
// user's points to, such as a file in the library. One entry for each game, however many DATs, regions and platforms it
// has. It sits beside the DAT catalogue (systems, titles, dumps) until the views move to it; see docs/plans/catalogue.md.
// Rows are updated in place by the source's IDs, so Romdex's own IDs, and what refers to them, survive each look-up.

/// <summary>
/// A platform Romdex knows (<c>KnownSystems</c>), such as the PS2. Several DATs, and several of a catalogue's platforms,
/// can feed one: IGDB's Family Computer and NES are both the NES.
/// </summary>
public class Platform
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Its short name in <c>KnownSystems</c>, such as <c>PS2</c>: what it's found by.</summary>
    public required string Key { get; set; }
    public required string Name { get; set; }
    public List<PlatformSource> Sources { get; set; } = [];
}

/// <summary>One of a catalogue's platforms that is a platform of Romdex's: how a game's releases find their editions.</summary>
public class PlatformSource
{
    public Guid PlatformId { get; set; }
    public Platform? Platform { get; set; }
    /// <summary>The catalogue's scheme, such as <c>igdb</c>.</summary>
    public required string Scheme { get; set; }
    /// <summary>The catalogue's ID for it.</summary>
    public required string SourceId { get; set; }
    /// <summary>The catalogue's name for it, such as <c>Family Computer</c>.</summary>
    public required string Name { get; set; }
}

/// <summary>
/// A game: one work, across every platform and region it came out on. Kept while something points to it, and looked up
/// again now and then.
/// </summary>
public class Game
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The catalogue's scheme, such as <c>igdb</c>; with <see cref="SourceId"/>, what it's found by.</summary>
    public required string Scheme { get; set; }
    public required string SourceId { get; set; }
    public required string Name { get; set; }
    public CatalogueGameKind Kind { get; set; }
    /// <summary>The catalogue's ID for the game it belongs to, for a DLC or other part of a game; and that game, once Romdex has it.</summary>
    public string? ParentSourceId { get; set; }
    public Guid? ParentGameId { get; set; }
    /// <summary>The catalogue's ID for the game it's a version of, such as an edition's game; and that game, once Romdex has it.</summary>
    public string? VersionOfSourceId { get; set; }
    public Guid? VersionOfGameId { get; set; }
    /// <summary>Its other names, such as its Japanese title, as JSON: a list of the contract's <c>CatalogueName</c>.</summary>
    public string OtherNamesJson { get; set; } = "[]";
    /// <summary>When the catalogue last changed it, if it says.</summary>
    public DateTime? ChangedAt { get; set; }
    /// <summary>Where the catalogue keeps its cover, if it has one: fetched and kept the first time it's shown.</summary>
    public string? CoverUrl { get; set; }
    /// <summary>
    /// Where the catalogue keeps its screenshots, as a JSON list of addresses: shown on its pages. Null until a catalogue
    /// that says was asked.
    /// </summary>
    public string? ScreenshotsJson { get; set; }
    /// <summary>When it was last looked up in the catalogue.</summary>
    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;
    /// <summary>A game no catalogue has, made from what a DAT says of a file the library has, such as a prototype.</summary>
    public bool Local { get; set; }
    /// <summary>For an update, its version as the platform numbers it, such as <c>01.02</c>; null otherwise, or when no catalogue says.</summary>
    public string? Version { get; set; }
    /// <summary>
    /// The files it's made of, as its platform's store has them, as JSON: a list of the contract's <c>CatalogueFile</c>.
    /// Null when no catalogue says.
    /// </summary>
    public string? FilesJson { get; set; }
    /// <summary>
    /// The catalogues that have filled the game in, comma-separated, such as <c>igdb,titledb</c>: those it was looked for
    /// in, with its add-ons, without the catalogue failing. One that's on and not here fills it in when its page is
    /// opened. Null for none yet, as for a game kept before there were add-ons.
    /// </summary>
    public string? FilledWith { get; set; }
    public List<Edition> Editions { get; set; } = [];
    public List<GameExternalId> ExternalIds { get; set; } = [];
}

/// <summary>A game on one platform: what a platform's page lists, and what's owned or missing.</summary>
public class Edition
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid GameId { get; set; }
    public Game? Game { get; set; }
    public Guid PlatformId { get; set; }
    public Platform? Platform { get; set; }

    /// <summary>When someone said never to want it, such as for Get on everything you wish for.</summary>
    public DateTime? IgnoredAt { get; set; }

    public List<EditionRelease> Releases { get; set; } = [];
    public List<EditionSerial> Serials { get; set; } = [];
}

/// <summary>An edition coming out in one region, on one date, as far as the catalogue knows.</summary>
public class EditionRelease
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EditionId { get; set; }
    /// <summary>One of the contract's <c>CatalogueRegions</c>; null when the catalogue doesn't say.</summary>
    public string? Region { get; set; }
    /// <summary>As <c>yyyy-MM-dd</c>, <c>yyyy-MM</c> or <c>yyyy</c>, as precisely as the catalogue knows; null when it doesn't.</summary>
    public string? Date { get; set; }
    public CatalogueReleaseStatus Status { get; set; }
    /// <summary>
    /// The scheme of the catalogue after the core one that said it, for a region the game's own catalogue doesn't know;
    /// null for the game's own catalogue's.
    /// </summary>
    public string? Source { get; set; }
}

/// <summary>
/// An ID a platform gave one of an edition's releases, such as a title ID (<c>BLUS30001</c>) or product code: what pins
/// two catalogues' games, and a dump, to one another. An edition can have several, one or more in each region.
/// </summary>
public class EditionSerial
{
    public Guid EditionId { get; set; }
    /// <summary>As the platform writes it, upper-cased.</summary>
    public required string Serial { get; set; }
    /// <summary>One of the contract's <c>CatalogueRegions</c>; null when the catalogue doesn't say.</summary>
    public string? Region { get; set; }
    /// <summary>The scheme of the catalogue that said it.</summary>
    public required string Scheme { get; set; }
}

/// <summary>
/// A game's ID in a scheme, such as <c>igdb</c> or <c>igdb-slug</c>: how what other plugins know of a game, such as
/// Hasheous's IGDB ID for a dump, finds it, as Melodex's crosswalk does.
/// </summary>
public class GameExternalId
{
    public Guid GameId { get; set; }
    public required string Scheme { get; set; }
    public required string Value { get; set; }
}

/// <summary>How a library file came to be linked to its edition.</summary>
public enum LinkMethod
{
    /// <summary>Its name, searched in the catalogue on its platform.</summary>
    Name,

    /// <summary>A retriever brought it in for a request of that edition.</summary>
    Retriever,

    /// <summary>
    /// Its hashes match a DAT's dump linked to the game: only where its name couldn't say, as the verifiers match a file
    /// only when nothing else can.
    /// </summary>
    Dat,

    /// <summary>Someone linked it: never changed by Romdex.</summary>
    Person,

    /// <summary>
    /// It's an update or DLC of a game: its name has the title ID (and an update's, its version) a catalogue gives it, or
    /// its hashes are the ones a catalogue lists for it.
    /// </summary>
    Id,
}

/// <summary>What the verifiers, and metadata plugins that know dumps by their hashes, say of a link.</summary>
public enum LinkCheck
{
    /// <summary>Nothing knows the file's hashes: a hack, a translation, a dump no DAT has. Still linked and owned.</summary>
    Unchecked,

    /// <summary>A DAT's dump of these hashes is named as the game is, or a metadata plugin's IGDB ID for them is the game's.</summary>
    Confirmed,

    /// <summary>The hashes say it's another game: listed in Review.</summary>
    Contradicted,
}

/// <summary>
/// What a file in the library is: a region of an edition of a game, linked by its name, a retriever, a person, or, where
/// nothing else could say, a DAT. Keyed on its largest content's SHA-1, so it survives the file being moved, renamed or
/// hashed again. Romdex links a file only once it knows its region; a person can link one without.
/// </summary>
public class CopyLink
{
    /// <summary>Lower-case hex, as the library's hashes are.</summary>
    public required string Sha1 { get; set; }

    public Guid EditionId { get; set; }
    public Edition? Edition { get; set; }

    /// <summary>The catalogue's regions it's from, comma-separated, such as <c>north-america</c>; empty when no one knows.</summary>
    public string Regions { get; set; } = "";

    /// <summary>The DATs' finer regions it's from, comma-separated, such as <c>France</c>; empty when its name or DAT didn't say.</summary>
    public string DatRegions { get; set; } = "";

    public LinkMethod Method { get; set; }
    public LinkCheck Check { get; set; }

    /// <summary>For a contradicted link, the name the hashes say it is, such as a DAT's dump name.</summary>
    public string? CheckedAs { get; set; }

    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A copy someone vouched for, though no verifier knows its hashes: they're that game, in those regions, as a DAT's dump
/// would say. A link to it is confirmed by them, as by a DAT, so it counts as verified everywhere. Keyed as a link is, on
/// the file's largest content's SHA-1: Romdex's own DAT, in a way.
/// </summary>
public class VerifiedCopy
{
    /// <summary>Lower-case hex, as the library's hashes are.</summary>
    public required string Sha1 { get; set; }

    public Guid EditionId { get; set; }
    public Edition? Edition { get; set; }

    /// <summary>The catalogue's regions, comma-separated, as the link had them when it was vouched for.</summary>
    public string Regions { get; set; } = "";

    /// <summary>The DATs' finer regions, comma-separated, as the link had them.</summary>
    public string DatRegions { get; set; } = "";

    /// <summary>Who vouched for it: a user's name.</summary>
    public required string VerifiedBy { get; set; }

    public DateTime VerifiedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>What looking a name up in the catalogue found.</summary>
public enum NameLookupResult
{
    /// <summary>Games named so: a file is linked when one of them, alone or by its regions, came out as it did.</summary>
    Found,

    /// <summary>Only games named somewhat like it: suggestions in Review.</summary>
    Suggested,

    /// <summary>Nothing like it.</summary>
    Nothing,
}

/// <summary>
/// A name looked up in the catalogue on a platform, kept so that the files of one game, and later scans, ask once. Asked
/// again after a while, for games the catalogue has added since.
/// </summary>
public class NameLookup
{
    /// <summary>The platform's short name, such as <c>PS2</c>; empty when the files' platform isn't known.</summary>
    public required string Platform { get; set; }

    /// <summary>The name as <c>Games.Key</c> has it.</summary>
    public required string Key { get; set; }

    /// <summary>The name as it was searched for.</summary>
    public required string Name { get; set; }

    public required string Scheme { get; set; }
    public NameLookupResult Result { get; set; }

    /// <summary>What was found, as JSON: a list of <c>NameCandidate</c>, best first.</summary>
    public string CandidatesJson { get; set; } = "[]";

    /// <summary>The other ways the name was searched for, '|'-separated, such as its American spelling; empty when none.</summary>
    public string Tried { get; set; } = "";

    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A DAT title that's a game on a platform: what lays the verifiers' dumps, with their finer regions, beside the
/// catalogue's game. Made by name (the game's, or one of its other names, in any word order), by a metadata plugin's
/// IGDB ID for its dumps, or by a file that only its DAT could identify. A DAT's titles linked to nothing are ignored.
/// </summary>
public class DatLink
{
    public Guid TitleId { get; set; }
    public Title? Title { get; set; }
    public Guid EditionId { get; set; }
    public Edition? Edition { get; set; }
    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;
}
