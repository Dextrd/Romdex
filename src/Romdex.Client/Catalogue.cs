namespace Romdex.Client;

/// <summary>Where a game stands in the library. Worked out from hashes each time; never stored.</summary>
public enum TitleStatus
{
    /// <summary>A whole dump of it is in the library: every file, every disc.</summary>
    Owned,

    /// <summary>Some discs of a multi-disc release are, but not all.</summary>
    Partial,

    /// <summary>Not owned, and the library has files of it that don't verify: a disc with tracks missing or wrong, or a file with its name but other hashes.</summary>
    Bad,

    Missing,
}

/// <summary>Where one dump stands in the library.</summary>
public enum DumpStatus
{
    /// <summary>Every file verifies.</summary>
    Good,

    /// <summary>Some of its files verify, others are missing.</summary>
    Incomplete,

    /// <summary>A library file has one of its names but other hashes.</summary>
    Bad,

    Missing,
}

/// <summary>What a dump is beyond a retail game, as its name or DAT category says.</summary>
public enum DumpKind
{
    Demo,
    Beta,
    Proto,
    Pirate,
    Unlicensed,
    Aftermarket,
    Homebrew,
    Program,
    Debug,
    Bad,
    Alternate,
    Update,
    Dlc,
}

/// <summary>
/// How well what you have of a game fits your region tiers, shown as a dot beside it: gold, green, amber or red.
/// </summary>
public enum RegionFit
{
    /// <summary>Gold: the best your tiers allow. Every wanted region it came out in; or, out in none, the best fallback there is.</summary>
    Best,

    /// <summary>Green: at least one wanted region, but not every one it came out in.</summary>
    Some,

    /// <summary>Amber: only fallback regions, while a better copy exists.</summary>
    Fallback,

    /// <summary>Red: only regions never to be fetched, such as from a library made before, or a change of mind.</summary>
    Never,
}

/// <summary>Where a region stands in someone's preferences.</summary>
public enum RegionTier
{
    /// <summary>A region you want a copy of.</summary>
    Wanted,

    /// <summary>Good enough when a game came out in no wanted region; the first that has a dump wins.</summary>
    Fallback,

    /// <summary>Never fetched, even when it's the only dump there is.</summary>
    Never,
}

/// <summary>
/// 1G1R ("one game, one ROM") choices for a system: which regions you want, which will do, and which never to fetch;
/// then languages, and the kinds of dump left out.
/// </summary>
/// <param name="Wanted">Regions you want a copy of, the main one first. Getting a game asks for each it came out in.</param>
/// <param name="Fallback">
/// Regions that will do when a game came out in no wanted region, best first. Regions in no tier come after these.
/// </param>
/// <param name="Never">Regions never fetched; a game only in these isn't counted as missing.</param>
/// <param name="Languages">Languages in order of preference, as two-letter codes such as <c>En</c>.</param>
/// <param name="Hidden">Kinds of dump left out: a title of only these isn't listed, unless it's owned.</param>
/// <param name="VerifiedOnly">
/// Only fetch copies a verifier vouches for: one that arrives unverified is held for you to look at, rather than filed.
/// </param>
public sealed record SystemPreferences(
    IReadOnlyList<string> Wanted,
    IReadOnlyList<string> Fallback,
    IReadOnlyList<string> Never,
    IReadOnlyList<string> Languages,
    IReadOnlyList<DumpKind> Hidden,
    bool VerifiedOnly = false)
{
    /// <summary>As Romdex preferred regions before the tiers: Europe, with World as good, then the UK, USA, Australia and Japan.</summary>
    public static SystemPreferences Default { get; } = new(
        ["Europe"],
        ["UK", "USA", "Australia", "Japan"],
        [],
        ["En"],
        [DumpKind.Demo, DumpKind.Beta, DumpKind.Proto, DumpKind.Pirate, DumpKind.Program, DumpKind.Debug, DumpKind.Bad]);

    /// <summary>Every region the DATs name, the commonest first.</summary>
    public static readonly IReadOnlyList<string> Regions =
    [
        "World", "Europe", "USA", "Japan", "UK", "Australia", "Canada", "Asia", "Korea", "China", "Taiwan", "Hong Kong", "Brazil", "Latin America",
        "Mexico", "Argentina", "France", "Germany", "Italy", "Spain", "Netherlands", "Belgium", "Sweden", "Norway", "Denmark", "Finland",
        "Scandinavia", "Nordic", "Portugal", "Greece", "Poland", "Russia", "Austria", "Switzerland", "Ireland", "New Zealand", "India",
        "South Africa", "Croatia", "Czech", "Hungary", "Turkey", "Israel", "United Arab Emirates", "Singapore", "Thailand", "Indonesia", "Unknown",
    ];

    /// <summary><c>World</c> stands for every region: a world dump is as good as one of the first wanted region.</summary>
    public const string World = "World";

    // Places, lower being better: wanted regions first, then fallbacks, then regions in no tier, then never.
    private const int FallbackAt = 1_000, UnlistedAt = 2_000, NeverAt = 3_000;

    /// <summary>A region's tier: listed, or Fallback for one in none. World is wanted unless it's listed as never.</summary>
    public RegionTier TierOf(string region) =>
        Contains(Never, region) ? RegionTier.Never
        : Contains(Wanted, region) || region.Equals(World, StringComparison.OrdinalIgnoreCase) ? RegionTier.Wanted
        : RegionTier.Fallback;

    /// <summary>A dump's tier, by the best of its regions; a dump that names none counts as a fallback.</summary>
    public RegionTier TierOf(IReadOnlyList<string> regions) =>
        regions.Count == 0 ? RegionTier.Fallback : regions.Min(TierOf);

    /// <summary>Where a dump of these regions comes in order of preference: lower is better.</summary>
    public int RankOf(IReadOnlyList<string> regions) => regions.Count == 0 ? UnlistedAt : regions.Min(RankOf);

    private int RankOf(string region)
    {
        if (Contains(Never, region))
            return NeverAt;
        if (region.Equals(World, StringComparison.OrdinalIgnoreCase))
            return 0;
        var wanted = IndexIn(Wanted, region);
        if (wanted >= 0)
            return wanted;
        var fallback = IndexIn(Fallback, region);
        return fallback >= 0 ? FallbackAt + fallback : UnlistedAt;
    }

    private static bool Contains(IReadOnlyList<string> list, string region) => IndexIn(list, region) >= 0;

    private static int IndexIn(IReadOnlyList<string> list, string region)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Equals(region, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }
}

