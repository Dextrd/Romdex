using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Access;
using Romdex.Core.Data;
using Romdex.Core.Downloads;
using Romdex.Core.Library;

namespace Romdex.Core.Api;

/// <summary>
/// Review: what the DATs don't explain, a list for each of its tabs, and the decisions made there. Arrivals that wait
/// are listed under the tab their reason belongs to; they're accepted, rejected and retried under /downloads.
/// </summary>
public static class ReviewEndpoints
{
    public static RouteGroupBuilder MapReviewEndpoints(this RouteGroupBuilder api)
    {
        var review = api.MapGroup("/review").WithTags("Review");

        review.MapGet("", (ReviewService service, CancellationToken ct) => service.SummarizeAsync(ct))
            .WithName("GetReviewSummary").WithSummary("How much waits under each of Review's tabs, and how many files wait for a tool to read them.");

        review.MapGet("/arrivals/unmatched", (ReviewService service, CancellationToken ct) => service.UnmatchedArrivalsAsync(ct))
            .WithName("ListUnmatchedArrivals").WithSummary("Arrivals no request is for whose files match nothing, held for a look, newest first.");

        review.MapGet("/unverified", (ReviewService service, int? skip, int? take, CancellationToken ct) => service.UnverifiedAsync(skip ?? 0, take ?? 100, ct))
            .WithName("ListUnverified")
            .WithSummary("Files linked to a game whose hashes no verifier knows, by path: each with the DAT match it had, if a new DAT dropped it, and "
                         + "a verifier's dump of the game in its regions to fetch in its place. With every copy someone vouched for.");

        review.MapGet("/corrupted", (ReviewService service, int? skip, int? take, string? sort, bool? descending, CancellationToken ct) => service.CorruptedAsync(skip ?? 0, take ?? 100, ct, sort, descending ?? false))
            .WithName("ListCorrupted").WithSummary("Files that couldn't be read, other than for want of a tool, with the dump each one's name suggests, and arrivals none of whose files could be.");

        review.MapGet("/incomplete", (ReviewService service, int? skip, int? take, string? sort, bool? descending, CancellationToken ct) => service.IncompletePageAsync(skip ?? 0, take ?? 100, ct, sort, descending ?? false))
            .WithName("ListIncomplete").WithSummary("Dumps the library has some files of but not all, with which are missing, and incomplete arrivals.");

        review.MapGet("/couldnt-fetch", (ReviewService service, int? skip, int? take, string? sort, bool? descending, CancellationToken ct) => service.CouldntFetchAsync(skip ?? 0, take ?? 50, ct, sort, descending ?? sort != "name"))
            .WithName("ListCouldntFetch").WithSummary("Arrivals that aren't what was asked for, and fetches that failed, newest first.");

        review.MapGet("/games", (LibraryIdentifier identifier, int? skip, int? take, CancellationToken ct) => identifier.ReviewAsync(skip ?? 0, take ?? 100, ct))
            .WithName("ListGameReview")
            .WithSummary("Review's Matching list, by path: files with no game from the catalogue, each with the game its name suggests, and files "
                         + "whose hashes say they're another game than their link, each with that game. Each says why.");

        review.MapPost("/files/{id:guid}/verify", async (Guid id, HttpContext http, LibraryIdentifier identifier, CancellationToken ct) =>
            {
                try
                {
                    await identifier.VerifyAsync(id, Caller.Of(http).Name, ct);
                    return Results.NoContent();
                }
                catch (InvalidOperationException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status409Conflict);
                }
            })
            .RequireScope(Scopes.Review).WithName("VerifyFile")
            .WithSummary("Vouches for a linked file no verifier knows: its hashes count as its game's, in its link's regions, as a verifier's "
                         + "would, everywhere. 409 when it isn't linked, or a verifier knows it.");

        review.MapDelete("/verified/{sha1}", async (string sha1, LibraryIdentifier identifier, CancellationToken ct) =>
                await identifier.UnverifyAsync(sha1.ToLowerInvariant(), ct) ? Results.NoContent() : Results.NotFound())
            .RequireScope(Scopes.Review).WithName("UnverifyCopy").WithSummary("Takes back vouching for a copy, by its SHA-1: it's unverified again, unless a verifier knows it.");

