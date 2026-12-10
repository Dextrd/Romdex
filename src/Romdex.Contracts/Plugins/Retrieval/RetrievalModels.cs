using System.Text.Json;
using System.Text.Json.Serialization;

namespace Romdex.Contracts.Plugins.Retrieval;

// The retrieval contract (version 1.2) as DTOs. Retriever plugins run in their own containers and answer over HTTP, as
// Melodex's retrieval plugins do; settings travel with every call, so a container keeps no setup of its own. A plugin
// finds dumps for a game the core asks about, or hands over what arrived by itself, such as an inbox folder's files.
// Either way the core works out what the files are by hash, and files nothing it can't verify. Romdex ships no plugin
// that fetches commercial games.
//
//   GET    /v1/manifest             the plugin's PluginManifest, with type retrieval
//   POST   /v1/health               HealthRequest → HealthReport
//   POST   /v1/checks/{id}          HealthRequest → CheckResult, for each check the manifest offers
//   POST   /v1/search               SearchRequest → SearchResponse, with the search capability
//   POST   /v1/list                 ListRequest → ListResponse, with the list capability
//   POST   /v1/fetch                FetchRequest → FetchStatus; returns once accepted
//   GET    /v1/fetch/{jobId}        → FetchStatus
//   DELETE /v1/fetch/{jobId}        with the cancel capability
//
// Search and list both answer with candidates, and either kind is staged the same way, through /v1/fetch: a listed one
// has no target. The core stages a listed candidate once, by its ID, so one that's kept in place and listed again
// should get a new ID only when it changes.
//
// 1.1 adds, without changing anything 1.0 sends: the game and platform a target is for, as the catalogue of games
// names them, its releases, the formats the platform takes and whether only verified dumps will do; and a candidate's
// region and formats. Retrievers search by the game's name; a target's Dumps may be empty when no verifier lists the
// game, and such a target goes only to plugins that search by name.
//
// 1.2 adds a target's add-on: when it's a game's update or DLC rather than the game, what it is, with its version and
// title IDs. Its Title is then the update's or DLC's name, which for an update is the game's, so a plugin that knows
// nothing of add-ons offers the game: the core passes over an offer whose name doesn't say the add-on's title ID, and
// for an update its version.

/// <summary>Body of <c>POST /v1/health</c> and <c>POST /v1/checks/{id}</c>.</summary>
/// <param name="Settings">The instance's settings.</param>
public sealed record HealthRequest(JsonElement Settings);

/// <summary>What a check found.</summary>
public sealed record CheckResult(bool Passed, string Message);

/// <summary>
/// The game the core wants a copy of: by its name on a platform (1.1), and with every dump the verifiers' DATs list for
/// it, most wanted first, for plugins that fetch by checksum.
/// </summary>
/// <param name="System">The system, as a DAT names it, such as <c>Nintendo - Game Boy</c>.</param>
/// <param name="Title">The game's name without regions or versions.</param>
/// <param name="Dumps">
/// Its dumps, the one the user prefers first. Any of them will do unless <paramref name="DumpName"/> says otherwise.
/// Empty when no verifier lists the game: search by its name.
/// </param>
/// <param name="DumpName">The one dump wanted, when the user picked one.</param>
/// <param name="Game">The game, as the catalogue of games has it (1.1).</param>
/// <param name="Platform">The platform wanted (1.1).</param>
/// <param name="Releases">The regions it came out in, the most wanted first, as DATs name regions, such as <c>USA</c> (1.1).</param>
/// <param name="Formats">What the platform takes, the most wanted first, such as <c>iso</c> or <c>pkg+rap</c> (1.1).</param>
/// <param name="VerifiedOnly">Only a copy a verifier vouches for will do: offer only those whose checksums match <paramref name="Dumps"/> (1.1).</param>
/// <param name="AddOn">What part of a game it is, when it's an update or DLC rather than the game itself (1.2).</param>
public sealed record RetrievalTarget(
    string System,
    string Title,
    IReadOnlyList<TargetDump> Dumps,
    string? DumpName = null,
    TargetGame? Game = null,
    TargetPlatform? Platform = null,
    IReadOnlyList<TargetRelease>? Releases = null,
    IReadOnlyList<string>? Formats = null,
    bool VerifiedOnly = false,
    TargetAddOn? AddOn = null);