/// <summary>Body and answer of <c>GET/PUT /systems/{id}/preferences</c>.</summary>
/// <param name="Own">The system has preferences of its own; otherwise it follows everyone's default.</param>
public sealed record SystemPreferencesInfo(SystemPreferences Preferences, bool Own);

/// <summary>A dump, named.</summary>
/// <param name="EditionId">The game on a platform it's a dump of, where the answer gives it, such as under Review, to get it by.</param>
public sealed record DumpRef(Guid Id, string Name, IReadOnlyList<string> Regions, Guid? EditionId = null);

/// <summary>
/// What a game is, from the metadata plugins, such as Hasheous and Wikipedia: what it's about, when it came out, who
/// made it, its reviews, and pages about it elsewhere. Every part is optional: what no plugin knows is empty.
/// </summary>
/// <param name="Summary">What it's about, in a paragraph or a few, as plain text; paragraphs are separated by a blank line.</param>
/// <param name="SummarySource">Who wrote it, to credit, such as <c>Wikipedia</c>.</param>
/// <param name="SummaryUrl">The page it's from, to read more.</param>
/// <param name="Released">When it came out, earliest first: on its platform where the plugins say, else everywhere they know of.</param>
/// <param name="Scores">What reviewers gave it, the aggregates such as Metacritic first.</param>
/// <param name="Links">Pages about it elsewhere, such as IGDB's and Wikipedia's.</param>
/// <param name="Ratings">What age rating boards gave it, one each.</param>
/// <param name="Images">Pictures of it on its platform, such as its title screen.</param>
/// <param name="InSeries">
/// The other games in each of its series that Romdex keeps, on any platform, the most widely released first: each game
/// once, in the first series it's in.
/// </param>
public sealed record GameInfo(
    string? Summary,
    string? SummarySource,
    string? SummaryUrl,
    IReadOnlyList<ReleaseDate> Released,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Modes,
    IReadOnlyList<string> Series,
    IReadOnlyList<Credit> Credits,
    IReadOnlyList<ReviewScore> Scores,
    IReadOnlyList<GameLink> Links,
    IReadOnlyList<AgeRating> Ratings,
    IReadOnlyList<Screenshot> Images,
    IReadOnlyList<SeriesGames>? InSeries = null)
{
    public static GameInfo Empty { get; } = new(null, null, null, [], [], [], [], [], [], [], [], [], [], []);

    /// <summary>Still being looked up: this is what's been found so far, and asking again gives more.</summary>
    public bool Loading { get; init; }

    /// <summary>Where the reviews' scores are from, to credit it, such as <c>Wikipedia</c>; null where there are none.</summary>
    public string? ScoresSource { get; init; }

    /// <summary>The page they're from, where known.</summary>
    public string? ScoresUrl { get; init; }
}

