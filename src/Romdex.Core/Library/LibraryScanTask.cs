using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Library;

/// <summary>
/// Reads and hashes what's new or changed in the library, checks it all against the verifiers' DATs, then matches the
/// files' games in the catalogue: one task, as Melodex's scan is. Asked to, it matches files no game was found for, or
/// every file, again too.
/// </summary>
public sealed class LibraryScanTask(LibraryScanner scanner, LibraryMatcher matcher, LibraryIdentifier identifier, CatalogueMigration migration,
    RomdexDbContext db, TaskQueue queue, ReviewService review, TaskFeed feed) : ITaskHandler
{
    public const string TaskKind = "library-scan";

    public string Kind => TaskKind;

    /// <summary>The task's payload: null for a plain scan, so asking twice queues one.</summary>
    public static string? Payload(Rematch rematch) => rematch == Rematch.None ? null : JsonSerializer.Serialize(rematch, RomdexJson.Options);

    public static Rematch RematchOf(string? payload) => payload is null ? Rematch.None : JsonSerializer.Deserialize<Rematch>(payload, RomdexJson.Options);

    public string Title(string? payload) => RematchOf(payload) switch
    {
        Rematch.Unmatched => "Library scan · matching unmatched files again",
        Rematch.All => "Library scan · matching everything again",
        _ => "Library scan",
    };

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        var rematch = RematchOf(task.PayloadJson);
        var rows = feed.Start(task);
        progress.Report("Reading files");
        var scan = await scanner.ScanAsync(progress, ct, rows);
        progress.Report("Checking files against the verifiers");
        await matcher.MatchAsync(ct);
        if (scan.Hashed > 0 || scan.Removed > 0)
            await db.OptimiseAsync(ct);

        // Then which game each file is, by its name, with the catalogue; and the links checked again by the new matches.
        LibraryIdentifier.Result? games = null;
        if (await db.PluginInstances.AnyAsync(p => p.Type == Contracts.Plugins.PluginType.Catalogue && p.Enabled, ct))
        {
            progress.Report("Matching games");
            games = await identifier.IdentifyAsync(new Progress<string>(m => progress.Report($"Matching games: {m}")), ct,
                retry: rematch != Rematch.None, everything: rematch == Rematch.All);
        }
        await SayMatchedAsync(rows, scan.Read, ct);

        var notes = new List<string>();
        if (scan.Removed > 0)
            notes.Add($"{Count(scan.Removed, "file")} gone");
        if (scan.Unreadable > 0)
            notes.Add($"{Count(scan.Unreadable, "file")} couldn't be read");
        if (games is { Linked: > 0 } linked)
            notes.Add($"{Count(linked.Linked, "file")} matched to {(linked.Linked == 1 ? "its game" : "their games")}");
        if (games?.Error is { } error)
            notes.Add($"matching games stopped: {error}");
        // What's left to review, as Melodex's scan says, for its notification to go there.
        var waiting = await review.SummarizeAsync(ct);
        var toReview = waiting.Matching + waiting.Unverified + waiting.Corrupted + waiting.Incomplete + waiting.CouldntFetch;
        if (toReview > 0)
            notes.Add($"{toReview:N0} to review");
        if (scan.Hashed > 0)
            await ArtLookupTask.QueueIfUsefulAsync(db, queue, ct);
        if (games is { Error: null })
            await LibraryIdentifyTask.FollowAsync(migration, queue, ct);
        progress.Report($"{Count(scan.Files, "file")}: {scan.Hashed:N0} hashed ({LibraryScanner.Size(scan.HashedBytes)})" + string.Concat(notes.Select(n => "; " + n)));
        // Files the catalogue wasn't asked about are left as they were: said as a failure, so it isn't missed.
        if (games?.Error is { } stopped)
            throw new MatchingStoppedException(stopped);
    }

    // Each file read this time, once matched: the game it is, with its cover, by its match or by its DAT dump's game, or
    // that it waits under Review for one, by the dump the DATs say it is where they know it. Melodex's scan list says the song a file matched the same way, with
    // its album's cover.
    private async Task SayMatchedAsync(TaskRows rows, IReadOnlyList<string> read, CancellationToken ct)
    {
        foreach (var chunk in read.Chunk(500))
        {
            var paths = await db.LibraryFiles.AsNoTracking().Where(f => chunk.Contains(f.Path) && f.Error == null && f.HiddenAt == null).Select(f => f.Path).ToListAsync(ct);
            var games = (await db.LibraryContents.AsNoTracking().Where(c => chunk.Contains(c.File!.Path))
                    .Join(db.CopyLinks, c => c.Sha1, l => l.Sha1, (c, l) => new { c.File!.Path, l.EditionId, l.Edition!.Game!.Name, Platform = l.Edition.Platform!.Key })
                    .ToListAsync(ct))
                .ToLookup(g => g.Path, StringComparer.Ordinal);
            var dumps = (await db.LibraryMatches.AsNoTracking().Where(m => chunk.Contains(m.Content!.File!.Path))
                    .Select(m => new
                    {
                        m.Content!.File!.Path, m.DumpFile!.Dump!.Name,
                        EditionId = db.DatLinks.Where(l => l.TitleId == m.DumpFile.Dump.TitleId).Select(l => (Guid?)l.EditionId).FirstOrDefault(),
                    }).ToListAsync(ct))
                .ToLookup(m => m.Path, StringComparer.Ordinal);
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                var folder = Path.GetDirectoryName(path)?.Replace('\\', '/') is { Length: > 0 } f ? f : null;
                var shown = folder is null ? name : $"{folder}/{name}";
                if (games[path].FirstOrDefault() is { } game)
                    rows.Put(path, TaskRowState.Done, $"{game.Name} · {game.Platform}", shown, null, $"editions/{game.EditionId}", Api.LibraryEndpoints.EditionCoverPath(game.EditionId));
                // A dump whose DAT title is a game's is that game, as matching would say.
                else if (dumps[path].FirstOrDefault(d => d.EditionId is not null) is { EditionId: { } edition } dump)
                    rows.Put(path, TaskRowState.Done, dump.Name, shown, null, $"editions/{edition}", Api.LibraryEndpoints.EditionCoverPath(edition));
                else
                    rows.Put(path, TaskRowState.Review, dumps[path].Select(d => d.Name).Distinct().FirstOrDefault() ?? name, shown, "No game found", "review", null);
            }
        }
    }

    private static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n:N0} {one}s";
}
