using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Romdex.Client;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Index;
using Romdex.Contracts.Plugins.Metadata;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Catalogue;

/// <summary>A cover ready to serve.</summary>
public sealed record CachedCover(string Path, string ContentType, DateTime UpdatedAt);

/// <summary>
/// Covers and the names people know games by, found through the metadata plugins the first time each game is shown,
/// whether the library has it or not, and kept in the data folder's <c>art</c> folder. Pages only ever load covers
/// from the core, so the browser never contacts the sources. Each dump is looked up once, however many ask at once.
/// </summary>
public sealed class CoverCache(IServiceScopeFactory scopes, IHttpClientFactory clients, IOptions<RomdexOptions> options, ILogger<CoverCache> logger)
    : IDisposable
{
    public const string HttpClientName = "art";

    /// <summary>How long before a dump nothing was found for is looked up again, and one whose lookup failed.</summary>
    public static readonly TimeSpan NotFoundAgain = TimeSpan.FromDays(30);

    public static readonly TimeSpan FailedAgain = TimeSpan.FromDays(1);

    /// <summary>
    /// How many of a title's dumps are looked up for its cover: those the library has, then the one 1G1R prefers,
    /// then the rest. A source that knows one region of a game usually knows them all, so a few are enough.
    /// </summary>
    public const int MostDumps = 3;

    private readonly ConcurrentDictionary<Guid, Task<CachedCover?>> _titles = new();
    private readonly ConcurrentDictionary<Guid, Task<bool>> _dumps = new();
    private readonly CancellationTokenSource _stopping = new();

    private string Root => Path.Combine(options.Value.DataPath, "art");

    /// <summary>A title's cover, looking it up if it hasn't been. Null when no source has one.</summary>
    public async Task<CachedCover?> GetAsync(Guid titleId, CancellationToken ct)
    {
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            if (await CachedAsync(db, titleId, ct) is { } cached)
                return cached;
            if (!await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Metadata && p.Enabled, ct)
                || (await DueAsync(db, scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>(), titleId, ct)).Count == 0)
                return null;
        }
        // Not cancelled with a request, so a page that moves on doesn't waste what was found.
        return await _titles.GetOrAdd(titleId, FindOnceAsync).WaitAsync(ct);
    }

    /// <summary>Looks up one dump, unless it was lately. True when a cover was found. Throws <see cref="MetadataUnavailableException"/> when a source is busy.</summary>
    public Task<bool> LookUpAsync(Guid dumpId, CancellationToken ct) => _dumps.GetOrAdd(dumpId, id => LookUpOnceAsync(id, null)).WaitAsync(ct);

    /// <summary>
    /// Looks up the title's dumps again, as <see cref="LookUpTitleAsync"/> does, however long what's kept of them is good
    /// for, but for those looked up within <paramref name="lately"/>: what a source knows of a game can grow, and a dump's
    /// checksums can change with its DAT. What's kept stays where a lookup finds nothing or fails.
    /// </summary>
    public async Task CheckTitleAsync(Guid titleId, TimeSpan lately, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            var candidates = await CandidatesAsync(db, scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>(), titleId, ct);
            var since = DateTime.UtcNow - lately;
            var asked = AskedOf((await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct)).Select(p => p.Instance));
            var checkedLately = await db.DumpArt.AsNoTracking().Where(a => candidates.Contains(a.DumpId) && a.LookedUpAt > since && a.AskedOf == asked)
                .Select(a => a.DumpId).ToListAsync(ct);
            due = candidates.Except(checkedLately).ToList();
        }
        PluginHttp.Interactive.Value = true;
        try
        {
            foreach (var dumpId in due)
                await _dumps.GetOrAdd(dumpId, id => LookUpOnceAsync(id, lately)).WaitAsync(ct);
            if (due.Count > 0)
            {
                using var scope = scopes.CreateScope();
                if (await CachedAsync(scope.ServiceProvider.GetRequiredService<RomdexDbContext>(), titleId, ct) is null)
                    await BoxAsync(titleId, ct);
            }
        }
        catch (MetadataUnavailableException e)
        {
            logger.LogInformation("Couldn't look up a game again for now: {Message}", e.Message);
        }
    }

    /// <summary>
    /// Which metadata plugins a lookup asks, as they're set up: their order and settings. A dump looked up with others,
    /// such as before one was added, turned on or set up differently, isn't one looked up lately, so a game shown after
    /// asks them all again, the new one too; what each found before stays.
    /// </summary>
    public static string AskedOf(IEnumerable<PluginInstance> plugins) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join('\n', plugins.Select(p => $"{p.Id}:{p.SettingsJson}")))))[..16];

    /// <summary>What a picture of a game's box is called among its pictures, such as libretro's.</summary>
    public const string BoxKind = "box";

    /// <summary>
    /// A cover for a game no plugin knows the dumps of by their checksums: a picture of its box that a plugin finds by
    /// its name, such as libretro's, kept as the cover of the dump it's of, the best there is. Null when there's none.
    /// </summary>
    private async Task<CachedCover?> BoxAsync(Guid titleId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        var candidates = await CandidatesAsync(db, scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>(), titleId, ct);
        if (candidates.Count == 0)
            return null;
        var ids = new Dictionary<string, string>();
        var game = await GameDetailsCache.ImageQueryAsync(db, titleId, ids, ct);
        if (game is null)
            return null;
        foreach (var (instance, plugin) in await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct))
        {
            IReadOnlyList<GameImage> images;
            try
            {
                images = await plugin.ImagesAsync(game, ct);
            }
            catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("{Plugin} couldn't look for a game's box: {Message}", instance.Name, e.Message);
                continue;
            }
            if (images.FirstOrDefault(i => i.Kind == BoxKind) is not { } box)
                continue;
            var dumpId = candidates[0];
            var art = await db.DumpArt.FindAsync([dumpId], ct) ?? db.DumpArt.Add(new DumpArt { DumpId = dumpId, LookedUpAt = DateTime.UtcNow }).Entity;
            try
            {
                if (await DownloadAsync(dumpId, box.Url, art.CoverFile, ct) is not { } saved)
                    continue;
                art.CoverFile = saved;
            }
            catch (HttpRequestException e)
            {
                logger.LogInformation("Couldn't download a box from {Plugin}: {Message}", instance.Name, e.Message);
                continue;
            }
            await db.SaveChangesAsync(ct);
            return await CachedAsync(db, titleId, ct);
        }
        return null;
    }

    /// <summary>
    /// Looks up the title's dumps that haven't been lately, whether or not it has a cover, for what else the plugins
    /// say about them, such as the IDs its details are found by. Gives up for now when a source is busy.
    /// </summary>
    public async Task LookUpTitleAsync(Guid titleId, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        using (var scope = scopes.CreateScope())
            due = await DueAsync(scope.ServiceProvider.GetRequiredService<RomdexDbContext>(), scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>(), titleId, ct);
        PluginHttp.Interactive.Value = true;
        try
        {
            foreach (var dumpId in due)
                await LookUpAsync(dumpId, ct);
        }
        catch (MetadataUnavailableException e)
        {
            logger.LogInformation("Couldn't look up a game for now: {Message}", e.Message);
        }
    }

    /// <summary>A title's best art: that of a dump the library has, with a cover, if there is one.</summary>
    public static async Task<DumpArt?> BestAsync(RomdexDbContext db, Guid titleId, CancellationToken ct) =>
        await db.DumpArt.AsNoTracking()
            .Join(db.Dumps.Where(d => d.TitleId == titleId), a => a.DumpId, d => d.Id, (a, d) => new { Art = a, d.Id })
            .OrderByDescending(x => x.Art.CoverFile != null)
            .ThenByDescending(x => db.LibraryMatches.Any(m => m.DumpFile!.DumpId == x.Id))
            .Select(x => x.Art)
            .FirstOrDefaultAsync(ct);

    /// <summary>The IDs a game's details are found by, such as Wikipedia's article, which one game's versions share.</summary>
    public static readonly IReadOnlySet<string> DetailIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wikipedia", "wikidata", "igdb", "igdb-slug" };

    // What was kept, with what each answer adds: keys it didn't have, and new values for those it did, the first
    // answer to give each winning.
    private static string Joined(string kept, IEnumerable<IReadOnlyDictionary<string, string>?> answers)
    {
        Dictionary<string, string> joined;
        try
        {
            joined = JsonSerializer.Deserialize<Dictionary<string, string>>(kept) ?? [];
        }
        catch (JsonException)
        {
            joined = [];
        }
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var answer in answers)
            foreach (var (key, value) in answer ?? new Dictionary<string, string>())
                if (value.Length > 0 && given.Add(key))
                    joined[key] = value;
        return JsonSerializer.Serialize(joined);
    }

    /// <summary>Whether a dump's art was looked up lately enough not to ask again: a cover found, or a lookup lately.</summary>
    public static System.Linq.Expressions.Expression<Func<DumpArt, bool>> Fresh(DateTime now) =>
        a => a.Error == null ? a.CoverFile != null || a.LookedUpAt > now - NotFoundAgain : a.LookedUpAt > now - FailedAgain;

    private async Task<CachedCover?> CachedAsync(RomdexDbContext db, Guid titleId, CancellationToken ct)
    {
        if (await BestAsync(db, titleId, ct) is not { CoverFile: { } file } || CoverPath(file) is not { } path)
            return null;
        // When the picture last changed, not when it was last looked up, so browsers fetch it again only when it has.
        return new CachedCover(path, ContentType(file), File.GetLastWriteTimeUtc(path));
    }

    /// <summary>When the title's cover last changed, or null when it has none.</summary>
    public async Task<DateTime?> CoverChangedAsync(Guid titleId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return (await CachedAsync(scope.ServiceProvider.GetRequiredService<RomdexDbContext>(), titleId, ct))?.UpdatedAt;
    }

    // The title's dumps worth looking up that haven't been lately, best first.
    private static async Task<IReadOnlyList<Guid>> DueAsync(RomdexDbContext db, LibraryViewBuilder views, Guid titleId, CancellationToken ct)
    {
        var candidates = await CandidatesAsync(db, views, titleId, ct);
        var done = await db.DumpArt.AsNoTracking().Where(a => candidates.Contains(a.DumpId)).Where(Fresh(DateTime.UtcNow)).Select(a => a.DumpId).ToListAsync(ct);
        return candidates.Except(done).ToList();
    }

    // The title's dumps worth looking up, best first: those the library has, then the one 1G1R prefers, then the rest.
    private static async Task<List<Guid>> CandidatesAsync(RomdexDbContext db, LibraryViewBuilder views, Guid titleId, CancellationToken ct)
    {
        var systemId = await db.Titles.Where(t => t.Id == titleId).Select(t => (Guid?)t.SystemId).FirstOrDefaultAsync(ct);
        if (systemId is null || await views.GetAsync(systemId.Value, ct) is not { } view || !view.ById.TryGetValue(titleId, out var title))
            return [];
        return title.Dumps
            .OrderByDescending(d => d.Status == DumpStatus.Good)
            .ThenByDescending(d => d.Release == title.Preferred.Release)
            .ThenBy(d => d.Name, StringComparer.Ordinal)
            .Take(MostDumps).Select(d => d.Id).ToList();
    }

    private async Task<CachedCover?> FindOnceAsync(Guid titleId)
    {
        try
        {
            await Task.Yield();
            var ct = _stopping.Token;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            // Someone is waiting on these: they go ahead of background lookups under the sources' rate limits.
            PluginHttp.Interactive.Value = true;
            foreach (var dumpId in await DueAsync(db, scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>(), titleId, ct))
                if (await LookUpAsync(dumpId, ct))
                    break;
            return await CachedAsync(db, titleId, ct) ?? await BoxAsync(titleId, ct);
        }
        catch (MetadataUnavailableException e)
        {
            logger.LogInformation("Couldn't look up a cover for now: {Message}", e.Message);
            return null;
        }
        finally
        {
            _titles.TryRemove(titleId, out _);
        }
    }

    // Looks up a dump unless what's kept is fresh: by how long what was found is good for, or with `lately`, unless it
    // was looked up within that.
    private async Task<bool> LookUpOnceAsync(Guid dumpId, TimeSpan? lately)
    {
        try
        {
            await Task.Yield();
            var ct = _stopping.Token;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            var now = DateTime.UtcNow;
            var lookups = await scope.ServiceProvider.GetRequiredService<MetadataPlugins>().GetAllAsync(ct);
            var askedOf = AskedOf(lookups.Select(l => l.Instance));
            var kept = db.DumpArt.AsNoTracking().Where(a => a.DumpId == dumpId);
            if (lately is { } within
                    ? await kept.AnyAsync(a => a.LookedUpAt > now - within && a.AskedOf == askedOf, ct)
                    : await kept.Where(Fresh(now)).AnyAsync(ct))
                return false;
            var files = await db.DumpFiles.AsNoTracking().Where(f => f.DumpId == dumpId).OrderBy(f => f.Name).ToListAsync(ct);
            // A disc's first track says which disc it is; its sheet is only text.
            if (lookups.Count == 0 || (files.FirstOrDefault(f => !LibraryViewBuilder.IsSheet(f.Name)) ?? files.FirstOrDefault()) is not { } file)
                return false;

            var art = await db.DumpArt.FindAsync([dumpId], ct) ?? db.DumpArt.Add(new DumpArt { DumpId = dumpId }).Entity;
            art.LookedUpAt = DateTime.UtcNow;
            art.AskedOf = askedOf;
            var asked = new IndexDumpFile(file.Name, file.Size, file.Crc32, file.Md5, file.Sha1);
            // Every plugin is asked, in your order, and what each knows put together, the first to say each thing
            // winning: one that knows the dump by another name, or has no cover, doesn't keep the rest from adding
            // theirs, such as the IDs Hasheous links it by, which its details are found with. Once there's a cover and
            // such an ID, the rest aren't asked, sparing sources with allowances. One that fails, or is busy, is
            // passed over.
            var results = new List<DumpMetadata>();
            string? error = null;
            foreach (var (instance, lookup) in lookups)
            {
                try
                {
                    if (await lookup.LookUpAsync(asked, ct) is { } result)
                        results.Add(result);
                }
                catch (Exception e) when (e is HttpRequestException or MetadataUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogInformation("{Plugin} couldn't look up {File}: {Message}", instance.Name, file.Name, e.Message);
                    error ??= e.Message;
                }
                if (results.Any(r => r.CoverUrl is not null) && results.Any(r => r.Ids?.Keys.Any(DetailIds.Contains) == true))
                    break;
            }
            // What the lookups found joins what was kept, a key at a time; what none found, such as when a source is
            // down or doesn't know the dump by its checksums, stays as it was.
            art.Name = results.Select(r => r.Title).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? art.Name;
            art.Description = results.Select(r => r.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) ?? art.Description;
            art.IdsJson = Joined(art.IdsJson, results.Select(r => r.Ids));
            art.LinksJson = Joined(art.LinksJson, results.Select(r => r.Links));
            art.Error = results.Count == 0 ? error : null;
            var found = false;
            foreach (var cover in results.Select(r => r.CoverUrl).OfType<string>())
            {
                try
                {
                    if (await DownloadAsync(dumpId, cover, art.CoverFile, ct) is { } saved)
                    {
                        (art.CoverFile, found) = (saved, true);
                        break;
                    }
                }
                catch (HttpRequestException e)
                {
                    logger.LogInformation("Couldn't download a cover for {File}: {Message}", file.Name, e.Message);
                }
            }
            if (!found && art.CoverFile is not null && CoverPath(art.CoverFile) is not null)
                found = true;
            await db.SaveChangesAsync(ct);
            return found;
        }
        finally
        {
            _dumps.TryRemove(dumpId, out _);
        }
    }

    // Saves a cover as {dumpId}.{ext} in the art folder, in place of the one before; null when it isn't a picture. One
    // that's the same as the one before is left as it is, so its date says when the picture last changed.
    private async Task<string?> DownloadAsync(Guid dumpId, string url, string? before, CancellationToken ct)
    {
        using var response = await clients.CreateClient(HttpClientName).GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var extension = response.Content.Headers.ContentType?.MediaType switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            _ => null,
        };
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        // Hasheous says JPEG for what are PNGs: the file's own first bytes are what count.
        extension = bytes.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]) ? ".png"
            : bytes.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF]) ? ".jpg"
            : extension;
        if (extension is null)
            return null;
        Directory.CreateDirectory(Root);
        var name = dumpId.ToString("N") + extension;
        var path = Path.Combine(Root, name);
        if (!File.Exists(path) || !(await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(bytes))
            await File.WriteAllBytesAsync(path, bytes, ct);
        if (before is not null && before != name && CoverPath(before) is { } old)
            File.Delete(old);
        return name;
    }

    // Where a cover is kept, or null for a name that would leave the art folder.
    private string? CoverPath(string file) =>
        file == Path.GetFileName(file) && File.Exists(Path.Combine(Root, file)) ? Path.GetFullPath(Path.Combine(Root, file)) : null;

    private static string ContentType(string file) => Path.GetExtension(file) switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "image/jpeg",
    };

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}