/// <summary>The games of a series, such as <c>Sonic the Hedgehog</c>, as Search lists games.</summary>
public sealed record SeriesGames(string Name, IReadOnlyList<CatalogueGameResult> Games);

/// <summary>What an age rating board gave a game.</summary>
/// <param name="Board">Which: <c>ESRB</c>, <c>PEGI</c>, <c>CERO</c>, <c>USK</c> or <c>ACB</c>.</param>
/// <param name="Rating">Its mark, lowercased, such as <c>e10</c> for ESRB's Everyone 10+ or <c>12</c> for PEGI 12.</param>
/// <param name="Name">As people read it, such as <c>Everyone 10+</c>.</param>
public sealed record AgeRating(string Board, string Rating, string Name);

/// <summary>A picture of a game.</summary>
/// <param name="Kind"><c>title</c> for its title screen, <c>screenshot</c> for play.</param>
/// <param name="Url">Where the core serves it, relative to the server.</param>
/// <param name="Source">Where it's from, to credit it.</param>
public sealed record Screenshot(string Kind, string Url, string Source);

/// <summary>When a game came out somewhere.</summary>
/// <param name="Date">As <c>yyyy-MM-dd</c>, <c>yyyy-MM</c> or <c>yyyy</c>, as precisely as it's known.</param>
/// <param name="Platform">On what, when it came out on several at different times.</param>
public sealed record ReleaseDate(string? Region, string Date, string? Platform);

/// <summary>Who made a game in one role, such as its director or composer.</summary>
public sealed record Credit(string Role, IReadOnlyList<string> Names);

/// <summary>What a reviewer gave a game, such as <c>88/100</c>.</summary>
/// <param name="Score">One score: of several reviewers', their average; of several years', the one nearest the platform's release.</param>
/// <param name="Detail">What the reviewer gave, as written, where it was several scores; else null.</param>
public sealed record ReviewScore(string Reviewer, string Score, string? Detail = null);

/// <summary>A page about a game on another site.</summary>
public sealed record GameLink(string Site, string Url);

/// <summary>One dump of a title, as the DAT lists it, and whether the library has it.</summary>
/// <param name="Preferred">The one 1G1R picks, or someone chose.</param>
/// <param name="Tier">Its regions' tier in the system's preferences: wanted, fallback or never.</param>
/// <param name="Hidden">Left out by the system's preferences, such as a demo.</param>
/// <param name="Verifier">Who publishes the DAT that lists it, such as <c>no-intro</c> or <c>redump</c>.</param>
public sealed record DumpInfo(
    Guid Id,
    string Name,
    string? Serial,
    IReadOnlyList<string> Regions,
    IReadOnlyList<string> Languages,
    IReadOnlyList<DumpKind> Kinds,
    string? Disc,
    DumpStatus Status,
    bool Preferred,
    bool Hidden,
    IReadOnlyList<DumpFileInfo> Files,
    RegionTier? Tier = null,
    string? Verifier = null);

/// <summary>One file of a dump, with its hashes, and where the library has it.</summary>
/// <param name="Library">The library files that verify as it.</param>
public sealed record DumpFileInfo(string Name, long Size, string? Crc32, string? Md5, string? Sha1, IReadOnlyList<LibraryPlace> Library);

/// <summary>Where in the library something is: a file, and the entry inside it for an archive or a CHD.</summary>
/// <param name="LinkId">
/// Where a game's dump file is: the link that counts it as that file, when no DAT does, as <c>GET /review/links</c>
/// lists it; null where the DAT's hashes match it.
/// </param>
public sealed record LibraryPlace(Guid FileId, string Path, string? Entry, Guid? LinkId = null);

/// <summary>A platform's BIOS and firmware.</summary>
/// <param name="Items">Those its verifiers' DATs list; empty without one.</param>
/// <param name="Needed">What the platform's emulator looks for, when it plays in the browser and uses a BIOS.</param>
/// <param name="Named">Those emulators look for by name, built into Romdex, each with the library's file of that name.</param>
public sealed record BiosList(IReadOnlyList<DumpInfo> Items, BiosNeed? Needed = null, IReadOnlyList<BiosFile>? Named = null);

