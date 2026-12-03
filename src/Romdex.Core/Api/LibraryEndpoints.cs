using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Access;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Tasks;

namespace Romdex.Core.Api;

/// <summary>The library: scanning it, what's missing across systems, and what matches nothing.</summary>
public static class LibraryEndpoints
{
    public static RouteGroupBuilder MapLibraryEndpoints(this RouteGroupBuilder api)
    {
        var library = api.MapGroup("/library").WithTags("Library");

        library.MapGet("", async (RomdexDbContext db, ReviewService review, LibraryIdentifier identifier, CancellationToken ct) =>
            {
                var files = await db.LibraryFiles.CountAsync(ct);
                var bytes = files == 0 ? 0 : await db.LibraryFiles.SumAsync(f => f.Size, ct);
                var unknown = await db.LibraryContents.CountAsync(c => !c.Matches.Any(), ct);
                var unreadable = await db.LibraryFiles.CountAsync(f => f.Error != null, ct);
                var scanned = await db.BackgroundTasks.Where(t => t.Kind == LibraryScanTask.TaskKind && t.Status == BackgroundTaskStatus.Succeeded)
                    .MaxAsync(t => t.FinishedAt, ct);
                var updated = await db.Systems.MaxAsync(s => (DateTime?)s.ImportedAt, ct);
                var waiting = await review.SummarizeAsync(ct);
                var problems = waiting.BadDumps + waiting.Outdated + waiting.Corrupted + waiting.Incomplete + waiting.CouldntFetch;
                // With a catalogue on, Matching is files with no game, or whose hashes disagree, and arrivals nothing knows.
                var toReview = await identifier.SummarizeAsync(ct) is { Plugin: not null } games
                    ? problems + games.Unknown + games.Contradicted
                      + await db.Downloads.CountAsync(d => d.State == Data.DownloadState.NeedsReview && d.RequestId == null && d.HeldFor == HoldReason.Unmatched, ct)
                    : problems + waiting.Matching;
                return new LibraryStatus(files, bytes, unknown, unreadable, scanned, updated, toReview);
            })
            .WithName("GetLibraryStatus").WithSummary("What the library holds, and when it was last scanned and the catalogue last updated.");

        library.MapPost("/scan", async (TaskQueue queue, TaskTitles titles, CancellationToken ct) =>
                titles.ToInfo(await queue.EnqueueAsync(LibraryScanTask.TaskKind, null, ct)))
            .RequireScope(Scopes.Scan).WithName("ScanLibrary")
            .WithSummary("Hashes what's new or changed in the library and matches it. Asking while a scan is queued returns that one.");

        library.MapGet("/games", (LibraryIdentifier identifier, CancellationToken ct) => identifier.SummarizeAsync(ct))
            .WithName("GetLibraryGames")
            .WithSummary("How much of the library is linked to the catalogue's games, by name, and what the verifiers say of the links: "
                         + "confirmed or contradicted by the files' hashes, or unchecked where nothing knows them.");

        library.MapPost("/identify", async (TaskQueue queue, TaskTitles titles, RomdexDbContext db, CancellationToken ct) =>
                await db.PluginInstances.AnyAsync(p => p.Type == Contracts.Plugins.PluginType.Catalogue && p.Enabled, ct)
                    ? Results.Ok(titles.ToInfo(await queue.EnqueueAsync(LibraryIdentifyTask.TaskKind, LibraryIdentifyTask.Retry, ct)))
                    : Results.Problem("No catalogue plugin is on.", statusCode: StatusCodes.Status409Conflict))
            .RequireScope(Scopes.Scan).WithName("IdentifyLibrary")
            .WithSummary("Links the library's files to the catalogue's games by their names, as a task, and checks every link. "
                         + "Names that found nothing are asked about again now. It follows each scan by itself. 409 when no catalogue plugin is on.")
            .Produces<TaskInfo>().Produces(StatusCodes.Status409Conflict);

        library.MapGet("/files/{id:guid}/game", async (Guid id, LibraryIdentifier identifier, CancellationToken ct) =>
                await identifier.LinkedAsync(id, ct) is { } linked ? Results.Ok(linked) : Results.NotFound())
            .WithName("GetFileGame").WithSummary("The game a library file is linked to, and what its hashes say of it. 404 when it isn't linked.")
            .Produces<LinkedGame>().Produces(StatusCodes.Status404NotFound);

        library.MapPut("/files/{id:guid}/game", async (Guid id, LinkFileRequest request, LibraryIdentifier identifier, CancellationToken ct) =>
            {
                try
                {
                    await identifier.LinkAsync(id, request.CatalogueId, request.Platform, ct, request.Region);
                    return Results.Ok(await identifier.LinkedAsync(id, ct));
                }
                catch (InvalidOperationException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status404NotFound);
                }
                catch (Contracts.Plugins.Catalogue.CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .RequireScope(Scopes.Review).WithName("LinkFileGame")
            .WithSummary("Links a library file to a game on a platform, by the catalogue's ID for it, as you say: Romdex never changes it. "
                         + "The game is looked up and kept. 404 when the file, the game or the game on that platform isn't there.")
            .Produces<LinkedGame>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        library.MapPost("/covers", async (TaskQueue queue, TaskTitles titles, RomdexDbContext db, CancellationToken ct) =>
                await db.PluginInstances.AnyAsync(p => p.Type == Romdex.Contracts.Plugins.PluginType.Metadata && p.Enabled, ct)
                    ? Results.Ok(titles.ToInfo(await queue.EnqueueAsync(ArtLookupTask.TaskKind, null, ct)))
                    : Results.Problem("Turn on a metadata plugin, such as ScreenScraper, under Settings → Plugins: covers come from there.",
                        statusCode: StatusCodes.Status409Conflict, title: "Nothing to look covers up with"))
            .RequireScope(Scopes.Scan).WithName("LookUpCovers")
            .WithSummary("Looks up covers for every game the library has that hasn't had one looked up lately, as each scan does. "
                         + "409 without a metadata plugin. Asking while a lookup is queued returns that one.")
            .Produces<TaskInfo>().Produces(StatusCodes.Status409Conflict);

        library.MapGet("/missing", async (LibraryViewBuilder views, int? skip, int? take, CancellationToken ct) =>
            {
                var missing = new List<TitleSummary>();
                foreach (var view in await views.GetAllAsync(ct))
                    missing.AddRange(view.Titles.Where(t => t.Shown && !t.Ignored && t.Status != TitleStatus.Owned)
                        .Select(t => CatalogueEndpoints.Summary(view.Summary.Id, t)));
                return CatalogueEndpoints.Page(missing, skip, take);
            })
            .WithName("ListMissing").WithSummary("Titles not owned, across every system, after each system's preferences: missing, partial and bad.");

        library.MapGet("/unknown", async (RomdexDbContext db, int? skip, int? take, CancellationToken ct) =>
            {
                // Files someone hid or put off deciding about aren't listed.
                var contents = db.LibraryContents.AsNoTracking().Where(c => !c.Matches.Any() && c.File!.HiddenAt == null && c.File.DeferredAt == null);
                var unreadable = db.LibraryFiles.AsNoTracking().Where(f => f.Error != null && f.HiddenAt == null && f.DeferredAt == null);
                var total = await contents.CountAsync(ct) + await unreadable.CountAsync(ct);
                var from = Math.Max(0, skip ?? 0);
                var size = Math.Clamp(take ?? 100, 1, 1000);
                var errors = await unreadable.OrderBy(f => f.Path).Skip(from).Take(size)
                    .Select(f => new UnknownFile(f.Id, f.Path, null, f.Size, null, null, null, null, f.Error)).ToListAsync(ct);
                var rest = size - errors.Count;
                var skipContents = Math.Max(0, from - await unreadable.CountAsync(ct));
                var found = rest == 0 ? [] : await contents.OrderBy(c => c.File!.Path).ThenBy(c => c.Entry).Skip(skipContents).Take(rest)
                    .Select(c => new { c.LibraryFileId, c.File!.Path, c.Entry, c.Size, c.Crc32, c.Md5, c.Sha1 }).ToListAsync(ct);
                var names = found.Select(c => Path.GetFileName(c.Entry ?? c.Path)).Distinct().ToList();
                var lookalikes = (await db.DumpFiles.AsNoTracking().Where(f => names.Contains(f.Name))
                        .Select(f => new { f.Name, f.Dump!.Id, DumpName = f.Dump.Name, f.Dump.Regions }).ToListAsync(ct))
                    .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var items = errors.Concat(found.Select(c =>
                {
                    var looks = lookalikes.GetValueOrDefault(Path.GetFileName(c.Entry ?? c.Path));
                    return new UnknownFile(c.LibraryFileId, c.Path, c.Entry, c.Size, c.Crc32, c.Md5, c.Sha1,
                        looks is null ? null : new DumpRef(looks.Id, looks.DumpName, looks.Regions.Length == 0 ? [] : looks.Regions.Split(',')), null);
                })).ToList();
                return new UnknownPage(items, total);
            })
            .WithName("ListUnknown")
            .WithSummary("Files that couldn't be read, then files, and files inside archives, that match nothing in the catalogue. They're never renamed or moved.");

        return api;
    }
}
