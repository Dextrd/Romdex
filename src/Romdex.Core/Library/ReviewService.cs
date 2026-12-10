using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Downloads;
using DownloadState = Romdex.Core.Data.DownloadState;

namespace Romdex.Core.Library;

/// <summary>Why Review refused something, for the API to say.</summary>
public sealed class ReviewException(string message, bool notFound = false) : Exception(message)
{
    public bool NotFound { get; } = notFound;
}

/// <summary>
/// Review: what needs a person, sorted by what can be done about it, and the decisions people make there. A file with no
/// game, or whose hashes say it's another, waits under Matching; one linked to a game whose hashes no verifier knows,
/// under Unverified; one that can't be read, or a dump missing some of its files, under Corrupted. Files someone hid or
/// deferred are under none of them.
/// </summary>
public sealed class ReviewService(RomdexDbContext db, LibraryMatcher matcher, LibraryViews cache, LibraryViewBuilder views, DownloadService downloads,
    RequestService requests, LibraryIdentifier identifier)
{
    // ---- What's under each tab ----

    public async Task<ReviewSummary> SummarizeAsync(CancellationToken ct)
    {
        var (corrupted, noTool) = await UnreadableAsync(ct);
        var held = await db.Downloads.AsNoTracking().Where(d => d.State == DownloadState.NeedsReview && d.RequestId == null).Select(d => d.HeldFor).ToListAsync(ct);
        var failed = await db.Downloads.CountAsync(d => d.State == DownloadState.Failed && d.RequestId == null, ct)
            + await db.Requests.CountAsync(r => r.State == RequestState.Failed, ct);
        var incomplete = (await IncompleteAsync(ct)).Count;
        var deferred = await db.LibraryFiles.CountAsync(f => f.DeferredAt != null && f.HiddenAt == null, ct);
        var hidden = await db.LibraryFiles.CountAsync(f => f.HiddenAt != null, ct);
        // Matching, as its tab lists it: files with no game, or whose hashes disagree with it, and arrivals nothing knows.
        var games = await identifier.SummarizeAsync(ct);
        return new ReviewSummary(
            games.Unknown + games.Contradicted + held.Count(h => h == HoldReason.Unmatched),
            (await UnverifiedFilesAsync(ct)).Count,
            corrupted.Count + held.Count(h => h == HoldReason.Unreadable),
            incomplete + held.Count(h => h == HoldReason.Incomplete),
            failed + held.Count(h => h is HoldReason.NotAskedFor or HoldReason.Alternative or HoldReason.Unverified or HoldReason.WrongFormat or null),
            deferred,
            hidden,
            noTool.Count == 0 ? null : new ToolNotice(noTool.Count, noTool[0].Error!),
            await Plugins.IndexPlugins.AnyOnAsync(db, ct));
    }

    // Each tab's list sorts by: for files, path (the default), name, size or when it last changed; for dumps, name
    // (the default), system or how many files are missing; for fetches, when (newest first by default) or name.

    /// <summary>
    /// Files linked to a game whose hashes no verifier knows, by path, each with what a DAT knew it as before, if one
    /// did, and a verifier's dump of the game in its regions to fetch in its place; with every copy someone vouched for.
    /// </summary>
    public async Task<UnverifiedPage> UnverifiedAsync(int skip, int take, CancellationToken ct)
    {
        var all = await UnverifiedFilesAsync(ct);
        var page = all.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToList();
        var keys = page.Select(f => f.Key).Distinct().ToList();
        var linked = await identifier.LinkedAsync(keys, ct);
        var sizes = await db.LibraryFiles.AsNoTracking().Where(f => page.Select(p => p.Id).Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Size, ct);
        var past = (await db.PastMatches.AsNoTracking().Where(p => keys.Contains(p.Sha1)).ToListAsync(ct))
            .GroupBy(p => p.Sha1).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.LastMatchedAt).First());
        var still = await StillListedAsync(past.Values, ct);

        // A verifier's dump of each game in its regions: the one in the most of them, else any.
        var editionIds = linked.Values.Select(l => l.EditionId).Distinct().ToList();
        var dumps = (await (from l in db.DatLinks.AsNoTracking().Where(l => editionIds.Contains(l.EditionId))
                            join d in db.Dumps.AsNoTracking() on l.TitleId equals d.TitleId
                            where (d.Kinds & Catalogue.DumpKinds.Bios) == 0
                            select new { l.EditionId, d.Id, d.Name, d.Regions }).ToListAsync(ct))
            .ToLookup(d => d.EditionId);
        DumpRef? Replacement(Romdex.Client.LinkedGame game)
        {
            var wanted = game.DatRegions.Count > 0 ? game.DatRegions : game.Regions;
            var best = dumps[game.EditionId]
                .Select(d => (Dump: d, Regions: d.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries)))
                .Select(d => (d.Dump, Fit: d.Regions.Count(r => wanted.Contains(r, StringComparer.OrdinalIgnoreCase)
                    || LibraryIdentifier.CatalogueRegion(r) is { } of && wanted.Contains(of, StringComparer.Ordinal))))
                .Where(d => wanted.Count == 0 || d.Fit > 0)
                .OrderByDescending(d => d.Fit).ThenBy(d => d.Dump.Name, StringComparer.Ordinal).Select(d => d.Dump).FirstOrDefault();
            return best is null ? null : Ref(best.Id, best.Name, best.Regions, new Catalogue.LinkedEdition(game.EditionId, game.Name));
        }

        var items = page.Where(f => linked.ContainsKey(f.Key)).Select(f =>
        {
            var game = linked[f.Key];
            var was = past.GetValueOrDefault(f.Key);
            return new UnverifiedFile(f.Id, f.Path, sizes.GetValueOrDefault(f.Id), game, Api.CatalogueEndpoints.CatalogueCoverPath(game.CatalogueId),
                was is null ? null : new PastMatchInfo(was.SystemName, was.DumpName, was.FileName, was.DatVersion, was.LastMatchedAt, still.GetValueOrDefault((was.SystemName, was.DumpName))),
                Replacement(game));
        }).ToList();
        return new UnverifiedPage(items, all.Count, await VerifiedCopiesAsync(ct));
    }

    // Files linked to a game whose hashes no verifier knows and no one vouched for, not deferred: by path. None while no
    // verifier is on, as then nothing is verified. Not updates and DLC, which the verifiers' DATs seldom list.
    private async Task<List<LibraryIdentifier.FileFacts>> UnverifiedFilesAsync(CancellationToken ct)
    {
        if (!await Plugins.IndexPlugins.AnyOnAsync(db, ct))
            return [];
        var unchecked_ = (await db.CopyLinks.AsNoTracking().Where(l => l.Check == LinkCheck.Unchecked && l.Method != LinkMethod.Id).Select(l => l.Sha1).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        if (unchecked_.Count == 0)
            return [];
        var deferred = (await db.LibraryFiles.AsNoTracking().Where(f => f.DeferredAt != null).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        return (await identifier.FactsAsync(ct)).Where(f => unchecked_.Contains(f.Key) && !deferred.Contains(f.Id))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    // Every copy someone vouched for, newest first, with the files that have its hashes now.
    private async Task<List<VerifiedCopyInfo>> VerifiedCopiesAsync(CancellationToken ct)
    {
        var copies = await db.VerifiedCopies.AsNoTracking().OrderByDescending(v => v.VerifiedAt)
            .Select(v => new { v.Sha1, v.EditionId, Game = v.Edition!.Game!.Name, Platform = v.Edition.Platform!.Key, v.Regions, v.DatRegions, v.VerifiedBy, v.VerifiedAt })
            .ToListAsync(ct);
        var keys = copies.Select(c => c.Sha1).ToList();
        var paths = (await identifier.FactsAsync(ct)).Where(f => keys.Contains(f.Key)).ToLookup(f => f.Key, f => f.Path, StringComparer.Ordinal);
        return copies.Select(c => new VerifiedCopyInfo(c.Sha1, paths[c.Sha1].Order(StringComparer.Ordinal).ToList(), c.Game, c.Platform, c.EditionId,
            (c.DatRegions.Length > 0 ? c.DatRegions : c.Regions).Split(',', StringSplitOptions.RemoveEmptyEntries), c.VerifiedBy, c.VerifiedAt)).ToList();
    }

    /// <summary>Arrivals no request is for whose files match nothing, held for a look: newest first.</summary>
    public Task<List<DownloadInfo>> UnmatchedArrivalsAsync(CancellationToken ct) => HeldAsync(d => d.HeldFor == HoldReason.Unmatched, ct);

    public async Task<ReviewFilePage> CorruptedAsync(int skip, int take, CancellationToken ct, string? sort = null, bool descending = false) =>
        Page(Sort((await UnreadableAsync(ct)).Corrupted, sort, descending), skip, take, await HeldAsync(d => d.HeldFor == HoldReason.Unreadable, ct));

    private static List<ReviewFile> Sort(List<ReviewFile> files, string? sort, bool descending)
    {
        IEnumerable<ReviewFile> ordered = sort switch
        {
            "name" => files.OrderBy(f => Path.GetFileName(f.Entry ?? f.Path), StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal),
            "size" => files.OrderBy(f => f.Size).ThenBy(f => f.Path, StringComparer.Ordinal),
            "modified" => files.OrderBy(f => f.ModifiedAt).ThenBy(f => f.Path, StringComparer.Ordinal),
            _ => files.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Entry, StringComparer.Ordinal),
        };
        return (descending ? ordered.Reverse() : ordered).ToList();
    }

    /// <summary>Files someone deferred, or with <paramref name="hidden"/>, hid: one a file, newest decision first.</summary>
    public async Task<ReviewFilePage> DeferredAsync(bool hidden, int skip, int take, CancellationToken ct)
    {
        var files = db.LibraryFiles.AsNoTracking().Where(f => hidden ? f.HiddenAt != null : f.DeferredAt != null && f.HiddenAt == null);
        var total = await files.CountAsync(ct);
        var page = await files.OrderByDescending(f => hidden ? f.HiddenAt : f.DeferredAt).ThenBy(f => f.Path)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
        return new ReviewFilePage(page.Select(f => new ReviewFile(f.Id, f.Path, null, f.Size, null, null, f.ModifiedAt, null, null, f.Error, f.Failure, f.DeferredAt, f.HiddenAt)).ToList(),
            total, []);
    }

    public async Task<ReviewDumpPage> IncompletePageAsync(int skip, int take, CancellationToken ct, string? sort = null, bool descending = false)
    {
        IEnumerable<ReviewDump> ordered = sort switch
        {
            "system" => (await IncompleteAsync(ct)).OrderBy(d => d.Platform, StringComparer.Ordinal).ThenBy(d => d.Dump.Name, StringComparer.Ordinal),
            "missing" => (await IncompleteAsync(ct)).OrderBy(d => d.Missing.Count).ThenBy(d => d.Dump.Name, StringComparer.Ordinal),
            _ => (await IncompleteAsync(ct)).OrderBy(d => d.Dump.Name, StringComparer.Ordinal),
        };
        var all = (descending ? ordered.Reverse() : ordered).ToList();
        return new ReviewDumpPage(all.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToList(), all.Count,
            await HeldAsync(d => d.HeldFor == HoldReason.Incomplete, ct));
    }

    /// <summary>
    /// Requests that ran out of offers, and arrivals no request is for that failed or aren't what was asked for; each
    /// newest first, or by name.
    /// </summary>
    public async Task<CouldntFetchPage> CouldntFetchAsync(int skip, int take, CancellationToken ct, string? sort = null, bool descending = true)
    {
        var failed = db.Requests.AsNoTracking().Where(r => r.State == RequestState.Failed);
        var loose = Loose();
        var requestCount = await failed.CountAsync(ct);
        var total = requestCount + await loose.CountAsync(ct);
        var from = Math.Max(0, skip);
        var size = Math.Clamp(take, 1, 500);
        var page = await (descending ? failed.OrderByDescending(r => r.UpdatedAt) : failed.OrderBy(r => r.UpdatedAt)).Skip(from).Take(size).ToListAsync(ct);
        var infos = await requests.InfoAsync(page, ct);
        if (sort == "name")
            infos = (descending ? infos.OrderByDescending(r => r.Game.Name) : infos.OrderBy(r => r.Game.Name)).ToList();
        var rest = size - infos.Count;
        var ordered = sort == "name"
            ? descending ? loose.OrderByDescending(d => d.Name) : loose.OrderBy(d => d.Name)
            : descending ? loose.OrderByDescending(d => d.UpdatedAt) : loose.OrderBy(d => d.UpdatedAt);
        var arrivals = rest == 0 ? [] : await ordered.Skip(Math.Max(0, from - requestCount)).Take(rest).Include(d => d.Dumps).ToListAsync(ct);
        return new CouldntFetchPage(infos, await Api.DownloadEndpoints.InfoAsync(db, arrivals, ct), total);
    }

    // Arrivals no request is for that failed, or aren't what was asked for: a request's own wait with it.
    private IQueryable<Download> Loose() => db.Downloads.AsNoTracking().Where(d => d.RequestId == null && (d.State == DownloadState.Failed
        || d.State == DownloadState.NeedsReview && (d.HeldFor == HoldReason.NotAskedFor || d.HeldFor == HoldReason.Alternative || d.HeldFor == HoldReason.Unverified
            || d.HeldFor == HoldReason.WrongFormat || d.HeldFor == null)));

    private static ReviewFilePage Page(List<ReviewFile> all, int skip, int take, IReadOnlyList<DownloadInfo> arrivals) =>
        new(all.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToList(), all.Count, arrivals);

    private async Task<List<DownloadInfo>> HeldAsync(System.Linq.Expressions.Expression<Func<Download, bool>> held, CancellationToken ct)
    {
        var items = await db.Downloads.AsNoTracking().Where(d => d.State == DownloadState.NeedsReview && d.RequestId == null).Where(held)
            .OrderByDescending(d => d.UpdatedAt).Take(200).Include(d => d.Dumps).ToListAsync(ct);
        return await Api.DownloadEndpoints.InfoAsync(db, items, ct);
    }

    // The dumps past matches named that the DATs still list, by system and name.
    private async Task<Dictionary<(string, string), DumpRef>> StillListedAsync(IEnumerable<PastMatch> past, CancellationToken ct)
    {
        var names = past.Select(p => p.DumpName).Distinct().ToList();
        if (names.Count == 0)
            return [];
        var dumps = await db.Dumps.AsNoTracking().Where(d => names.Contains(d.Name))
            .Select(d => new { d.Id, d.Name, d.Regions, d.TitleId, System = db.Systems.First(s => s.Id == d.SystemId).Name }).ToListAsync(ct);
        var editions = await Catalogue.DatLinked.EditionsAsync(db, dumps.Select(d => d.TitleId), ct);
        return dumps.GroupBy(d => (d.System, d.Name)).ToDictionary(g => g.Key, g => Ref(g.First().Id, g.First().Name, g.First().Regions, editions.GetValueOrDefault(g.First().TitleId)));
    }

    // Dumps with a file of each name, which a file of that name likely is a copy of.
    private async Task<Dictionary<string, DumpRef>> LookalikesAsync(IEnumerable<string> fileNames, CancellationToken ct)
    {
        var names = fileNames.Distinct().ToList();
        if (names.Count == 0)
            return new(StringComparer.OrdinalIgnoreCase);
        var found = await db.DumpFiles.AsNoTracking().Where(f => names.Contains(f.Name))
            .Select(f => new { f.Name, f.Dump!.Id, DumpName = f.Dump.Name, f.Dump.Regions, f.Dump.TitleId }).ToListAsync(ct);
        var editions = await Catalogue.DatLinked.EditionsAsync(db, found.Select(f => f.TitleId), ct);
        return found.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Ref(g.First().Id, g.First().DumpName, g.First().Regions, editions.GetValueOrDefault(g.First().TitleId)), StringComparer.OrdinalIgnoreCase);
    }

    // Files that couldn't be read: those that are broken or can't be got at, and those waiting for a tool.
    private async Task<(List<ReviewFile> Corrupted, List<ReviewFile> NoTool)> UnreadableAsync(CancellationToken ct)
    {
        var files = await db.LibraryFiles.AsNoTracking().Where(f => f.Error != null && f.HiddenAt == null && f.DeferredAt == null)
            .OrderBy(f => f.Path).ToListAsync(ct);
        // What a damaged file's name suggests it was, as a dump's name or one of its files' names.
        var stems = files.Select(f => Path.GetFileNameWithoutExtension(f.Path)).Distinct().ToList();
        var named = await db.Dumps.AsNoTracking().Where(d => stems.Contains(d.Name)).Select(d => new { d.Id, d.Name, d.Regions, d.TitleId }).ToListAsync(ct);
        var editions = await Catalogue.DatLinked.EditionsAsync(db, named.Select(d => d.TitleId), ct);
        var byDumpName = named.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Ref(g.First().Id, g.First().Name, g.First().Regions, editions.GetValueOrDefault(g.First().TitleId)), StringComparer.OrdinalIgnoreCase);
        var byFileName = await LookalikesAsync(files.Select(f => Path.GetFileName(f.Path)), ct);

        var corrupted = new List<ReviewFile>();
        var noTool = new List<ReviewFile>();
        foreach (var f in files)
        {
            var looks = byDumpName.GetValueOrDefault(Path.GetFileNameWithoutExtension(f.Path)) ?? byFileName.GetValueOrDefault(Path.GetFileName(f.Path));
            var file = new ReviewFile(f.Id, f.Path, null, f.Size, null, null, f.ModifiedAt, looks, null, f.Error, f.Failure, null, null);
            (f.Failure == ReadFailure.NoTool ? noTool : corrupted).Add(file);
        }
        return (corrupted, noTool);
    }

    private async Task<List<ReviewDump>> IncompleteAsync(CancellationToken ct)
    {
        var incomplete = new List<(DumpView Dump, SystemView System)>();
        foreach (var system in await views.GetAllAsync(ct))
            incomplete.AddRange(system.Titles.SelectMany(t => t.Dumps).Concat(system.Bios).Where(d => d.Status == DumpStatus.Incomplete).Select(d => (d, system)));
        if (incomplete.Count == 0)
            return [];
        var ids = incomplete.Select(d => d.Dump.Id).ToList();
        var files = await db.DumpFiles.AsNoTracking().Where(f => ids.Contains(f.DumpId)).Select(f => new { f.Id, f.DumpId, f.Name }).ToListAsync(ct);
        var fileIds = files.Select(f => f.Id).ToList();
        var places = await db.LibraryMatches.AsNoTracking().Where(m => fileIds.Contains(m.DumpFileId))
            .Select(m => new { m.DumpFileId, m.Content!.LibraryFileId, m.Content.File!.Path, m.Content.Entry, m.Content.File.Container }).ToListAsync(ct);
        var titleIds = incomplete.Select(d => d.Dump.TitleId).Distinct().ToList();
        var editions = await Catalogue.DatLinked.EditionsAsync(db, titleIds, ct);

        var placesByFile = places.ToLookup(p => p.DumpFileId);
        return incomplete.Select(x =>
        {
            var own = files.Where(f => f.DumpId == x.Dump.Id).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
            var fromChd = own.Any(f => placesByFile[f.Id].Any(p => p.Container == Container.Chd));
            var missing = own.Where(f => !placesByFile[f.Id].Any() && !(fromChd && LibraryViewBuilder.IsSheet(f.Name))).Select(f => f.Name).ToList();
            var have = own.SelectMany(f => placesByFile[f.Id]).Select(p => new LibraryPlace(p.LibraryFileId, p.Path, p.Entry)).Distinct().ToList();
            var edition = editions.GetValueOrDefault(x.Dump.TitleId);
            return new ReviewDump(x.Dump.Ref with { EditionId = edition?.EditionId }, edition?.EditionId, edition?.Name ?? x.Dump.Name,
                Catalogue.SystemNames.Short(x.System.Summary.Name), missing, have);
        }).OrderBy(d => d.Platform, StringComparer.Ordinal).ThenBy(d => d.Dump.Name, StringComparer.Ordinal).ToList();
    }

    // ---- Decisions ----

    /// <summary>Takes a file off Review for now: it's still matched each time, so a DAT that adds it later finds it.</summary>
    public async Task DeferAsync(Guid fileId, CancellationToken ct)
    {
        var file = await UnderReviewAsync(fileId, ct);
        file.DeferredAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Hides a file: it stays in the folder, but it's never matched or listed again until it's put back.</summary>
    public async Task HideAsync(Guid fileId, CancellationToken ct)
    {
        var file = await UnderReviewAsync(fileId, ct);
        file.HiddenAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await matcher.MatchAsync(ct);
    }

    /// <summary>Puts a deferred or hidden file back: it's matched again, and listed if it still matches nothing.</summary>
    public async Task PutBackAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.LibraryFiles.FindAsync([fileId], ct) ?? throw new ReviewException("There's no such library file.", notFound: true);
        var wasHidden = file.HiddenAt is not null;
        file.DeferredAt = null;
        file.HiddenAt = null;
        await db.SaveChangesAsync(ct);
        if (wasHidden)
            await matcher.MatchAsync(ct);
    }

    /// <summary>Deletes a file under Review from the library, such as an unverified copy or a damaged archive.</summary>
    public async Task<Download> DeleteFileAsync(Guid fileId, CancellationToken ct)
    {
        var file = await UnderReviewAsync(fileId, ct);
        // A good copy a verifier knows is never deleted from here, whatever game it's matched to.
        if (file.Error is null && await db.LibraryContents.AnyAsync(c => c.LibraryFileId == fileId && c.Matches.Any(m => m.ManualMatchId == null), ct))
            throw new ReviewException("It matches a DAT, so it isn't Review's to delete: it's a verified copy.");
        var item = await downloads.DeleteFromLibraryAsync(file, ct);
        await matcher.MatchAsync(ct);
        return item;
    }

    /// <summary>Keeps an incomplete dump as it is: it counts as whole while only the files it's missing now are.</summary>
    public async Task KeepIncompleteAsync(Guid dumpId, CancellationToken ct)
    {
        var dump = (await IncompleteAsync(ct)).FirstOrDefault(d => d.Dump.Id == dumpId)
            ?? throw new ReviewException("It isn't an incomplete dump: the library has all of it, or none.");
        await db.KeptIncompletes.Where(k => k.DumpId == dumpId).ExecuteDeleteAsync(ct);
        db.KeptIncompletes.Add(new KeptIncomplete { DumpId = dumpId, Missing = string.Join('|', dump.Missing) });
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
    }

    public async Task UnkeepIncompleteAsync(Guid dumpId, CancellationToken ct)
    {
        if (await db.KeptIncompletes.Where(k => k.DumpId == dumpId).ExecuteDeleteAsync(ct) == 0)
            throw new ReviewException("That dump isn't kept as it is.", notFound: true);
        cache.Invalidate();
    }

    /// <summary>
    /// Deletes what the library has of an incomplete dump. Only files that hold nothing but this dump go: an archive
    /// with another game in it, or a track another region's whole dump uses too, is refused.
    /// </summary>
    public async Task<IReadOnlyList<Download>> DeleteIncompleteAsync(Guid dumpId, CancellationToken ct)
    {
        var dump = (await IncompleteAsync(ct)).FirstOrDefault(d => d.Dump.Id == dumpId)
            ?? throw new ReviewException("It isn't an incomplete dump: the library has all of it, or none.");
        var dumpFileIds = await db.DumpFiles.Where(f => f.DumpId == dumpId).Select(f => f.Id).ToListAsync(ct);
        var fileIds = dump.Have.Select(p => p.FileId).Distinct().ToList();
        var shared = await db.LibraryMatches.AsNoTracking()
            .Where(m => fileIds.Contains(m.Content!.LibraryFileId) && !dumpFileIds.Contains(m.DumpFileId))
            .Select(m => m.Content!.File!.Path).Distinct().ToListAsync(ct);
        if (shared.Count > 0)
            throw new ReviewException($"{string.Join(", ", shared)} {(shared.Count == 1 ? "holds" : "hold")} other dumps too, so nothing was deleted.");
        var deleted = new List<Download>();
        foreach (var id in fileIds)
            if (await db.LibraryFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is { } file)
                deleted.Add(await downloads.DeleteFromLibraryAsync(file, ct));
        await matcher.MatchAsync(ct);
        return deleted;
    }

    // A file Review deals with: one that couldn't be read, holds something the DATs match to nothing, or has no game
    // a verifier confirms.
    private async Task<LibraryFile> UnderReviewAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.LibraryFiles.FindAsync([fileId], ct) ?? throw new ReviewException("There's no such library file.", notFound: true);
        if (file.Error is null && !await db.LibraryContents.AnyAsync(c => c.LibraryFileId == fileId && !c.Matches.Any(m => m.ManualMatchId == null), ct)
            && await identifier.KeyAsync(fileId, ct) is { } key && await db.CopyLinks.AnyAsync(l => l.Sha1 == key && l.Check == LinkCheck.Confirmed, ct))
            throw new ReviewException("A verifier confirms its game, so there's nothing to review.");
        return file;
    }

    private static DumpRef Ref(Guid id, string name, string regions, Catalogue.LinkedEdition? edition) =>
        new(id, name, regions.Length == 0 ? [] : regions.Split(','), edition?.EditionId);
}