/// <summary>A BIOS or firmware file as emulators name it.</summary>
/// <param name="Name">Its name, such as <c>scph5501.bin</c>.</param>
/// <param name="Path">The library's file of that name, relative to the library; null when it has none.</param>
public sealed record BiosFile(string Name, string? Path);

/// <summary>Which files a scan matches again, as well as new and changed ones.</summary>
public enum Rematch
{
    /// <summary>Only new and changed files.</summary>
    None,

    /// <summary>Files no game was found for, deferred ones too: the catalogue is asked about their names again now.</summary>
    Unmatched,

    /// <summary>Every file, except ones you linked yourself and ones a fetch brought: their names are looked up afresh.</summary>
    All,
}

/// <summary>Body of <c>POST /library/scan</c>.</summary>
public sealed record ScanLibrary(Rematch Rematch = Rematch.None);

/// <summary>What the library holds, in total.</summary>
/// <param name="Unknown">Files, and files inside archives, that match nothing.</param>
/// <param name="Unreadable">Files that couldn't be read, such as damaged archives.</param>
/// <param name="ToReview">Everything waiting under Review's tabs: files, dumps and arrivals, not counting those deferred or hidden.</param>
public sealed record LibraryStatus(int Files, long Bytes, int Unknown, int Unreadable, DateTime? ScannedAt, DateTime? CatalogueUpdatedAt, int ToReview = 0);

/// <summary>A platform the library has games on, as the catalogue sees it.</summary>
/// <param name="Key">Its short name, such as <c>PS2</c>: what it's found by.</param>
/// <param name="Name">Its name, such as <c>PlayStation 2</c>.</param>
/// <param name="Games">Games you have on it.</param>
/// <param name="Verified">Of those, how many a verifier vouches for a copy of.</param>
/// <param name="Files">Files of those games.</param>
/// <param name="Art">Where a picture of it is, relative to the app's base: 404 there when there's none.</param>
/// <param name="Verifiers">Whether a verifier is on: without one, how many are verified isn't said.</param>
public sealed record LibraryPlatform(string Key, string Name, int Games, int Verified, int Files, string Art, bool Verifiers = true);

/// <summary>A game you have on a platform: an edition of a catalogue game.</summary>
/// <param name="EditionId">Romdex's ID for the game on the platform.</param>
/// <param name="GameId">Romdex's ID for the game.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Regions">The catalogue's regions your copies are from, such as <c>europe</c>; empty when no one knows.</param>
/// <param name="Files">Your files of it.</param>
/// <param name="Verified">Of those, how many a verifier vouches for.</param>
/// <param name="Cover">Where its cover is, relative to the app's base; null when nothing has one.</param>
/// <param name="CatalogueId">The catalogue's ID for the game, such as IGDB's: what its page is found by.</param>
/// <param name="Fit">How well your copies fit the platform's region tiers, as its dot shows; null when no copy's region is known.</param>
/// <param name="WantedMissing">Wanted regions it came out in that you have no copy from.</param>
/// <param name="Starred">You starred it, as you see stars: the game's, or with each platform rated separately, this platform's.</param>
/// <param name="Bad">Of your files, how many their hashes say are another game.</param>
public sealed record LibraryEdition(Guid EditionId, Guid GameId, string Name, string Platform, IReadOnlyList<string> Regions, int Files, int Verified, string? Cover,
    string CatalogueId = "", RegionFit? Fit = null, IReadOnlyList<string>? WantedMissing = null, bool Starred = false, int Bad = 0);

/// <summary>A page of the games you have.</summary>
/// <param name="Verifiers">Whether a verifier is on: without one, whether a copy is verified isn't said.</param>
public sealed record LibraryEditionPage(IReadOnlyList<LibraryEdition> Items, int Total, bool Verifiers = true);

/// <summary>The catalogue of games in use, which Romdex asks live, and how many games it keeps from it.</summary>
/// <param name="Plugin">The catalogue plugin in use; null when none is on.</param>
/// <param name="Kept">Games Romdex keeps: those something of yours points to, such as a file in your library.</param>
/// <param name="Platforms">Romdex's platforms the catalogue has.</param>
public sealed record CatalogueOfGames(string? Plugin, int Kept, int Platforms);