/// <summary>
/// Looks up the games the library has ahead of time, so their covers are there before anyone opens them. One dump at
/// a time, each kept as it's done, so a lookup that stops, for a restart or a busy source, carries on where it left off
/// next time. Games the library hasn't are looked up when they're first shown (<see cref="CoverCache"/>).
/// </summary>
public sealed class ArtLookupTask(RomdexDbContext db, CoverCache covers, LibraryViewBuilder views, TaskFeed feed, ILogger<ArtLookupTask> logger)
    : ITaskHandler
{
    public const string TaskKind = "art-lookup";

    public string Kind => TaskKind;

    public string Title(string? payload) => "Looking up covers";

    /// <summary>Queues a lookup when a metadata plugin is on; there's nothing to do otherwise.</summary>
    public static async Task QueueIfUsefulAsync(RomdexDbContext db, TaskQueue queue, CancellationToken ct)
    {
        if (await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Metadata && p.Enabled, ct))
            await queue.EnqueueAsync(TaskKind, null, ct);
    }

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        if (!await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Metadata && p.Enabled, ct))
            return;

        // The dumps the library has whole, but not BIOS files, which have no covers.
        var owned = new List<Guid>();
        foreach (var view in await views.GetAllAsync(ct))
            owned.AddRange(view.Titles.SelectMany(t => t.Dumps).Where(d => d.Status == DumpStatus.Good).Select(d => d.Id));
        var done = await db.DumpArt.AsNoTracking().Where(CoverCache.Fresh(DateTime.UtcNow)).Select(a => a.DumpId).ToListAsync(ct);
        var todo = owned.Except(done).ToList();

        // Each game on Activity, by its dump's name.
        var rows = feed.Start(task);
        var names = new Dictionary<Guid, (string Name, Guid TitleId)>();
        foreach (var chunk in todo.Chunk(500))
            foreach (var dump in await db.Dumps.AsNoTracking().Where(d => chunk.Contains(d.Id)).Select(d => new { d.Id, d.Name, d.TitleId }).ToListAsync(ct))
                names[dump.Id] = (dump.Name, dump.TitleId);
        // One that's found shows its cover; asking for the others' would look them up out of turn.
        void Row(Guid id, TaskRowState state, string? detail = null)
        {
            if (names.TryGetValue(id, out var dump))
                rows.Put(id.ToString(), state, dump.Name, null, detail, $"titles/{dump.TitleId}",
                    state == TaskRowState.Done ? Api.CatalogueEndpoints.CoverPath(dump.TitleId) : null);
        }
        foreach (var id in todo)
            Row(id, TaskRowState.Waiting);

        var found = 0;
        for (var i = 0; i < todo.Count; i++)
        {
            progress.Report($"Looking up {i + 1:N0} of {todo.Count:N0}");
            Row(todo[i], TaskRowState.Working, "Looking up");
            try
            {
                if (await covers.LookUpAsync(todo[i], ct))
                {
                    found++;
                    Row(todo[i], TaskRowState.Done, "Found a cover");
                }
                else
                    Row(todo[i], TaskRowState.Skipped, "No cover found");
            }
            catch (MetadataUnavailableException e)
            {
                // Busy: this one and the rest wait for the next lookup.
                logger.LogInformation("Stopped looking up covers for now: {Message}", e.Message);
                for (var rest = i; rest < todo.Count; rest++)
                    Row(todo[rest], TaskRowState.Skipped, "Left for the next lookup: the metadata source is busy");
                break;
            }
        }
        progress.Report(todo.Count == 0 ? "Every game has been looked up" : $"Found {found:N0} cover{(found == 1 ? "" : "s")} for {todo.Count:N0} game{(todo.Count == 1 ? "" : "s")}");
    }
}