        review.MapGet("/deferred", (ReviewService service, int? skip, int? take, CancellationToken ct) =>
                service.DeferredAsync(false, skip ?? 0, take ?? 100, ct))
            .WithName("ListDeferred").WithSummary("Files someone deferred, newest first.");

        review.MapGet("/hidden", (ReviewService service, int? skip, int? take, CancellationToken ct) =>
                service.DeferredAsync(true, skip ?? 0, take ?? 100, ct))
            .WithName("ListHidden").WithSummary("Files someone hid, newest first.");

        review.MapPost("/files/{id:guid}/defer", (Guid id, ReviewService service, CancellationToken ct) => DoAsync(() => service.DeferAsync(id, ct)))
            .RequireScope(Scopes.Review).WithName("DeferFile")
            .WithSummary("Takes a file off Review for now. It's still matched each scan, so a DAT that adds it later finds it.");

        review.MapPost("/files/{id:guid}/hide", (Guid id, ReviewService service, CancellationToken ct) => DoAsync(() => service.HideAsync(id, ct)))
            .RequireScope(Scopes.Review).WithName("HideFile")
            .WithSummary("Hides a file: it stays in the library folder, but it's never matched or listed again until it's put back.");

        review.MapPost("/files/{id:guid}/put-back", (Guid id, ReviewService service, CancellationToken ct) => DoAsync(() => service.PutBackAsync(id, ct)))
            .RequireScope(Scopes.Review).WithName("PutBackFile").WithSummary("Puts a deferred or hidden file back: it's matched again, and listed if it still matches nothing.");

        review.MapPost("/files/{id:guid}/delete", async (Guid id, ReviewService service, RomdexDbContext db, CancellationToken ct) =>
                await DoAsync(async () => (await DownloadEndpoints.InfoAsync(db, [await service.DeleteFileAsync(id, ct)], ct))[0]))
            .RequireScope(Scopes.Review).WithName("DeleteFile")
            .WithSummary("Deletes a file that matches nothing, or can't be read, from the library. It's left on Downloads as rejected.");

        review.MapPost("/dumps/{id:guid}/keep", (Guid id, ReviewService service, CancellationToken ct) => DoAsync(() => service.KeepIncompleteAsync(id, ct)))
            .RequireScope(Scopes.Review).WithName("KeepIncomplete")
            .WithSummary("Keeps an incomplete dump as it is: it counts as whole while only the files it's missing now are.");

        review.MapDelete("/dumps/{id:guid}/keep", (Guid id, ReviewService service, CancellationToken ct) => DoAsync(() => service.UnkeepIncompleteAsync(id, ct)))
            .RequireScope(Scopes.Review).WithName("UnkeepIncomplete").WithSummary("Stops keeping a dump as it is: it's incomplete again.");

        review.MapPost("/dumps/{id:guid}/delete", async (Guid id, ReviewService service, RomdexDbContext db, CancellationToken ct) =>
                await DoAsync(async () => await DownloadEndpoints.InfoAsync(db, await service.DeleteIncompleteAsync(id, ct), ct)))
            .RequireScope(Scopes.Review).WithName("DeleteIncomplete")
            .WithSummary("Deletes what the library has of an incomplete dump, if those files hold nothing else.");

        return api;
    }

    private static async Task<IResult> DoAsync(Func<Task> action) =>
        await DoAsync(async () => { await action(); return (object?)null; });

    private static async Task<IResult> DoAsync<T>(Func<Task<T>> action)
    {
        try
        {
            var result = await action();
            return result is null ? Results.NoContent() : Results.Ok(result);
        }
        catch (ReviewException e) when (e.NotFound)
        {
            return Results.Problem(e.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (ReviewException e)
        {
            return Results.Problem(e.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (Exception e) when (e is FilingWorkerException or HttpRequestException)
        {
            return Results.Problem($"The igir worker couldn't take it out of the library: {e.Message}", statusCode: StatusCodes.Status409Conflict);
        }
    }
}