/// <summary>A game in the catalogue of games, as a live search or look-up found it.</summary>
/// <param name="Id">The catalogue's ID for it.</param>
/// <param name="Name">The name people know it by.</param>
/// <param name="Kind">What sort of game it is, such as <c>Game</c>, <c>Dlc</c> or <c>Bundle</c>.</param>
/// <param name="Platforms">Romdex's platforms it came out on, by their short names, such as <c>PS2</c>.</param>
/// <param name="FirstReleased">When it first came out anywhere, as precisely as the catalogue knows.</param>
/// <param name="OtherNames">Its other names, such as its Japanese title.</param>
/// <param name="Releases">Where and when it came out, by the catalogue's platform IDs.</param>
/// <param name="KeptId">Romdex's ID for it, when Romdex keeps it.</param>
/// <param name="Cover">Where its cover is, relative to the app's base; null when the catalogue has none.</param>
/// <param name="Have">The platforms you have it on, by their short names; empty when none.</param>
public sealed record CatalogueGameResult(string Id, string Name, string Kind, IReadOnlyList<string> Platforms, string? FirstReleased,
    IReadOnlyList<string> OtherNames, IReadOnlyList<CatalogueGameRelease> Releases, Guid? KeptId, string? Cover = null, IReadOnlyList<string>? Have = null);

/// <summary>One of Romdex's platforms the catalogue has.</summary>
/// <param name="Key">Its short name, such as <c>PS2</c>.</param>
public sealed record CataloguePlatformInfo(string Key, string Name);

/// <summary>
/// A game on one platform, whether or not you have it: what the catalogue says of it, the verifiers' dumps of it, and
/// your copies of it.
/// </summary>
/// <param name="CatalogueId">The catalogue's ID for the game, such as IGDB's.</param>
/// <param name="Kind">What sort of game it is, such as <c>Game</c> or <c>Dlc</c>.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Platforms">Every platform of Romdex's it came out on, by short name: each has a page.</param>
/// <param name="Cover">Where its cover is, relative to the app's base: 404 there when nothing has one.</param>
/// <param name="Releases">Where and when it came out on the platform.</param>
/// <param name="Regions">Its regions, the catalogue's and the DATs' combined.</param>
/// <param name="Dumps">The verifiers' dumps of it, the ones your tiers want first; empty when no DAT lists it.</param>
/// <param name="DumpTitles">The DAT title each dump is of: what getting it asks for.</param>
/// <param name="Copies">Your files of it.</param>
/// <param name="GameId">Romdex's ID for the game, when Romdex keeps it.</param>
/// <param name="EditionId">Romdex's ID for it on the platform, when Romdex keeps it.</param>
/// <param name="Starred">You starred it: the game, or with each platform rated separately, it on this one.</param>
/// <param name="Rating">Your rating of it, 1 to 5, as Starred is; null when you haven't.</param>
/// <param name="Ignored">Someone said never to want it on this platform.</param>
/// <param name="Wished">It's on your wishlist on this platform.</param>
/// <param name="WishedRegion">The catalogue's region you wished for it in; null for any.</param>
/// <param name="Roms">
/// The game's ROMs on the platform, as its page lists them: a verifier's dump in each region it has one, the
/// catalogue's region where none has, and your copies that are neither; those you have first. Its updates and DLC are
/// in <paramref name="Dumps"/> alone.
/// </param>
/// <param name="Have">The platforms you have the game on, by short name.</param>
/// <param name="Verifiers">Whether a verifier is on: without one, whether a copy is verified isn't said.</param>
public sealed record CatalogueGamePage(string CatalogueId, string Name, string Kind, IReadOnlyList<string> OtherNames, string Platform, string PlatformName,
    IReadOnlyList<string> Platforms, string? Cover, IReadOnlyList<CatalogueGameRelease> Releases, IReadOnlyList<EditionRegion> Regions,
    IReadOnlyList<DumpInfo> Dumps, IReadOnlyDictionary<Guid, Guid> DumpTitles, IReadOnlyList<GameCopy> Copies, Guid? GameId = null, Guid? EditionId = null,
    bool Starred = false, int? Rating = null, bool Ignored = false, bool Wished = false, string? WishedRegion = null, IReadOnlyList<GameRom>? Roms = null,
    IReadOnlyList<string>? Have = null, bool Verifiers = true, IReadOnlyList<GameAddOn>? AddOns = null, GameParent? Parent = null);

/// <summary>The game an expansion or DLC with a page of its own is part of.</summary>
/// <param name="CatalogueId">The catalogue's ID for it: its page is at that ID on the same platform.</param>
public sealed record GameParent(string CatalogueId, string Name);

