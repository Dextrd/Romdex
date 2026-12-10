using Romdex.Core.Catalogue;

namespace Romdex.Core.Data;

// The catalogue, filled from DATs by index plugins. The DATs define it; the core only adds its own IDs and the grouping
// into titles. Each import updates entries in place by name, so IDs, and what refers to them, survive a new DAT version.

/// <summary>A platform as one DAT describes it, such as <c>Nintendo - Game Boy</c>.</summary>
public class CatalogueSystem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The DAT's name for it. Where two index plugins have the same system, the newest DAT wins.</summary>
    public required string Name { get; set; }

    /// <summary>Who publishes the DAT, such as <c>no-intro</c> or <c>redump</c>.</summary>
    public required string Source { get; set; }

    public required string DatVersion { get; set; }
    public DateTime? DatDate { get; set; }

    /// <summary>The version of the clone list its index plugin grouped its dumps with, such as Retool's; null for none.</summary>
    public string? CloneList { get; set; }

    /// <summary>The index plugin it came from, and that plugin's ID for it.</summary>
    public Guid? PluginInstanceId { get; set; }

    public required string PluginSystemId { get; set; }

    /// <summary>For a DAT of BIOS files only, such as Redump's, the system they're for: they show on its page.</summary>
    public Guid? BiosForId { get; set; }

    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;

    public List<Title> Titles { get; set; } = [];
    public List<Dump> Dumps { get; set; } = [];
}

/// <summary>The game as people think of it, across its regions and revisions: a parent and its clones.</summary>
public class Title
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid SystemId { get; set; }
    public CatalogueSystem? System { get; set; }

    /// <summary>The parent's name without its tags, such as <c>Tetris</c>.</summary>
    public required string Name { get; set; }

    /// <summary>What the title is found by: its name, cased and spaced the same whatever the DAT does.</summary>
    public required string Key { get; set; }

    /// <summary>When someone said never to list it as missing.</summary>
    public DateTime? IgnoredAt { get; set; }

    /// <summary>The dump someone chose to prefer over what 1G1R would pick.</summary>
    public Guid? PreferredDumpId { get; set; }

    public List<Dump> Dumps { get; set; } = [];
}

/// <summary>One DAT entry: a specific region, language set and revision of a game, or a BIOS.</summary>
public class Dump
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid SystemId { get; set; }
    public Guid TitleId { get; set; }
    public Title? Title { get; set; }

    public required string Name { get; set; }
    public string? CloneOf { get; set; }
    public string? Serial { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }

    // Read from the name by DumpNames, and kept so lists don't parse every name each time.

    /// <summary>The name without its disc tag: every disc of one release shares it.</summary>
    public required string Release { get; set; }

    public string? Disc { get; set; }

    /// <summary>Comma-separated, in the name's order.</summary>
    public string Regions { get; set; } = "";

    public string Languages { get; set; } = "";
    public string Revision { get; set; } = "";
    public DumpKinds Kinds { get; set; }

    public List<DumpFile> Files { get; set; } = [];
}

/// <summary>
/// What a metadata plugin, such as Hasheous, knows of a dump: its name as people know it, and its cover, kept in
/// the data folder. Kept apart from the dump, which the DATs define.
/// </summary>
public class DumpArt
{
    public Guid DumpId { get; set; }
    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;

    /// <summary>The game's name as people know it, which a DAT's name may not be.</summary>
    public string? Name { get; set; }

    /// <summary>The cover's file in the data folder's <c>art</c> folder, such as <c>{dumpId}.png</c>; null when there's none.</summary>
    public string? CoverFile { get; set; }

    /// <summary>The source's IDs for the game, such as IGDB's, by scheme, as JSON.</summary>
    public string IdsJson { get; set; } = "{}";

    /// <summary>Pages about the game, such as its IGDB page, by the site's name, as JSON.</summary>
    public string LinksJson { get; set; } = "{}";

    /// <summary>What the game is, in a paragraph or so, from the source.</summary>
    public string? Description { get; set; }

    /// <summary>Why the lookup failed, when it did: it's tried again later.</summary>
    public string? Error { get; set; }

