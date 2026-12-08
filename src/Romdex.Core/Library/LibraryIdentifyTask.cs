using Romdex.Core.Data;
using Romdex.Core.Tasks;

namespace Romdex.Core.Library;

/// <summary>
/// Matches the library's files to the catalogue's games by their names, and checks every match by the files' hashes,
/// without reading the library: as Review's Match again asks. A library scan does the same after reading. It's followed
/// by looking up again the kept games that are due. A catalogue that can't answer stops it; the rest wait for next time.
/// </summary>
public sealed class LibraryIdentifyTask(LibraryIdentifier identifier, TaskQueue queue, Catalogue.CatalogueMigration migration) : ITaskHandler
{
    public const string TaskKind = "library-identify";

    /// <summary>The payload that asks again about every name that found nothing.</summary>
    public const string Retry = "retry";

    public string Kind => TaskKind;

    public string Title(string? payload) => "Matching games";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        // Asked for by someone: names that found nothing are asked about again now, not in a month.
        var result = await identifier.IdentifyAsync(progress, ct, retry: task.PayloadJson == Retry);
        progress.Report(result.Files == 0 ? "Every file is matched to its game"
            : $"{result.Linked:N0} of {result.Files:N0} files matched to their games, {result.Asked:N0} names looked up"
              + (result.Error is { } error ? $"; stopped: {error}" : ""));
        if (result.Error is not null)
            throw new MatchingStoppedException(result.Error);
        await FollowAsync(migration, queue, ct);
    }

    /// <summary>
    /// What follows matching games: once, on a library from before the catalogue, what was kept by DAT game moves onto
    /// the games just matched; and the kept games that are due are looked up again, for new releases, names and covers.
    /// </summary>
    public static async Task FollowAsync(Catalogue.CatalogueMigration migration, TaskQueue queue, CancellationToken ct)
    {
        if (await migration.DueAsync(ct))
            await queue.EnqueueAsync(Catalogue.CatalogueMigrationTask.TaskKind, null, ct);
        await queue.EnqueueAsync(Catalogue.CatalogueGamesRefreshTask.TaskKind, null, ct);
    }
}

/// <summary>
/// Matching games stopped before the end, as when the catalogue was busy: what it got through is kept, and the rest
/// is matched next time. The task fails, saying so, rather than looking done.
/// </summary>
public sealed class MatchingStoppedException(string reason)
    : Exception($"Matching games stopped before the end: {reason} What was matched is kept; Match unmatched files again to finish.");