/// <summary>An update or DLC of a game on a platform, as a catalogue lists it, with your copies of it.</summary>
/// <param name="EditionId">Romdex's ID for it on the platform: what getting it asks for.</param>
/// <param name="Kind">What it is, such as <c>Update</c> or <c>Dlc</c>.</param>
/// <param name="Version">Its version, as its catalogue numbers it, such as <c>v786432</c> or <c>01.11</c>; null when it has none.</param>
/// <param name="Regions">The catalogue's regions it's for; empty for every region, or when no one says.</param>
/// <param name="Released">When it came out, as precisely as the catalogue knows.</param>
/// <param name="TitleId">The ID its platform gives it, such as a Switch title ID.</param>
/// <param name="Files">Its files, as its catalogue lists them, with their sizes and checksums.</param>
/// <param name="Copies">Your files of it.</param>
/// <param name="Dump">A verifier's dump of it, when a DAT lists one.</param>
/// <param name="Source">The catalogue it's from, such as <c>titledb</c>.</param>
/// <param name="PageId">
/// The core catalogue's ID for it, when it has an entry there, such as a big expansion: it has a page of its own, at that
/// ID on the same platform. Null for one that's a row on its game's page alone.
/// </param>
/// <param name="SourceId">
/// Its catalogue's ID for it, as <paramref name="Source"/> knows it: what gets one of a game Romdex doesn't keep yet, which
/// has no <paramref name="EditionId"/>.
/// </param>
/// <param name="Variants">
/// Each catalogue's entry it's made of, where it's several, as a DLC IGDB lists once and NoPayStation once for each
/// region: what Get asks you to choose between. Null for one entry.
/// </param>
public sealed record GameAddOn(Guid EditionId, string Name, string Kind, string? Version, IReadOnlyList<string> Regions, string? Released, string? TitleId,
    IReadOnlyList<AddOnFile> Files, IReadOnlyList<GameCopy> Copies, DumpInfo? Dump = null, string? Source = null, string? PageId = null, string? SourceId = null,
    IReadOnlyList<AddOnVariant>? Variants = null);

/// <summary>One catalogue's entry for an add-on another catalogue lists too, such as one region's copy of a DLC.</summary>
/// <param name="EditionId">Romdex's ID for it; <see cref="Guid.Empty"/> for one of a game Romdex doesn't keep.</param>
/// <param name="Regions">The regions it's for; empty for every region, or when no one says.</param>
/// <param name="Source">The catalogue that lists it, such as <c>psn</c>.</param>
/// <param name="SourceId">That catalogue's ID for it.</param>
/// <param name="Size">Its files' size, where the catalogue says.</param>
/// <param name="Owned">You have it.</param>
public sealed record AddOnVariant(Guid EditionId, IReadOnlyList<string> Regions, string? Source, string? SourceId, long? Size, bool Owned);

/// <summary>A file of an update or DLC, as its catalogue lists it.</summary>
/// <param name="Hashes">Its checksums by algorithm, such as <c>sha1</c>, lowercased hex.</param>
public sealed record AddOnFile(string Name, long? Size, IReadOnlyDictionary<string, string>? Hashes);

/// <summary>One ROM of a game on a platform, as its page lists it.</summary>
/// <param name="Name">
/// What it's called: the verifier's name for its dump, such as <c>Tetris (USA) (Rev 1)</c>; for a region no verifier
/// has a dump of, the game's name and the region, such as <c>Tetris (Korea)</c>; for one of your copies that's neither,
/// its file's name.
/// </param>
/// <param name="Regions">The catalogue's regions it's of, such as <c>north-america</c>; empty when no one knows.</param>
/// <param name="DatRegions">Its regions as DATs name them, such as <c>USA</c>: what getting it asks for.</param>
/// <param name="Released">When it came out in those regions, as the catalogue says; null when it doesn't.</param>
/// <param name="Dump">The verifier's dump it is; null when no verifier lists it.</param>
/// <param name="Copies">Your files of it.</param>
/// <param name="Owned">You have it.</param>
/// <param name="Kind">What it is: a verifier's dump, a region no dump is of, or a copy of yours that's neither.</param>
/// <param name="Earlier">
/// Shown only when asked for: an earlier revision of a dump listed, or a demo, beta, prototype or other version beside
/// the game itself. Never one you have.
/// </param>
public sealed record GameRom(string Name, IReadOnlyList<string> Regions, IReadOnlyList<string> DatRegions, string? Released, DumpInfo? Dump, IReadOnlyList<GameCopy> Copies, bool Owned,
    bool Earlier, GameRomKind Kind = GameRomKind.Dump);

/// <summary>What one of a game's ROMs on its page is.</summary>
public enum GameRomKind
{
    /// <summary>A verifier's dump.</summary>
    Dump,

    /// <summary>A region the catalogue says it came out in that no dump is of: getting it searches by the game's name.</summary>
    Region,

