using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;
using DownloadState = Romdex.Core.Data.DownloadState;

namespace Romdex.Core.Downloads;

/// <summary>
/// Requests, as Melodex's: getting a game asks for each wanted region it came out in that the library doesn't have,
/// or, out in none, for the best dump there is. Each request tries the retrievers' offers in order, each attempt a
/// download, until one is filed. Another game is kept, to accept as what it is; a broken or failed attempt is thrown
/// away; either way the next offer is tried. Out of offers, the request waits under Review → Couldn't fetch.
/// Only so many fetch at once (Settings → Fetching); the rest wait their turn in a queue that can be reordered, and any
/// can be paused, resumed or cancelled, as Melodex's.
/// </summary>
public sealed class RequestService(RomdexDbContext db, RetrievalSearch search, DownloadService downloads,
    Settings.SettingsService settings, LibraryEditions editions, Catalogue.EditionDumps dats,
    ILogger<RequestService> logger)
{
    /// <summary>States a request is over in: nothing more happens to it unless it's tried again.</summary>
    public static readonly RequestState[] Finished = [RequestState.Done, RequestState.Failed, RequestState.Dismissed];

    // One change to the queue at a time, whichever request or the watcher makes it, so none starts twice.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static async Task<T> OneAtATimeAsync<T>(Func<Task<T>> change, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            return await change();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Task OneAtATimeAsync(Func<Task> change, CancellationToken ct) => OneAtATimeAsync(async () =>
    {
        await change();
        return true;
    }, ct);

    /// <summary>
    /// Gets a game on a platform, by its name: one request for each wanted region it came out in that you don't have
    /// (regions one release covers sharing one), or one for the best copy there is; with <paramref name="region"/>, one
    /// for that region (as DATs name it, or the catalogue); with <paramref name="dumpId"/>, one for that verified dump. Each starts on its first offer.
    /// </summary>
    /// <returns>The requests, and why there are none, if there aren't; null for no such edition.</returns>
    public async Task<(IReadOnlyList<Request> Requests, IReadOnlyList<string> Problems)?> StartEditionAsync(Guid editionId, Guid? dumpId, string? region,
        IReadOnlyList<Guid>? replaces, CancellationToken ct, bool only = false)
    {
        // The verifiers' dumps of a game kept only now, for the retrievers that fetch by checksum.
        await dats.LinkAsync(ct, [editionId]);
        if (await editions.StandingAsync(editionId, ct) is not { } standing)
            return null;
        List<IReadOnlyList<string>> plans;
        // A dump asked for is looked for by its name, then by the game's name in its regions.
        if (dumpId is { } asked)
            plans = [await db.Dumps.AsNoTracking().Where(d => d.Id == asked).Select(d => d.Regions).FirstOrDefaultAsync(ct) is { Length: > 0 } of
                ? of.Split(',') : []];
        else if (region is { Length: > 0 })
            plans = [[LibraryEditions.DatRegion(region)]];
        // A game's update or DLC is one thing, whatever its regions: the best there is, unless you have it.
        else if (await IsAddOnAsync(editionId, ct))
        {
            if (standing.Keys.Count > 0)
                return ([], ["You have it."]);
            plans = [[]];
        }
        else if (PlanEdition(standing) is { } planned)
            plans = planned;
        else
            return ([], ["You have it in every region you want."]);

        var requests = new List<Request>();
        foreach (var regions in plans)
        {
            var request = new Request
            {
                EditionId = editionId,
                DumpId = dumpId,
                Regions = string.Join(',', regions),
                Only = only && dumpId is null && region is { Length: > 0 },
                Replaces = replaces is { Count: > 0 } ? string.Join('|', replaces) : null,
                State = RequestState.Queued,
                Message = "Waiting its turn",
            };
            db.Requests.Add(request);
            await db.SaveChangesAsync(ct);
            requests.Add(request);
        }
        await OneAtATimeAsync(() => PumpCoreAsync(ct), ct);
        return (requests, []);
    }

    private Task<bool> IsAddOnAsync(Guid editionId, CancellationToken ct)
    {
        var kinds = Catalogue.AddOnNames.Kinds;
        return db.Editions.AsNoTracking().AnyAsync(e => e.Id == editionId && e.Game!.ParentGameId != null && kinds.Contains(e.Game.Kind), ct);
    }

    // The regions to ask for: each wanted region it came out in that you're missing, those one release covers, such as
    // (USA, Europe), as one; the best there is when it came out in none; null when you have the best.
    private static List<IReadOnlyList<string>>? PlanEdition(LibraryEditions.Standing standing)
    {
        if (standing.Fit == RegionFit.Best)
            return null;
        if (standing.WantedMissing is not { Count: > 0 } missing)
            return [[]];
        var releases = standing.Released.OrderBy(r => standing.Prefs.RankOf(r)).ToList();
        bool Covers(IReadOnlyList<string> release, string region) => release.Any(r => r.Equals(region, StringComparison.OrdinalIgnoreCase)
            || r.Equals(SystemPreferences.World, StringComparison.OrdinalIgnoreCase));
        return missing
            .GroupBy(region => releases.FirstOrDefault(r => Covers(r, region)) is { } release ? string.Join(",", release) : region, StringComparer.OrdinalIgnoreCase)
            .Select(g => (IReadOnlyList<string>)g.ToList())
            .ToList();
    }

    /// <summary>
    /// Tries a request's next offer, passing over what was turned away. One for some regions, out of their offers, goes
    /// on to the title's other regions in the order you'd want them, wanted then fallback, but only those better than a
    /// copy the library has. Out of offers altogether, it's failed, saying what's offered of regions never to be fetched.
    /// </summary>
    private async Task NextAsync(Request request, CancellationToken ct)
    {
        var replaces = request.Replaces?.Split('|').Select(Guid.Parse).ToList();
        var regions = request.Regions.Length == 0 ? null : request.Regions.Split(',');
        Task<FetchResult?> FetchAsync(Guid? dumpId, IReadOnlyList<string>? among) =>
            search.FetchBestEditionAsync(request.EditionId, dumpId, ct, replaces, among, request.Id);
        var result = await FetchAsync(request.DumpId, regions);
        var problems = (result?.Problems ?? ["There's no such game any more."]).ToList();
        string? inPlace = null;
        // A dump that couldn't be fetched by its name is looked for by the game's name in its regions.
        if (result is { Item: null } && request.DumpId is not null)
        {
            var named = await FetchAsync(null, regions);
            if (named?.Item is not null)
                (result, inPlace) = (named, "The dump asked for couldn't be fetched by its name, so by the game's: ");
            else
                problems.AddRange(named?.Problems ?? []);
        }
        if (result is { Item: null } && regions is not null && request.DumpId is null && !request.Only
            && await OtherRegionsAsync(request, regions, ct) is { Count: > 0 } others)
        {
            var other = await FetchAsync(null, others);
            if (other?.Item is not null)
                (result, inPlace) = (other, $"No {string.Join(", ", regions)} dump could be fetched, so the next best: ");
            else
                problems.AddRange(other?.Problems ?? []);
        }
        if (result?.Item is not null)
        {
            request.State = RequestState.Active;
            request.Message = $"{inPlace}Fetching {result.Item.Name} from {result.Item.Source}";
        }
        else
        {
            var tried = await db.Downloads.AsNoTracking().Where(d => d.RequestId == request.Id).OrderBy(d => d.CreatedAt)
                .Select(d => new { d.Source, d.Name, d.Message }).ToListAsync(ct);
            var why = tried.Select(t => $"{t.Source}, {t.Name}: {t.Message}").Concat(problems.Distinct());
            if (request.DumpId is null && await NeverOfferedAsync(request, ct) is { } never)
                why = why.Append(never);
            request.State = RequestState.Failed;
            request.Message = string.Join(" ", why.Select(w => w.TrimEnd('.') + "."));
            logger.LogWarning("Couldn't fetch {Edition}{Regions}: {Why}", request.EditionId, request.Regions.Length > 0 ? $" ({request.Regions})" : "", request.Message);
        }
        request.UpdatedAt = DateTime.UtcNow;
        db.Update(request);
        await db.SaveChangesAsync(ct);
    }

    // The regions to go on to once those asked for are out of offers: the other regions it came out in that aren't never
    // to be fetched and come before the best copy the library has, if it has one. The search ranks their offers as
    // you'd want them.
    private async Task<IReadOnlyList<string>?> OtherRegionsAsync(Request request, IReadOnlyList<string> asked, CancellationToken ct)
    {
        if (await editions.StandingAsync(request.EditionId, ct) is not { } standing)
            return null;
        var best = standing.Copies.Count > 0 ? standing.Copies.Min(c => standing.Prefs.RankOf(c)) : int.MaxValue;
        return standing.Released.SelectMany(r => r).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(r => !asked.Contains(r, StringComparer.OrdinalIgnoreCase) && standing.Prefs.TierOf(r) != RegionTier.Never && standing.Prefs.RankOf([r]) < best)
            .OrderBy(r => standing.Prefs.RankOf([r])).ThenBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // What's offered only of regions never to be fetched, said but not fetched: getting the game in that region fetches
    // one all the same.
    private async Task<string?> NeverOfferedAsync(Request request, CancellationToken ct)
    {
        if (await editions.StandingAsync(request.EditionId, ct) is not { Prefs.Never.Count: > 0 }
            || await search.SearchEditionCoreAsync(request.EditionId, null, ct, null, includeNever: true) is not var (target, prefs, found))
            return null;
        var offered = found.Offers.Where(o => o.TurnedAway is null && RetrievalSearch.RegionsOf(o.Candidate, target) is { Count: > 0 } of && prefs.TierOf(of) == RegionTier.Never)
            .GroupBy(o => o.Candidate.DumpName ?? o.Candidate.Name, StringComparer.Ordinal)
            .Select(g => $"{g.Key} ({string.Join(", ", g.Select(o => o.Plugin).Distinct())})")
            .ToList();
        return offered.Count == 0 ? null
            : $"Offered only in regions never to be fetched, so not fetched: {string.Join("; ", offered)}. Get the game in that region to fetch it anyway";
    }

    /// <summary>
    /// Moves requests on whose latest attempt is over: done once one is filed, else the next offer. Another game is kept
    /// to accept; anything else turned away is thrown away. A failed request one of whose attempts was accepted is done.
    /// </summary>
    public Task AdvanceAsync(CancellationToken ct) => OneAtATimeAsync(() => AdvanceCoreAsync(ct), ct);

    private async Task AdvanceCoreAsync(CancellationToken ct)
    {
        // Queued ones too: one paused while its attempt was being filed is done once it's in.
        var open = await db.Requests.Include(r => r.Attempts).Where(r => r.State != RequestState.Done && r.State != RequestState.Dismissed).ToListAsync(ct);
        foreach (var request in open)
        {
            if (request.Attempts.FirstOrDefault(a => a.State == DownloadState.Filed) is { } filed)
            {
                await FinishAsync(request, RequestState.Done, filed.Message ?? $"Filed {filed.Name}", ct);
                continue;
            }
            if (request.State != RequestState.Active)
                continue;
            var latest = request.Attempts.OrderBy(a => a.CreatedAt).LastOrDefault();
            if (latest is null || latest.State is DownloadState.Fetching or DownloadState.Queued or DownloadState.Working)
                continue;
            // Already in the library: nothing more to get.
            if (latest.State == DownloadState.Discarded)
            {
                await FinishAsync(request, RequestState.Done, latest.Message ?? "It's in the library already", ct);
                continue;
            }
            // Another game, or a copy no verifier knows where only verified ones will do, is kept to accept; anything
            // else turned away is thrown away.
            if (latest.State == DownloadState.NeedsReview && latest.HeldFor is not (HoldReason.NotAskedFor or HoldReason.Unverified))
                await downloads.RejectAsync(latest, ct);
            await NextAsync(request, ct);
        }
        await PumpCoreAsync(ct);
    }

    /// <summary>
    /// Starts queued requests, in queue order and leaving out paused ones, while fewer than Settings → Fetching allows
    /// are fetching. One whose attempt is still going, paused while it was filed, picks up from there.
    /// </summary>
    public Task PumpAsync(CancellationToken ct) => OneAtATimeAsync(() => PumpCoreAsync(ct), ct);

    private async Task PumpCoreAsync(CancellationToken ct)
    {
        var room = (await settings.GetFetchAsync(ct)).ParallelFetches - await db.Requests.CountAsync(r => r.State == RequestState.Active, ct);
        if (room <= 0)
            return;
        var next = await db.Requests.Include(r => r.Attempts).Where(r => r.State == RequestState.Queued && !r.Paused)
            .OrderBy(r => r.QueueOrder).ThenBy(r => r.CreatedAt).Take(room).ToListAsync(ct);
        foreach (var request in next)
        {
            if (request.Attempts.Any(a => a.State is DownloadState.Fetching or DownloadState.Queued or DownloadState.Working))
            {
                request.State = RequestState.Active;
                request.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                continue;
            }
            await NextAsync(request, ct);
        }
    }

    /// <summary>
    /// Holds an unfinished request back until resumed. An offer it was fetching is stopped and forgotten, to fetch again
    /// from the start when resumed; one being filed carries on. False if it's finished.
    /// </summary>
    public Task<bool> PauseAsync(Request request, CancellationToken ct) => OneAtATimeAsync(async () =>
    {
        await db.Entry(request).ReloadAsync(ct);
        return await PauseCoreAsync(request, ct);
    }, ct);

    private async Task<bool> PauseCoreAsync(Request request, CancellationToken ct)
    {
        if (Finished.Contains(request.State))
            return false;
        await db.Entry(request).Collection(r => r.Attempts).LoadAsync(ct);
        foreach (var attempt in request.Attempts.Where(a => a.State is DownloadState.Fetching or DownloadState.Queued).ToList())
            if (await downloads.RejectAsync(attempt, ct))
                db.Downloads.Remove(attempt);
        request.Paused = true;
        request.State = RequestState.Queued;
        request.Message = "Paused";
        request.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await PumpCoreAsync(ct);
        return true;
    }

    /// <summary>Lets a paused request go again, in its place in the queue. False if it wasn't paused.</summary>
    public Task<bool> ResumeAsync(Request request, CancellationToken ct) => OneAtATimeAsync(async () =>
    {
        await db.Entry(request).ReloadAsync(ct);
        return await ResumeCoreAsync(request, ct);
    }, ct);

    private async Task<bool> ResumeCoreAsync(Request request, CancellationToken ct)
    {
        if (!request.Paused)
            return false;
        request.Paused = false;
        if (request.Message == "Paused")
            request.Message = "Waiting its turn";
        request.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await PumpCoreAsync(ct);
        return true;
    }

    /// <summary>Moves an unfinished request to just before another in the queue, or to the end when there's none.</summary>
    public Task<bool> MoveAsync(Request request, Guid? before, CancellationToken ct) => OneAtATimeAsync(async () =>
    {
        await db.Entry(request).ReloadAsync(ct);
        return await MoveCoreAsync(request, before, ct);
    }, ct);

    private async Task<bool> MoveCoreAsync(Request request, Guid? before, CancellationToken ct)
    {
        if (Finished.Contains(request.State))
            return false;
        var queue = await db.Requests.Where(r => r.Id != request.Id && (r.State == RequestState.Queued || r.State == RequestState.Active))
            .OrderBy(r => r.QueueOrder).ThenBy(r => r.CreatedAt).Select(r => new { r.Id, r.QueueOrder }).ToListAsync(ct);
        var index = before is { } id ? queue.FindIndex(r => r.Id == id) : queue.Count;
        if (index < 0)
            return false;
        request.QueueOrder = QueueOrders.Between(index > 0 ? queue[index - 1].QueueOrder : null, index < queue.Count ? queue[index].QueueOrder : null);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Cancels an unfinished request: what it's fetching is stopped and thrown away, and it's dismissed. One out of
    /// offers is dismissed as <see cref="DismissAsync"/> does. False if it's done or dismissed already.
    /// </summary>
    public Task<bool> CancelAsync(Request request, CancellationToken ct) => OneAtATimeAsync(async () =>
    {
        await db.Entry(request).ReloadAsync(ct);
        return await CancelCoreAsync(request, ct);
    }, ct);

    private async Task<bool> CancelCoreAsync(Request request, CancellationToken ct)
    {
        if (request.State == RequestState.Failed)
            return await DismissCoreAsync(request.Id, ct);
        if (Finished.Contains(request.State))
            return false;
        await db.Entry(request).Collection(r => r.Attempts).LoadAsync(ct);
        foreach (var attempt in request.Attempts.Where(a => a.State is DownloadState.NeedsReview or DownloadState.Failed or DownloadState.Queued or DownloadState.Fetching).ToList())
            await downloads.RejectAsync(attempt, ct);
        await FinishAsync(request, RequestState.Dismissed, "Cancelled", ct);
        await PumpCoreAsync(ct);
        return true;
    }

    // Done or dismissed: what it held back, another game kept to accept, is thrown away.
    private async Task FinishAsync(Request request, RequestState state, string message, CancellationToken ct)
    {
        foreach (var held in request.Attempts.Where(a => a.State == DownloadState.NeedsReview).ToList())
            await downloads.RejectAsync(held, ct);
        request.State = state;
        request.Message = message;
        request.UpdatedAt = DateTime.UtcNow;
        db.Update(request);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Looks again for a request out of offers, passing over what was turned away. False if it isn't out of offers.</summary>
    public Task<bool> TryAgainAsync(Guid id, CancellationToken ct) => OneAtATimeAsync(() => TryAgainCoreAsync(id, ct), ct);

    private async Task<bool> TryAgainCoreAsync(Guid id, CancellationToken ct)
    {
        if (await db.Requests.FirstOrDefaultAsync(r => r.Id == id, ct) is not { State: RequestState.Failed } request)
            return false;
        // At the back of the queue, starting now if there's room. Offers whose fetch failed are tried again: what
        // stopped them, such as a plugin's qBittorrent being down, may be fixed.
        request.State = RequestState.Queued;
        request.LookingSince = DateTime.UtcNow;
        request.Paused = false;
        request.Message = "Waiting its turn";
        request.QueueOrder = QueueOrders.Now();
        await db.SaveChangesAsync(ct);
        await PumpCoreAsync(ct);
        return true;
    }

    /// <summary>Dismisses a request out of offers, throwing away what it held back. False if it isn't out of offers.</summary>
    public Task<bool> DismissAsync(Guid id, CancellationToken ct) => OneAtATimeAsync(() => DismissCoreAsync(id, ct), ct);

    private async Task<bool> DismissCoreAsync(Guid id, CancellationToken ct)
    {
        if (await db.Requests.Include(r => r.Attempts).FirstOrDefaultAsync(r => r.Id == id, ct) is not { State: RequestState.Failed } request)
            return false;
        await FinishAsync(request, RequestState.Dismissed, "Dismissed", ct);
        return true;
    }

    /// <summary>Requests as the API gives them, with their attempts, in the order given.</summary>
    public async Task<List<RequestInfo>> InfoAsync(IReadOnlyList<Request> requests, CancellationToken ct)
    {
        var ids = requests.Select(r => r.Id).ToList();
        var attempts = (await db.Downloads.AsNoTracking().Include(d => d.Dumps).Where(d => d.RequestId != null && ids.Contains(d.RequestId.Value))
            .OrderBy(d => d.CreatedAt).ToListAsync(ct)).ToLookup(d => d.RequestId!.Value);
        var infos = (await Api.DownloadEndpoints.InfoAsync(db, attempts.SelectMany(a => a).ToList(), ct)).ToDictionary(i => i.Id);
        var editionIds = requests.Select(r => r.EditionId).ToList();
        var games = await db.Editions.AsNoTracking().Where(e => editionIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Game!.Name, e.Game.SourceId, e.Game.CoverUrl, Platform = e.Platform!.Key }).ToDictionaryAsync(e => e.Id, ct);
        var dumpIds = requests.Where(r => r.DumpId is not null).Select(r => r.DumpId!.Value).ToList();
        var dumps = await db.Dumps.AsNoTracking().Where(d => dumpIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return requests.Select(r => new RequestInfo(r.Id,
            new DumpRef(r.EditionId, games.TryGetValue(r.EditionId, out var game) ? game.Name : "A game no longer kept", [], r.EditionId),
            r.DumpId is { } d && dumps.TryGetValue(d, out var dump) ? new DumpRef(dump.Id, dump.Name, dump.Regions.Length == 0 ? [] : dump.Regions.Split(','), r.EditionId) : null,
            r.Regions.Length == 0 ? [] : r.Regions.Split(','),
            r.State, r.Message, attempts[r.Id].Select(a => infos[a.Id]).ToList(), r.CreatedAt, r.UpdatedAt, r.Paused, r.QueueOrder,
            games.ContainsKey(r.EditionId) ? Api.LibraryEndpoints.EditionCoverPath(r.EditionId) : null,
            games.TryGetValue(r.EditionId, out var on) ? new EditionRef(r.EditionId, on.SourceId, on.Platform) : null)).ToList();
    }
}