/// <summary>A game's update or DLC, as a target (1.2).</summary>
/// <param name="Kind">What it is: <c>Update</c>, <c>Dlc</c>, <c>Expansion</c> and the like.</param>
/// <param name="Game">The name of the game it's part of.</param>
/// <param name="Version">An update's version, as its catalogue numbers it, such as <c>v786432</c> or <c>01.11</c>.</param>
/// <param name="TitleIds">The IDs its platform gives it, such as a Switch title ID or a PlayStation content ID; an offer's name has one.</param>
/// <param name="Files">Its files as its catalogue lists them, with what checksums it gives.</param>
public sealed record TargetAddOn(string Kind, string Game, string? Version, IReadOnlyList<string> TitleIds, IReadOnlyList<TargetFile> Files);

/// <summary>A game as the catalogue of games has it.</summary>
/// <param name="Name">Its name, such as <c>Kingdom Hearts</c>.</param>
/// <param name="OtherNames">What else it's called, such as its Japanese title, which DATs and sources often go by.</param>
/// <param name="Ids">Its IDs, by scheme, such as <c>igdb</c>.</param>
public sealed record TargetGame(string Name, IReadOnlyList<string> OtherNames, IReadOnlyDictionary<string, string> Ids);

/// <summary>A platform.</summary>
/// <param name="Short">Its short name, such as <c>PS2</c>.</param>
/// <param name="Name">Its name, such as <c>PlayStation 2</c>.</param>
public sealed record TargetPlatform(string Short, string Name);

/// <summary>A region the game came out in.</summary>
/// <param name="Region">As DATs name regions, such as <c>USA</c>, <c>Europe</c> or <c>World</c>.</param>
/// <param name="Date">When, as <c>yyyy-MM-dd</c>, if known.</param>
public sealed record TargetRelease(string Region, string? Date = null);

/// <summary>One dump of a target, as the DAT lists it.</summary>
/// <param name="Name">Its full name, with regions and versions, such as <c>Game (USA) (Rev 1)</c>.</param>
/// <param name="Regions">Its regions.</param>
/// <param name="Serial">The serial on its box or disc, if the DAT has it.</param>
/// <param name="Files">Its files, which the fetched files must match.</param>
public sealed record TargetDump(string Name, IReadOnlyList<string> Regions, string? Serial, IReadOnlyList<TargetFile> Files);

/// <summary>One file of a dump, with the checksums the DAT gives.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="Crc32">CRC32, as lowercase hex.</param>
/// <param name="Md5">MD5, as lowercase hex.</param>
/// <param name="Sha1">SHA-1, as lowercase hex.</param>
public sealed record TargetFile(string Name, long Size, string? Crc32, string? Md5, string? Sha1);

/// <summary>Body of <c>POST /v1/search</c>.</summary>
/// <param name="Settings">The instance's settings.</param>
/// <param name="Target">What to find.</param>
/// <param name="Limit">The most candidates to return.</param>
public sealed record SearchRequest(JsonElement Settings, RetrievalTarget Target, int Limit = 10);

/// <summary>Answer to <c>POST /v1/search</c>.</summary>
/// <param name="Candidates">What the plugin could fetch, best first.</param>
public sealed record SearchResponse(IReadOnlyList<Candidate> Candidates);

/// <summary>Something a plugin could fetch for a target.</summary>
/// <param name="CandidateId">
/// Opaque to the core and passed back unchanged to <c>POST /v1/fetch</c>. It carries everything the plugin needs to
/// fetch, because plugins keep nothing between calls.
/// </param>
/// <param name="Name">What the source calls it.</param>
/// <param name="Source">Where it's from, for people, shown on the Activity page.</param>
/// <param name="DumpName">The target's dump the plugin thinks it is, if it can tell.</param>
/// <param name="Url">A link to it at its source, if it has one.</param>
/// <param name="Format">How it comes, such as <c>zip</c>, <c>7z</c>, <c>chd</c> or <c>rvz</c>.</param>
/// <param name="Size">Its size in bytes, if known.</param>
/// <param name="Verified">Whether the source gives checksums that match the target's, so it's known to be a good dump.</param>
/// <param name="Score">The plugin's confidence from 0 to 1 that it's the target.</param>
/// <param name="Notes">
/// Anything that helps someone reviewing it, such as a dumper's log or a ripper's own hash report, as plain text.
/// </param>
/// <param name="Region">The region the plugin thinks it's from, as DATs name regions, such as <c>Europe</c> (1.1); else the core reads it from the name.</param>
/// <param name="Formats">What it holds, of the target's formats, such as <c>pkg+rap</c> (1.1).</param>
public sealed record Candidate(
    string CandidateId,
    string Name,
    string Source,
    string? DumpName = null,
    string? Url = null,
    string? Format = null,
    long? Size = null,
    bool? Verified = null,
    double? Score = null,
    string? Notes = null,
    string? Region = null,
    IReadOnlyList<string>? Formats = null);