    /// <summary>A copy of yours that's neither, such as a translation.</summary>
    Copy,
}

/// <summary>Your star and rating on a game on a platform, as you see them.</summary>
/// <param name="Rating">1 to 5; null when you haven't rated it.</param>
public sealed record EditionMark(bool Starred, int? Rating);

/// <summary>How you star and rate games.</summary>
/// <param name="PerPlatform">Each platform's edition of a game separately, rather than the game for all of them.</param>
public sealed record MarkSettings(bool PerPlatform);

/// <summary>One of your files of a game.</summary>
/// <param name="Regions">The catalogue's regions it's from; empty when no one knows.</param>
/// <param name="DatRegions">The DATs' finer regions it's from, such as <c>France</c>.</param>
/// <param name="Method">How it was linked: <c>Name</c>, <c>Dat</c>, <c>Retriever</c> or <c>Person</c>.</param>
/// <param name="Check">What its hashes say: <c>Confirmed</c>, <c>Contradicted</c> or <c>Unchecked</c>.</param>
/// <param name="CheckedAs">For a contradicted link, what the hashes say it is.</param>
/// <param name="VerifiedBy">Who vouched for its hashes, no verifier knowing them; null when no one did.</param>
public sealed record GameCopy(Guid FileId, string Path, IReadOnlyList<string> Regions, IReadOnlyList<string> DatRegions, string Method, string Check, string? CheckedAs,
    string? VerifiedBy = null);

/// <summary>A game coming out on one platform, in one region.</summary>
/// <param name="PlatformId">The catalogue's ID for the platform.</param>
/// <param name="Region">Where, such as <c>europe</c>; null when the catalogue doesn't say.</param>
/// <param name="Date">When, as <c>yyyy-MM-dd</c>, <c>yyyy-MM</c> or <c>yyyy</c>; null when it doesn't know.</param>
/// <param name="Status">Whether it came out, such as <c>Released</c> or <c>Cancelled</c>.</param>
/// <param name="Platform">Romdex's short name for the platform, such as <c>PS2</c>; null when it isn't one of Romdex's.</param>
/// <param name="Source">The catalogue that lists it, such as <c>igdb</c>, where the answer says.</param>
public sealed record CatalogueGameRelease(string PlatformId, string? Region, string? Date, string Status, string? Platform = null, string? Source = null);

/// <summary>How much of the library is linked to the catalogue's games, and what the verifiers say of the links.</summary>
/// <param name="Plugin">The catalogue plugin in use; null when none is on, and nothing is linked.</param>
/// <param name="Files">Files that could be linked: read, not hidden, and not a BIOS.</param>
/// <param name="Linked">Of those, how many are linked to a game.</param>
/// <param name="Unknown">How many aren't, not counting those deferred: in Review, with suggestions where there are some.</param>
/// <param name="Confirmed">Links a DAT, or a metadata plugin, confirms by the file's hashes.</param>
/// <param name="Contradicted">Links the hashes say are wrong, not counting those deferred: in Review.</param>
/// <param name="Unchecked">Links nothing knows the hashes of, such as a hack's or a translation's. Still owned.</param>
public sealed record LibraryGamesSummary(string? Plugin, int Files, int Linked, int Unknown, int Confirmed, int Contradicted, int Unchecked);

/// <summary>The game a library file is linked to.</summary>
/// <param name="GameId">Romdex's ID for the game.</param>
/// <param name="CatalogueId">The catalogue's ID for it, such as IGDB's.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Method">How it was linked: <c>Name</c>, <c>Dat</c> (only its DAT could say), <c>Retriever</c> or <c>Person</c>.</param>
/// <param name="Check">What the file's hashes say: <c>Confirmed</c>, <c>Contradicted</c> or <c>Unchecked</c>.</param>
/// <param name="CheckedAs">For a contradicted link, what the hashes say it is, such as a DAT's dump name.</param>
/// <param name="EditionId">Romdex's ID for the game on the platform: what its dumps and releases are listed by.</param>
/// <param name="Regions">The catalogue's regions it's from, such as <c>europe</c>; empty when no one knows.</param>
/// <param name="DatRegions">The DATs' finer regions it's from, such as <c>France</c>; empty when nothing said.</param>
/// <param name="VerifiedBy">Who vouched for its hashes as the game's, no verifier knowing them; null when no one did.</param>
public sealed record LinkedGame(Guid GameId, string CatalogueId, string Name, string Platform, string Method, string Check, string? CheckedAs, Guid EditionId,
    IReadOnlyList<string> Regions, IReadOnlyList<string> DatRegions, string? VerifiedBy = null);

