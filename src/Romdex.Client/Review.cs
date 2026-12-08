namespace Romdex.Client;

// Review: what the DATs don't explain, sorted by what can be done about it. Hashes decide what a file is, so nothing
// here is a guess at a match: it's the exceptions, and what someone decided about them.

/// <summary>Why someone linked a file to the catalogue themselves.</summary>
public enum ManualMatchReason
{
    /// <summary>It matched nothing, and someone searched for what it is.</summary>
    Searched,

    /// <summary>It's named as a dump is but its hashes differ, and someone said to treat it as that dump all the same.</summary>
    Approved,

    /// <summary>It matched a dump until a new DAT changed that dump's hashes, and someone kept it as it was.</summary>
    KeptOutdated,
}

/// <summary>Why a file couldn't be read, which says what can be done about it.</summary>
public enum ReadFailure
{
    /// <summary>It's damaged, or isn't what its extension says: only another copy helps.</summary>
    Damaged,

    /// <summary>
    /// Reading it needs a tool that isn't there, such as chdman, or the igir worker that has it. The file may well be
    /// fine: it's read again once the tool is.
    /// </summary>
    NoTool,

    /// <summary>Romdex isn't allowed to read it, or the disk failed reading it.</summary>
    Inaccessible,
}

/// <summary>Why an arrival waits for someone, which says where it waits under Review.</summary>
public enum HoldReason
{
    /// <summary>It matches nothing in the catalogue: under Matching.</summary>
    Unmatched,

    /// <summary>It holds part of a dump, but not all of it: under Incomplete.</summary>
    Incomplete,

    /// <summary>None of its files could be read: under Corrupted.</summary>
    Unreadable,

    /// <summary>It was fetched for one game and is another: under Couldn't fetch.</summary>
    NotAskedFor,

    /// <summary>Another dump of a game in the library, held before systems stopped holding them: under Couldn't fetch.</summary>
    Alternative,

    /// <summary>No verifier vouches for it, and its platform takes only verified copies: under Couldn't fetch.</summary>
    Unverified,

    /// <summary>It's named as the game asked for, but isn't in a format its platform takes: under Couldn't fetch.</summary>
    WrongFormat,
}

/// <summary>How much waits under each of Review's tabs. Answer to <c>GET /review</c>.</summary>
/// <param name="Matching">Files with no game, or whose hashes say they are another, and arrivals nothing knows.</param>
/// <param name="Unverified">Files linked to a game whose hashes no verifier knows, and no one has vouched for.</param>
/// <param name="Corrupted">Files, and arrivals, that couldn't be read, other than for want of a tool.</param>
/// <param name="Incomplete">Dumps, and arrivals, missing some of their files: under Corrupted, with those that couldn't be read.</param>
/// <param name="CouldntFetch">Arrivals that aren't what was asked for, and fetches that failed.</param>
/// <param name="Deferred">Files someone put off deciding about.</param>
/// <param name="Hidden">Files someone hid.</param>
/// <param name="NoTool">Files that can't be read until a tool is there, such as chdman; null when there are none.</param>
/// <param name="Verifiers">Whether a verifier is on: without one, nothing is unverified, and Review has no Unverified tab.</param>
public sealed record ReviewSummary(
    int Matching,
    int Unverified,
    int Corrupted,
    int Incomplete,
    int CouldntFetch,
    int Deferred,
    int Hidden,
    ToolNotice? NoTool,
    bool Verifiers = true);

/// <summary>Files that wait for a tool, said once rather than file by file.</summary>
/// <param name="Message">Why, as the reader said it for one of them.</param>
public sealed record ToolNotice(int Files, string Message);

/// <summary>A library file, or a file inside one, under Review.</summary>
/// <param name="Entry">The file inside an archive or CHD; null for the file itself, and for one that couldn't be read.</param>
/// <param name="LooksLike">For a file that couldn't be read, the dump its name suggests, to fetch again. Null when no dump has its name.</param>
/// <param name="Was">Unused: always null.</param>
/// <param name="Error">Why it couldn't be read, when it couldn't.</param>
public sealed record ReviewFile(
    Guid FileId,
    string Path,
    string? Entry,
    long Size,
    string? Crc32,
    string? Sha1,
    DateTime ModifiedAt,
    DumpRef? LooksLike,
    PastMatchInfo? Was,
    string? Error,
    ReadFailure? Failure,
    DateTime? DeferredAt,
    DateTime? HiddenAt);

