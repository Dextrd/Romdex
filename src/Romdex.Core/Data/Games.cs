using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Core.Data;

// The catalogue of games, filled from a catalogue plugin such as IGDB: what games exist, on which platforms, released
// where and when. One entry for each game, however many DATs, regions and platforms it has. It sits beside the DAT
// catalogue (systems, titles, dumps) until the views move to it; see docs/plans/catalogue.md. Rows are updated in place
// by the source's IDs, so Romdex's own IDs, and what refers to them, survive every sync.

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

/// <summary>One of a catalogue's platforms that is a platform of Romdex's, and when its games were last synced.</summary>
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
    /// <summary>When its games were last read, all of them or what changed; null until they first are.</summary>
    public DateTime? SyncedAt { get; set; }
    /// <summary>When all of its games were last read: what changed is read in between, and all of them again now and then.</summary>
    public DateTime? FullSyncAt { get; set; }
}

/// <summary>A game: one work, across every platform and region it came out on.</summary>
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
    public DateTime SyncedAt { get; set; } = DateTime.UtcNow;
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
    public List<EditionRelease> Releases { get; set; } = [];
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