/// <summary>The game a file most likely is, by its name.</summary>
/// <param name="CatalogueId">The catalogue's ID for it.</param>
/// <param name="Exact">Named as the file is, or that's one of its other names.</param>
/// <param name="Regions">Where it came out on the file's platform, such as <c>japan</c>.</param>
/// <param name="Confidence">
/// How sure Romdex is, from 0 to 1: how near the file's name is to the game's, whether it came out on the file's
/// platform, and whether in a region the file's name has.
/// </param>
/// <param name="Cover">Where its cover is, relative to the app's base: 404 there when the catalogue has none.</param>
public sealed record GameSuggestion(string CatalogueId, string Name, bool Exact, IReadOnlyList<string> Regions, double Confidence, string? Cover);

/// <summary>A library file Review lists for its game: one with no game, or one its hashes say is another.</summary>
/// <param name="Platform">Its platform's short name, by its DAT, the files around it or its folders; null when nothing says.</param>
/// <param name="Name">The name it was searched for by.</param>
/// <param name="Linked">The game it's linked to, for a contradicted link.</param>
/// <param name="Suggestion">
/// The game it most likely is: for a contradicted link, the one its hashes say; else the one its name found most like
/// it. Null when there's none.
/// </param>
/// <param name="Regions">
/// The regions it's likely of, such as <c>Europe</c> or <c>France</c>, as the DATs write them: its hashes' dump's, for a
/// contradicted link; else its name's tags. Empty when none.
/// </param>
/// <param name="Reason">Why it wasn't matched, or why its match is in doubt, in a sentence.</param>
public sealed record GameReviewFile(Guid FileId, string Path, string? Platform, string Name, LinkedGame? Linked, GameSuggestion? Suggestion,
    IReadOnlyList<string> Regions, string? Reason = null);

/// <summary>A page of files Review lists for their game.</summary>
public sealed record GameReviewPage(IReadOnlyList<GameReviewFile> Items, int Total);

/// <summary>Links a library file to a game on a platform, as someone said: Romdex never changes it.</summary>
/// <param name="CatalogueId">The catalogue's ID for the game, such as IGDB's.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Region">
/// The regions it's from, comma-separated: the catalogue's, such as <c>europe</c>, or a DAT's, such as <c>France</c>.
/// Null when you don't know: it's still yours.
/// </param>
public sealed record LinkFileRequest(string CatalogueId, string Platform, string? Region = null);

/// <summary>
/// A game on one platform, as the verifiers and the catalogue know it: the DATs' dumps of it, each with its own regions
/// and whether you have it (a verified copy), and the catalogue's releases, coarser, for where no DAT has it.
/// </summary>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="Dumps">The DATs' dumps of it, the ones your tiers want first; empty when no DAT has it.</param>
/// <param name="Releases">Where and when the catalogue says it came out on the platform.</param>
/// <param name="Regions">
/// Its regions, the catalogue's and the DATs' combined: what getting it offers. Each DAT region is under the catalogue
/// region it's part of; a catalogue region no DAT has is still there.
/// </param>
/// <param name="Name">The game's name, as the catalogue has it.</param>
/// <param name="Cover">Where its cover is, relative to the app's base: 404 there when nothing has one.</param>
public sealed record EditionDumpList(Guid EditionId, Guid GameId, string Platform, IReadOnlyList<DumpInfo> Dumps, IReadOnlyList<CatalogueGameRelease> Releases,
    IReadOnlyList<EditionRegion> Regions, string Name = "", string? Cover = null);

/// <summary>One of a game's regions on a platform.</summary>
/// <param name="Region">The catalogue's, such as <c>europe</c>.</param>
/// <param name="DatRegions">The DATs' finer regions under it, such as <c>France</c>, that have dumps of it.</param>
/// <param name="InCatalogue">Whether the catalogue says it came out there; false when only a DAT has it.</param>
public sealed record EditionRegion(string Region, IReadOnlyList<string> DatRegions, bool InCatalogue);

/// <summary>
/// Moving what was kept by DAT title, such as wishlists, stars and region preferences, onto the catalogue's games: done
/// once, after the library is first identified with a catalogue plugin on.
/// </summary>
/// <param name="DoneAt">When it was done.</param>
/// <param name="Notes">What the owner should know: what couldn't be moved, and where two things became one.</param>
public sealed record CatalogueMigrationSummary(DateTime DoneAt, IReadOnlyList<string> Notes);