    /// <summary>
    /// Which metadata plugins it was looked up with, as they were set up then: a lookup with others, such as before
    /// one was added or set up differently, isn't one lately however new it is.
    /// </summary>
    public string? AskedOf { get; set; }
}

/// <summary>
/// What a metadata plugin, such as Hasheous, knows of a game on a platform by the checksums of the library's own copies
/// of it, or by its name: what a verifier's dump would say, for a game no verifier lists, or with none on. Its cover is
/// kept in the data folder.
/// </summary>
public class EditionArt
{
    public Guid EditionId { get; set; }
    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;

    /// <summary>The SHA-1s of the copies it was looked up by, comma-separated: it's looked up again when there's another.</summary>
    public string Copies { get; set; } = "";

    /// <summary>The game's name as the source knows it.</summary>
    public string? Name { get; set; }

    /// <summary>The cover's file in the data folder's <c>art</c> folder, such as <c>{editionId}.png</c>; null when there's none.</summary>
    public string? CoverFile { get; set; }

    /// <summary>The sources' IDs for the game, such as IGDB's, by scheme, as JSON.</summary>
    public string IdsJson { get; set; } = "{}";

    /// <summary>Pages about the game, such as its IGDB page, by the site's name, as JSON.</summary>
    public string LinksJson { get; set; } = "{}";

    /// <summary>What the game is, in a paragraph or so, from the source.</summary>
    public string? Description { get; set; }

    /// <summary>Why the lookup failed, when it did: it's tried again later.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// What a game is on a platform, from the metadata plugins, by the catalogue's IDs for it and those its dumps were found
/// with: when it came out, who made it, its reviews, its pictures. Looked up the first time its page is shown, and again
/// now and then.
/// </summary>
public class GameAbout
{
    /// <summary>
    /// What it's kept by: Romdex's ID for the edition, or one made from the catalogue's IDs for a game it doesn't keep;
    /// before the catalogue, a DAT title's ID.
    /// </summary>
    public Guid TitleId { get; set; }
    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;

    /// <summary>The plugins' details, merged, as JSON: a <c>GameDetails</c> of the metadata contract. Null when none knew the game.</summary>
    public string? DetailsJson { get; set; }

    /// <summary>The IDs it was looked up by, and the plugins that were on, as JSON: it's looked up again when either changes.</summary>
    public string IdsJson { get; set; } = "{}";

    /// <summary>Why the lookup failed, when it did: it's tried again later.</summary>
    public string? Error { get; set; }

    /// <summary>
    /// Pictures of the game on the title's system, as JSON: a list of the metadata contract's <c>GameImage</c>. Null
    /// until they're looked up.
    /// </summary>
    public string? ImagesJson { get; set; }
}

/// <summary>
/// A game named in a series, as found by searching the catalogue for its name: enough for its tile on another game's
/// page, without keeping the game. Kept by the catalogue's scheme and the name's key, found or not, and looked for again
/// now and then.
/// </summary>
public class SeriesTile
{
    /// <summary>The scheme of the catalogue it was looked for in, such as <c>igdb</c>.</summary>
    public string Scheme { get; set; } = "";

    /// <summary>The name as a series lists it, as <c>Games.Key</c> makes it.</summary>
    public string NameKey { get; set; } = "";

    /// <summary>The catalogue's ID for the game found; null when none was found by the name.</summary>
    public string? SourceId { get; set; }

    /// <summary>The game found, as JSON: a <c>CatalogueGame</c> of the catalogue contract. Null when none was found.</summary>
    public string? GameJson { get; set; }

    public DateTime LookedUpAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One file of a dump: a cartridge image, or a disc's cue sheet or one of its tracks.</summary>
public class DumpFile
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DumpId { get; set; }
    public Dump? Dump { get; set; }

    public required string Name { get; set; }
    public long Size { get; set; }

    /// <summary>Lower-case hex, as are the others. Any may be missing where the DAT leaves it out.</summary>
    public string? Crc32 { get; set; }

    public string? Md5 { get; set; }
    public string? Sha1 { get; set; }
}
