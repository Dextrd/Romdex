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

        library.MapGet("", async (RomdexDbContext db, ReviewService review, CancellationToken ct) =>
            {
                var files = await db.LibraryFiles.CountAsync(ct);
                var bytes = files == 0 ? 0 : await db.LibraryFiles.SumAsync(f => f.Size, ct);
                var unknown = await db.LibraryContents.CountAsync(c => !c.Matches.Any(), ct);
                var unreadable = await db.LibraryFiles.CountAsync(f => f.Error != null, ct);
                var scanned = await db.BackgroundTasks.Where(t => t.Kind == LibraryScanTask.TaskKind && t.Status == BackgroundTaskStatus.Succeeded)
                    .MaxAsync(t => t.FinishedAt, ct);
                var updated = await db.Systems.MaxAsync(s => (DateTime?)s.ImportedAt, ct);
                var waiting = await review.SummarizeAsync(ct);
                var toReview = waiting.Matching + waiting.Unverified + waiting.Corrupted + waiting.Incomplete + waiting.CouldntFetch;
                return new LibraryStatus(files, bytes, unknown, unreadable, scanned, updated, toReview);
            })
            .WithName("GetLibraryStatus").WithSummary("What the library holds, and when it was last scanned and the catalogue last updated.");

        library.MapPost("/scan", async (ScanLibrary? body, TaskQueue queue, TaskTitles titles, CancellationToken ct) =>
                titles.ToInfo(await queue.EnqueueAsync(LibraryScanTask.TaskKind, LibraryScanTask.Payload(body?.Rematch ?? Rematch.None), ct)))
            .RequireScope(Scopes.Scan).WithName("ScanLibrary")
            .WithSummary("Reads and hashes what's new or changed in the library, checks it against the verifiers and matches its games; "
                         + "with rematch, files no game was found for, or every file, are matched again too. Asking while the same scan is queued returns that one.");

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

        library.MapGet("/platforms", (LibraryEditions editions, CancellationToken ct) => editions.PlatformsAsync(ct))
            .WithName("ListLibraryPlatforms")
            .WithSummary("Each platform the library has a game on, as the catalogue sees it: how many games, how many of those a verifier vouches "
                         + "for a copy of, and how many files.");

        library.MapGet("/editions", (LibraryEditions editions, HttpContext http, string? platform, string? q, string? sort, bool? descending, bool? starred,
                int? skip, int? take, CancellationToken ct) =>
                editions.EditionsAsync(platform, q, sort, descending ?? false, skip ?? 0, take ?? 100, ct, Caller.Of(http).UserId, starred == true))
            .WithName("ListLibraryEditions")
            .WithSummary("The games the library has, one for each platform, as the catalogue sees them; on one platform, by its short name, such "
                         + "as PS2; named as q is, in any of their names; only those you starred. Sorted by name (the default), platform or added (when the latest copy "
                         + "was). Each with how well your copies fit the platform's region tiers.");

        var platformPreferences = api.MapGroup("/platforms/{key}/preferences").WithTags("Library");
        platformPreferences.MapGet("", async (string key, Preferences preferences, CancellationToken ct) =>
                KnownSystems.All.Any(s => s.Short.Equals(key, StringComparison.OrdinalIgnoreCase))
                    ? Results.Ok(await PlatformPreferencesAsync(preferences, Short(key), ct))
                    : Results.NotFound())
            .WithName("GetPlatformPreferences")
            .WithSummary("A platform's region tiers and languages, shared by all its DATs: its own, or everyone's default when it has none.")
            .Produces<SystemPreferencesInfo>().Produces(StatusCodes.Status404NotFound);
        platformPreferences.MapPut("", async (string key, SystemPreferences body, Preferences preferences, CancellationToken ct) =>
            {
                if (!KnownSystems.All.Any(s => s.Short.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    return Results.NotFound();
                if (Preferences.Validate(body) is { Count: > 0 } errors)
                    return Results.ValidationProblem(errors);
                await preferences.SavePlatformAsync(Short(key), body, ct);
                return Results.Ok(new SystemPreferencesInfo(body, true));
            })
            .RequireScope(Scopes.Download).WithName("SetPlatformPreferences").WithSummary("Gives a platform region tiers and languages of its own.")
            .Produces<SystemPreferencesInfo>().ProducesValidationProblem().Produces(StatusCodes.Status404NotFound);
        platformPreferences.MapDelete("", async (string key, Preferences preferences, CancellationToken ct) =>
            {
                if (!KnownSystems.All.Any(s => s.Short.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    return Results.NotFound();
                await preferences.SavePlatformAsync(Short(key), null, ct);
                return Results.Ok(new SystemPreferencesInfo(await preferences.GetDefaultAsync(ct), false));
            })
            .RequireScope(Scopes.Download).WithName("ResetPlatformPreferences").WithSummary("Puts a platform back on everyone's default preferences.")
            .Produces<SystemPreferencesInfo>().Produces(StatusCodes.Status404NotFound);

        api.MapGet("/platforms/{key}/art", async (string key, HttpContext http, SystemArt art, CancellationToken ct) =>
            {
                if (KnownSystems.All.FirstOrDefault(s => s.Short.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } system
                    || await art.GetAsync(system.Dats[0], ct) is not { } path)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=604800";
                return Results.File(path, "image/png", lastModified: File.GetLastWriteTimeUtc(path));
            })
            .WithTags("Library").WithName("GetPlatformArt")
            .WithSummary("A picture of the platform: libretro's drawing of the console, from RetroArch's Systematic theme (CC BY 4.0), fetched the first "
                         + "time it's asked for, then kept. 404 when libretro has none.")
            .Produces(StatusCodes.Status200OK, contentType: "image/png").Produces(StatusCodes.Status404NotFound);

        api.MapGet("/editions/{id:guid}/cover", async (Guid id, HttpContext http, RomdexDbContext db, GameImages images, CoverCache covers, CancellationToken ct) =>
            {
                var edition = await db.Editions.AsNoTracking().Where(e => e.Id == id)
                    .Select(e => new { e.Game!.CoverUrl, Titles = db.DatLinks.Where(l => l.EditionId == e.Id).Select(l => l.TitleId).ToList() })
                    .FirstOrDefaultAsync(ct);
                if (edition is null)
                    return Results.NotFound();
                var found = edition.CoverUrl is { } url ? await images.GetAsync(url, ct) : null;
                // Else a metadata plugin's, by a DAT title that's the game on the platform. As a title's cover, one not
                // looked up yet answers 503 at once rather than hold up the page's other requests.
                foreach (var titleId in edition.Titles)
                {
                    if (found is not null)
                        break;
                    var finding = covers.GetAsync(titleId, ct);
                    if (await Task.WhenAny(finding, Task.Delay(CoverPatience, ct)) != finding)
                    {
                        http.Response.Headers.RetryAfter = "2";
                        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                    }
                    found = await finding;
                }
                // Else a metadata plugin's by the library's own copies of it, or a picture of its box found by its name,
                // with no verifier needed.
                if (found is null)
                {
                    var finding = covers.GetEditionAsync(id, ct);
                    if (await Task.WhenAny(finding, Task.Delay(CoverPatience, ct)) != finding)
                    {
                        http.Response.Headers.RetryAfter = "2";
                        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                    }
                    found = await finding;
                }
                if (found is null)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=0, stale-while-revalidate=604800";
                return Results.File(found.Path, found.ContentType, lastModified: found.UpdatedAt,
                    entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{found.UpdatedAt.Ticks:x}\""));
            })
            .WithTags("Library").WithName("GetEditionCover")
            .WithSummary("A game's cover on a platform: the catalogue's, such as IGDB's, or else a metadata plugin's, such as Hasheous's, for a DAT "
                         + "title that's the game or by the library's copies of it, or a picture of its box found by its name. Fetched the first time it's asked for, then kept. 404 when there's none; 503 with Retry-After "
                         + "while a metadata plugin's is still being looked up.")
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg").Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        return api;
    }

    // How long a metadata plugin's cover is waited for before answering 503.
    private static readonly TimeSpan CoverPatience = TimeSpan.FromMilliseconds(100);

    // A platform's short name as Romdex writes it, such as PS2 for ps2.
    private static string Short(string key) => KnownSystems.All.First(s => s.Short.Equals(key, StringComparison.OrdinalIgnoreCase)).Short;

    private static async Task<SystemPreferencesInfo> PlatformPreferencesAsync(Preferences preferences, string key, CancellationToken ct)
    {
        var (found, own) = await preferences.GetPlatformAsync(key, ct);
        return new SystemPreferencesInfo(found, own);
    }

    public static string PlatformArtPath(string key) => $"api/v1/platforms/{Uri.EscapeDataString(key)}/art";

    public static string EditionCoverPath(Guid editionId) => $"api/v1/editions/{editionId}/cover";
}