/// <summary>A DAT match a file had before a new DAT changed it.</summary>
/// <param name="System">The DAT's system.</param>
/// <param name="DatVersion">The version of the DAT it last matched in.</param>
/// <param name="Now">The dump of that name in the DAT now, when it's still there: with new hashes, to fetch or keep the file as.</param>
public sealed record PastMatchInfo(string System, string Dump, string File, string DatVersion, DateTime LastMatchedAt, DumpRef? Now);

/// <summary>A page of files under one of Review's tabs, with the arrivals that wait there too.</summary>
/// <param name="Total">Files under the tab, not counting arrivals.</param>
public sealed record ReviewFilePage(IReadOnlyList<ReviewFile> Items, int Total, IReadOnlyList<DownloadInfo> Arrivals);

/// <summary>A dump the library has part of.</summary>
/// <param name="EditionId">The game on a platform it's a dump of, to get it whole by; null when no game is linked to it.</param>
/// <param name="Game">That game's name, or the dump's own name when no game is linked to it.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>, or the DAT's name for one Romdex doesn't know.</param>
/// <param name="Missing">Its files the library doesn't have, by the DAT's names.</param>
/// <param name="Have">Where the library has the rest.</param>
public sealed record ReviewDump(DumpRef Dump, Guid? EditionId, string Game, string Platform, IReadOnlyList<string> Missing, IReadOnlyList<LibraryPlace> Have);

/// <summary>A page of incomplete dumps, with the incomplete arrivals.</summary>
public sealed record ReviewDumpPage(IReadOnlyList<ReviewDump> Items, int Total, IReadOnlyList<DownloadInfo> Arrivals);

/// <summary>
/// A file linked to a game whose hashes no verifier knows: a hack, a translation, a bad or trimmed copy, or one a new DAT
/// no longer lists. It can be replaced by a verified copy, or vouched for as it is.
/// </summary>
/// <param name="Game">The game it's linked to, in the regions the link has.</param>
/// <param name="Cover">Where the game's cover is, relative to the app's base: 404 there when there's none.</param>
/// <param name="Was">The DAT match it had, when a new DAT no longer has its hashes; null when no DAT ever had.</param>
/// <param name="Replacement">A verifier's dump of the game in its regions, to fetch in its place; null when there's none.</param>
public sealed record UnverifiedFile(Guid FileId, string Path, long Size, LinkedGame Game, string? Cover, PastMatchInfo? Was, DumpRef? Replacement);

/// <summary>A copy someone vouched for: its hashes count as the game's, in those regions, as a verifier's would.</summary>
/// <param name="Sha1">Its largest content's SHA-1: what it's kept by.</param>
/// <param name="Paths">The library files with these hashes now; empty when none are left.</param>
/// <param name="Game">The game's name.</param>
/// <param name="Platform">The platform's short name, such as <c>PS2</c>.</param>
/// <param name="EditionId">The game on the platform.</param>
/// <param name="Regions">The DATs' regions, such as <c>France</c>, else the catalogue's, such as <c>europe</c>; empty when no one knows.</param>
/// <param name="VerifiedBy">Who vouched for it: a user's name.</param>
public sealed record VerifiedCopyInfo(string Sha1, IReadOnlyList<string> Paths, string Game, string Platform, Guid EditionId, IReadOnlyList<string> Regions,
    string VerifiedBy, DateTime VerifiedAt);

/// <summary>A page of Unverified, with every copy someone vouched for, to undo. Answer to <c>GET /review/unverified</c>.</summary>
/// <param name="Total">Unverified files, not counting those vouched for.</param>
public sealed record UnverifiedPage(IReadOnlyList<UnverifiedFile> Items, int Total, IReadOnlyList<VerifiedCopyInfo> Verified);
