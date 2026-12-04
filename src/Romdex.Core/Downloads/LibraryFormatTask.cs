using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Apps;
using Romdex.Core.Data;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Downloads;

/// <summary>
/// Formats the library: moves games to where the layout puts them, as <see cref="Adoption"/> reports, through the igir
/// worker, which removes the folders that leaves empty. The library's records follow the files, so nothing is hashed
/// again, and the connected app is asked to scan for them where they are now.
/// </summary>
public sealed class LibraryFormatTask(Adoption adoption, IFilingWorker worker, RomdexDbContext db, ConnectorPlugins connectors, AppSync appSync,
    TaskFeed feed, ILogger<LibraryFormatTask> logger) : ITaskHandler
{
    public const string TaskKind = "library-format";

    // Moves the worker is sent at once: enough to be quick, few enough that a stop isn't long in coming.
    private const int Batch = 200;

    public string Kind => TaskKind;

    public string Title(string? payload) => "Formatting the library";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        progress.Report("Working out where games go");
        var report = await adoption.ReportAsync(null, ct);
        if (report.Problem is { } problem)
            throw new InvalidOperationException(problem);
        var games = report.Moves.Where(m => m.Blocked is null).ToList();
        var moves = games.SelectMany(m => m.From.Zip(m.To, (from, to) => new LibraryMove(from, to))).Where(m => m.From != m.To).ToList();

        // Each file on Activity: waiting, being moved, then where it went or why it couldn't. Each with its game's cover,
        // and a link to the game, as Melodex's have their album's.
        var rows = feed.Start(task);
        var editions = games.SelectMany(m => m.From.Select(from => (From: from, m.Dump.EditionId))).Where(m => m.EditionId is not null)
            .DistinctBy(m => m.From).ToDictionary(m => m.From, m => m.EditionId!.Value, StringComparer.Ordinal);
        void Show(string from, TaskRowState state, string to, string subtitle, string? detail)
        {
            var known = editions.TryGetValue(from, out var edition);
            rows.Put(from, state, Path.GetFileName(to), subtitle, detail, known ? $"editions/{edition}" : null,
                known ? Api.LibraryEndpoints.EditionCoverPath(edition) : null);
        }
        foreach (var move in moves)
            Show(move.From, TaskRowState.Waiting, move.To, move.From, $"To {move.To}");
        var moved = new List<LibraryMove>();
        var failed = new List<FailedMove>();
        foreach (var batch in moves.Chunk(Batch))
        {
            ct.ThrowIfCancellationRequested();
            progress.Report($"Moving files: {moved.Count + failed.Count:N0} of {moves.Count:N0}");
            foreach (var move in batch)
                Show(move.From, TaskRowState.Working, move.To, move.From, $"Moving to {move.To}");
            var result = await worker.MoveAsync(new MoveRequest(batch), ct);
            await RecordAsync(result.Moved, ct);
            foreach (var move in result.Moved)
                Show(move.From, TaskRowState.Done, move.To, move.To, $"Moved from {move.From}");
            foreach (var move in result.Failed)
                Show(move.From, TaskRowState.Failed, move.To, move.From, move.Error);
            moved.AddRange(result.Moved);
            failed.AddRange(result.Failed);
        }
        foreach (var f in failed)
            logger.LogWarning("Couldn't move {From} to {To}: {Error}", f.From, f.To, f.Error);

        // The app finds them again where they are now.
        if (moved.Count > 0 && await connectors.GetActiveAsync(ct) is not null)
            appSync.Add([.. moved.Select(m => m.To)]);

        var notes = new List<string> { $"Moved {Count(games.Count, "game")} ({Count(moved.Count, "file")})" };
        if (report.InPlace > 0)
            notes.Add($"{Count(report.InPlace, "game")} already in place");
        if (report.Moves.Count - games.Count is var blocked and > 0)
            notes.Add($"{Count(blocked, "game")} left where {(blocked == 1 ? "it is" : "they are")}, as the preview says why");
        if (failed.Count > 0)
            notes.Add($"{Count(failed.Count, "file")} couldn't move, such as {failed[0].From}: {failed[0].Error}");
        progress.Report(string.Join("; ", notes));
    }

    // The library's records follow the files: the same file, so its hashes and matches still hold, but the app's ID for
    // it is the old place's.
    private async Task RecordAsync(IReadOnlyList<LibraryMove> moved, CancellationToken ct)
    {
        var to = moved.ToDictionary(m => m.From, m => m.To, StringComparer.Ordinal);
        var froms = to.Keys.ToList();
        foreach (var file in await db.LibraryFiles.Where(f => froms.Contains(f.Path)).ToListAsync(ct))
        {
            file.Path = to[file.Path];
            file.AppGameId = null;
            file.AppConnectorId = null;
        }
        await db.SaveChangesAsync(ct);
    }

    private static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n:N0} {one}s";
}