/// <summary>Body of <c>POST /v1/list</c>.</summary>
/// <param name="Settings">The instance's settings.</param>
public sealed record ListRequest(JsonElement Settings);

/// <summary>Answer to <c>POST /v1/list</c>.</summary>
/// <param name="Candidates">
/// What's arrived and not yet staged, oldest first. A candidate's ID must stay the same while it's listed, so the
/// core doesn't stage it twice; one that changes, such as a file still being copied in, is best left off until it's
/// settled.
/// </param>
public sealed record ListResponse(IReadOnlyList<Candidate> Candidates);

/// <summary>Body of <c>POST /v1/fetch</c>.</summary>
/// <param name="Settings">The instance's settings.</param>
/// <param name="JobId">The core's ID for the job, for <c>GET</c> and <c>DELETE /v1/fetch/{jobId}</c>.</param>
/// <param name="Target">What the candidate was chosen for; null for one from <c>/v1/list</c>.</param>
/// <param name="Candidate">The candidate chosen, as search or list returned it.</param>
/// <param name="StagingDirectory">
/// The folder to write into, relative to the staging volume. The core makes it; the plugin writes only inside it.
/// </param>
public sealed record FetchRequest(JsonElement Settings, string JobId, RetrievalTarget? Target, Candidate Candidate, string StagingDirectory);

/// <summary>Where a fetch is.</summary>
public enum FetchState
{
    /// <summary>Accepted, not started.</summary>
    Queued,

    /// <summary>Downloading or unpacking.</summary>
    Running,

    /// <summary>Every file is in the staging folder.</summary>
    Completed,

    /// <summary>Gave up; see <see cref="FetchStatus.Error"/>.</summary>
    Failed,

    /// <summary>The core cancelled it.</summary>
    Cancelled,
}

/// <summary>Answer to <c>POST /v1/fetch</c> and <c>GET /v1/fetch/{jobId}</c>.</summary>
/// <param name="JobId">The core's ID for the job.</param>
/// <param name="State">Where it is.</param>
/// <param name="Progress">From 0 to 1, if known.</param>
/// <param name="Files">The files written, once it's <see cref="FetchState.Completed"/>.</param>
/// <param name="Error">Why it failed.</param>
public sealed record FetchStatus(string JobId, FetchState State, double? Progress = null, IReadOnlyList<FetchedFile>? Files = null, string? Error = null);

/// <summary>A file a plugin wrote to staging. The core hashes it; nothing the plugin says about it is trusted.</summary>
/// <param name="Path">Its path, relative to the request's staging folder.</param>
/// <param name="Size">Its size in bytes.</param>
public sealed record FetchedFile(string Path, long Size);

/// <summary>Capabilities a retriever can declare in its manifest.</summary>
public static class RetrievalCapabilities
{
    /// <summary>Searches for a game and fetches what it finds: <c>/v1/search</c> and <c>/v1/fetch</c>.</summary>
    public const string Search = "search";

    /// <summary>Hands over what arrived by itself, such as an inbox folder's files: <c>/v1/list</c> and <c>/v1/fetch</c>.</summary>
    public const string List = "list";

    /// <summary>Can stop a fetch: <c>DELETE /v1/fetch/{jobId}</c>.</summary>
    public const string Cancel = "cancel";
}

/// <summary>An error from a retriever, as JSON with a 4xx or 5xx status.</summary>
/// <param name="Error">What went wrong, for people.</param>
/// <param name="Code">A stable code for programs, if there is one.</param>
public sealed record RetrievalError(string Error, string? Code = null);

/// <summary>Serializer options matching the retrievers' wire format.</summary>
public static class RetrievalJson
{
    /// <summary>Serializer options matching the wire format.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
