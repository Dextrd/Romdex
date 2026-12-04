using Romdex.Core.Data;
using Romdex.Core.Tasks;

namespace Romdex.Core.Library;

/// <summary>
/// Links the library's files to the catalogue's games by their names, and checks every link by the files' hashes.
/// Follows each library scan while a catalogue plugin is on, and is followed by looking up again the kept games that are
/// due. A catalogue that can't answer stops it; the rest wait for next time.
/// </summary>
public sealed class LibraryIdentifyTask(LibraryIdentifier identifier, TaskQueue queue, Catalogue.CatalogueMigration migration) : ITaskHandler
{
    public const string TaskKind = "library-identify";

    /// <summary>The payload that asks again about every name that found nothing.</summary>
    public const string Retry = "retry";

    private static string? payload(BackgroundTask task) => task.PayloadJson;

    public string Kind => TaskKind;

    public string Title(string? payload) => "Identifying games";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        // Asked for by someone: names that found nothing are asked about again now, not in a month.
        var result = await identifier.IdentifyAsync(progress, ct, retry: payload(task) == Retry);
        progress.Report(result.Files == 0 ? "Every file is linked"
            : $"{result.Linked:N0} of {result.Files:N0} files linked to their games, {result.Asked:N0} names looked up"
              + (result.Error is { } error ? $"; stopped: {error}" : ""));
        // Then the kept games that are due are looked up again, for their new releases, names and covers.
        if (result.Error is null)
        {
            // Once, what was kept by DAT title moves onto the games just linked.
            if (await migration.DueAsync(ct))
                await queue.EnqueueAsync(Catalogue.CatalogueMigrationTask.TaskKind, null, ct);
            await queue.EnqueueAsync(Catalogue.CatalogueGamesRefreshTask.TaskKind, null, ct);
        }
    }
}
