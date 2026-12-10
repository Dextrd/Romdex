using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Access;
using Romdex.Core.Plugins;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Play;
using Romdex.Core.Tasks;

namespace Romdex.Core.Api;

/// <summary>The catalogue of games and its games on each platform, everyone's 1G1R preferences, a platform's BIOS, and updating the verifiers.</summary>
public static class CatalogueEndpoints
{
    public static RouteGroupBuilder MapCatalogueEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/preferences", async (Preferences preferences, CancellationToken ct) => await preferences.GetDefaultAsync(ct))
            .WithTags("Catalogue").WithName("GetDefaultPreferences").WithSummary("The 1G1R preferences of every system without its own.");
        api.MapPut("/preferences", async (SystemPreferences body, Preferences preferences, CancellationToken ct) =>
            {
                if (Preferences.Validate(body) is { Count: > 0 } errors)
                    return Results.ValidationProblem(errors);
                await preferences.SaveDefaultAsync(body, ct);
                return Results.Ok(body);
            })
            .RequireScope(Scopes.Download).WithTags("Catalogue").WithName("SetDefaultPreferences")
            .WithSummary("Sets the 1G1R preferences every system without its own follows.")
            .Produces<SystemPreferences>().ProducesValidationProblem();

        api.MapGet("/platforms/{key}/bios", async (string key, LibraryViewBuilder views, RomdexDbContext db, PlayService play, CancellationToken ct) =>
            {
                if (KnownSystems.All.FirstOrDefault(s => string.Equals(s.Short, key, StringComparison.OrdinalIgnoreCase)) is not { } platform)
                    return Results.Ok(new BiosList([]));
                // What the verifiers' DATs list, where there are some.
                var systems = (await db.Systems.AsNoTracking().Where(s => s.BiosForId == null).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
                    .Where(s => KnownSystems.Find(s.Name) == platform).ToList();
                var bios = new List<DumpView>();
                foreach (var system in systems)
                    if (await views.GetAsync(system.Id, ct) is { } view)
                        bios.AddRange(view.Bios);
                var ordered = bios.DistinctBy(d => d.Id).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase);
                // What emulators look for by name, with the library's file of each name.
                var named = new List<BiosFile>();
                foreach (var name in PlatformFiles.Of(platform.Short).Bios ?? [])
                {
                    var exact = name.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
                    named.Add(new BiosFile(name, await db.LibraryFiles.AsNoTracking()
                        .Where(f => f.HiddenAt == null && (EF.Functions.Like(f.Path, exact, @"\") || EF.Functions.Like(f.Path, "%/" + exact, @"\")))
                        .OrderBy(f => f.Path).Select(f => f.Path).FirstOrDefaultAsync(ct)));
                }
                return Results.Ok(new BiosList(await DumpInfosAsync(db, ordered, null, ct), await play.BiosNeedAsync(platform, ct), named));
            })
            .WithTags("Library").WithName("ListPlatformBios")
            .WithSummary("A platform's BIOS and firmware files: those its verifiers' DATs list, those emulators look for by name, with the library's "
                         + "file of each, and the BIOS its emulator in the browser looks for, by its checksum. None needs a verifier.")
            .Produces<BiosList>();

        api.MapPost("/covers/status", async (string[] urls, RomdexDbContext db, CoverCache covers) =>
            {
                // Each is looked for at once, and those still on their way after a moment are pending. An edition's
                // cover is the catalogue's, ready at once, or else a metadata plugin's for one of its DAT titles.
                var asked = urls.Distinct().Take(500).Select(url => (Url: url, Match: EditionCoverUrl.Match(url))).ToList();
                var finding = new Dictionary<string, Task<bool>>();
                foreach (var (url, match) in asked.Where(a => a.Match.Success))
                    finding[url] = EditionCoverFoundAsync(Guid.Parse(match.Groups[1].Value), db, covers);
                await Task.WhenAny(Task.WhenAll(finding.Values), Task.Delay(CoverStatusPatience));
                return asked.ToDictionary(a => a.Url, a => !finding.TryGetValue(a.Url, out var found) ? "none"
                    : !found.IsCompleted ? "pending"
                    : found.IsCompletedSuccessfully && found.Result ? "ready" : "none");
            })
            .WithTags("Library").WithName("GetCoverStatus")
            .WithSummary("For covers that answered 503, which are ready now, which there are none of, and which are still pending, by URL. "
                         + "One request for a page of them, rather than one each.");

        api.MapPost("/verifiers/update", async (TaskQueue queue, TaskTitles titles, CancellationToken ct) =>
                titles.ToInfo(await queue.EnqueueAsync(CatalogueRefreshTask.TaskKind, null, ct)))
            .RequireScope(Scopes.Scan).WithTags("Catalogue").WithName("UpdateVerifiers")
            .WithSummary("Fetches new DATs where a verifier plugin can, and imports every DAT that changed. Asking while one is queued returns that one.");
        api.MapPost("/catalogue/update", async (TaskQueue queue, TaskTitles titles, CancellationToken ct) =>
                titles.ToInfo(await queue.EnqueueAsync(CatalogueGamesRefreshTask.TaskKind, CatalogueGamesRefreshTask.All, ct)))
            .RequireScope(Scopes.Scan).WithTags("Catalogue").WithName("UpdateCatalogue")
            .WithSummary("Looks every kept game up again in the catalogue, for new releases, names and covers. It happens by itself for each "
                         + "game every 30 days. Asking while one is queued returns that one.");
        api.MapGet("/catalogue/games", async (RomdexDbContext db, CataloguePlugins plugins, CancellationToken ct) =>
                new CatalogueOfGames(
                    (await plugins.GetActiveAsync(ct))?.Instance.Name,
                    await db.Games.CountAsync(ct),
                    await db.PlatformSources.Select(s => s.PlatformId).Distinct().CountAsync(ct)))
            .WithTags("Catalogue").WithName("GetCatalogueOfGames")
            .WithSummary("The catalogue of games in use, which is asked live, how many games Romdex keeps from it (those something of yours "
                         + "points to), and how many of Romdex's platforms it has.");

        api.MapGet("/catalogue/games/search", async (string q, string? platform, int? limit, CatalogueGames games, LibraryEditions editions, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(q))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Say what to look for."] });
                try
                {
                    if (await games.SearchAsync(q.Trim(), platform, Math.Clamp(limit ?? 20, 1, 100), ct) is not { } found)
                        return Results.Problem("No catalogue plugin is on.", statusCode: StatusCodes.Status409Conflict);
                    var have = await editions.HaveAsync(found.Select(f => f.KeptId).OfType<Guid>().ToList(), ct);
                    return Results.Ok(found.Select(f => ToResult(f, f.KeptId is { } kept ? have.GetValueOrDefault(kept) : null)).ToList());
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .WithTags("Catalogue").WithName("SearchCatalogueOfGames")
            .WithSummary("Searches the catalogue of games live, such as IGDB, for games named like q, on one of Romdex's platforms by its short name "
                         + "(such as PS2) or any, each with the platforms you have it on. Nothing found is kept. 409 when no catalogue plugin is on, 503 "
                         + "when it can't answer for now.")
            .Produces<List<CatalogueGameResult>>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/editions/{id:guid}/dumps", async (Guid id, EditionDumps dumps, CancellationToken ct) =>
                await dumps.ListAsync(id, ct) is { } list ? Results.Ok(list) : Results.NotFound())
            .WithTags("Catalogue").WithName("ListEditionDumps")
            .WithSummary("A game on one platform, as the verifiers and the catalogue know it: the DATs' dumps of it, with their own regions and "
                         + "whether you have each, and the catalogue's releases, for where no DAT has it. 404 when there's no such edition.")
            .Produces<EditionDumpList>().Produces(StatusCodes.Status404NotFound);

        api.MapGet("/catalogue/migration", async (CatalogueMigration migration, CancellationToken ct) =>
                await migration.SummaryAsync(ct) is { } summary ? Results.Ok(summary) : Results.NoContent())
            .WithTags("Catalogue").WithName("GetCatalogueMigration")
            .WithSummary("What moving wishlists, stars, ignores and preferences kept by DAT title onto the catalogue's games did, once it's done: "
                         + "what couldn't be moved, and where two things became one. 204 before it's done.")
            .Produces<CatalogueMigrationSummary>().Produces(StatusCodes.Status204NoContent);

        api.MapGet("/catalogue/platforms", async (RomdexDbContext db, CatalogueGames games, CancellationToken ct) =>
            {
                if (await games.PluginAsync(ct) is not { } plugin)
                    return Results.Ok(new List<CataloguePlatformInfo>());
                try
                {
                    await games.PairPlatformsAsync(plugin, ct);
                }
                catch (CatalogueUnavailableException)
                {
                    // Those paired before, if any.
                }
                var platforms = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == plugin.Scheme)
                    .Select(s => new { s.Platform!.Key, s.Platform.Name }).Distinct().ToListAsync(ct);
                return Results.Ok(platforms.Select(p => new CataloguePlatformInfo(p.Key, p.Name)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            })
            .WithTags("Catalogue").WithName("ListCataloguePlatforms")
            .WithSummary("Romdex's platforms the catalogue of games has: what searching it can be narrowed to. Empty when no catalogue plugin is on.")
            .Produces<List<CataloguePlatformInfo>>();

        api.MapGet("/catalogue/games/{id}/platforms/{platform}", async (string id, string platform, HttpContext http, GamePages pages, Marks.MarkService marks,
                CancellationToken ct) =>
            {
                try
                {
                    return await pages.GetAsync(id, platform, ct) is { } page ? Results.Ok(await pages.ForAsync(page, Caller.Of(http).UserId, marks, ct)) : Results.NotFound();
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .WithTags("Catalogue").WithName("GetCatalogueGamePage")
            .WithSummary("A game on one platform, by the catalogue's ID for it and the platform's short name, whether or not you have it: what the "
                         + "catalogue says of it, the verifiers' dumps of it, and your copies. A game Romdex doesn't keep is looked up live and not kept. "
                         + "404 when there's no such game or it isn't on the platform, 503 when the catalogue can't answer for now.")
            .Produces<CatalogueGamePage>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/editions/{id:guid}", async (Guid id, HttpContext http, GamePages pages, Marks.MarkService marks, CancellationToken ct) =>
                await pages.GetAsync(id, ct) is { } page ? Results.Ok(await pages.ForAsync(page, Caller.Of(http).UserId, marks, ct)) : Results.NotFound())
            .WithTags("Catalogue").WithName("GetEditionPage")
            .WithSummary("A game Romdex keeps, on one platform, by Romdex's ID for it there: as GET /catalogue/games/{id}/platforms/{platform} gives it. "
                         + "404 when there's no such edition.")
            .Produces<CatalogueGamePage>().Produces(StatusCodes.Status404NotFound);

        var game = api.MapGroup("/catalogue/games/{id}/platforms/{platform}").WithTags("Catalogue");

        game.MapPut("/mark", async (string id, string platform, SetMark body, HttpContext http, CatalogueGames games, Marks.MarkService marks,
                RomdexDbContext db, CancellationToken ct) =>
            {
                if (Caller.Of(http).UserId is not { } user)
                    return Results.Problem("Stars and ratings belong to a user, and this key doesn't: make a new one.", statusCode: StatusCodes.Status403Forbidden);
                if (body.Rating is < 0 or > 5)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["rating"] = ["A rating is 1 to 5, or 0 to take it away."] });
                try
                {
                    if (await games.EditionAsync(id, platform, ct) is not { } editionId)
                        return Results.NotFound();
                    var gameId = await db.Editions.Where(e => e.Id == editionId).Select(e => e.GameId).FirstAsync(ct);
                    var (starred, rating) = await marks.SetEditionAsync(user, editionId, gameId, body, ct);
                    return Results.Ok(new EditionMark(starred, rating));
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .RequireScope(Scopes.Read).WithName("MarkCatalogueGame")
            .WithSummary("Star or unstar a game on a platform, or rate it 1 to 5 (0 takes the rating away), keeping the game. What's left out stays as "
                         + "it was. The star and rating are the game's, for all its platforms, or with each platform rated separately "
                         + "(PUT /marks/settings), the platform's alone. 404 when there's no such game on the platform, 503 when the catalogue can't "
                         + "answer for now.")
            .Produces<EditionMark>().Produces(StatusCodes.Status404NotFound).ProducesValidationProblem();

        game.MapPost("/get", async (string id, string platform, GetEdition? body, CatalogueGames games, Downloads.RequestService requests, CancellationToken ct) =>
            {
                try
                {
                    if (await games.EditionAsync(id, platform, ct) is not { } editionId
                        || await requests.StartEditionAsync(editionId, body?.DumpId, body?.Region, body?.Replaces, ct, body?.Only == true) is not { } started)
                        return Results.NotFound();
                    var infos = await requests.InfoAsync(started.Requests, ct);
                    var problems = started.Problems.Concat(infos.Where(r => r.State == RequestState.Failed).Select(r => r.Message ?? "")).ToList();
                    return Results.Ok(new GetResult(infos.SelectMany(r => r.Attempts).FirstOrDefault(), problems, infos));
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .RequireScope(Scopes.Download).WithName("GetCatalogueGame")
            .WithSummary("Gets a game on a platform, keeping it: as POST /editions/{id}/get. 404 when there's no such game on the platform, 503 when the "
                         + "catalogue can't answer for now.")
            .Produces<GetResult>().Produces(StatusCodes.Status404NotFound);

        game.MapPost("/add-ons/get", async (string id, string platform, GetAddOn body, GamePages pages, Downloads.RequestService requests, CancellationToken ct) =>
            {
                try
                {
                    if (await pages.AddOnEditionAsync(id, platform, body.Source, body.SourceId, ct) is not { } editionId
                        || await requests.StartEditionAsync(editionId, null, null, null, ct) is not { } started)
                        return Results.NotFound();
                    var infos = await requests.InfoAsync(started.Requests, ct);
                    var problems = started.Problems.Concat(infos.Where(r => r.State == RequestState.Failed).Select(r => r.Message ?? "")).ToList();
                    return Results.Ok(new GetResult(infos.SelectMany(r => r.Attempts).FirstOrDefault(), problems, infos));
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .RequireScope(Scopes.Download).WithName("GetCatalogueAddOn")
            .WithSummary("Gets one of a game's updates or DLC on a platform, by the ID the catalogue that lists it has for it, keeping the game and "
                         + "filling it in: as POST /editions/{id}/get for the add-on. 404 when there's no such game, or no such add-on of it there, "
                         + "503 when the catalogue can't answer for now.")
            .Produces<GetResult>().Produces(StatusCodes.Status404NotFound);

        game.MapPost("/ignore", (string id, string platform, CatalogueGames games, RomdexDbContext db, CancellationToken ct) =>
                IgnoreEditionAsync(id, platform, true, games, db, ct))
            .RequireScope(Scopes.Download).WithName("IgnoreCatalogueGame")
            .WithSummary("Never want the game on the platform, keeping it: Get on everything you wish for leaves it out. Doing it again changes nothing.")
            .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound);

        game.MapDelete("/ignore", (string id, string platform, CatalogueGames games, RomdexDbContext db, CancellationToken ct) =>
                IgnoreEditionAsync(id, platform, false, games, db, ct))
            .RequireScope(Scopes.Download).WithName("UnignoreCatalogueGame").WithSummary("Want the game on the platform again.")
            .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound);

        game.MapGet("/about", async (string id, string platform, bool? partial, GamePages pages, GameDetailsCache details, CancellationToken ct) =>
            {
                try
                {
                    return await pages.AboutAsync(id, platform, ct) is { } about
                        ? Results.Ok(await details.GetSoFarAsync(about, partial == true ? AboutPatience : TimeSpan.FromMinutes(2), ct))
                        : Results.NotFound();
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .WithName("GetCatalogueGameInfo")
            .WithSummary("What a game on a platform is, from the metadata plugins, by the catalogue's IDs for it and its DAT titles' dumps: what it's "
                         + "about, when it came out, who made it, its reviews, age ratings and pictures. As GET /titles/{id}/about, with partial=true "
                         + "for what's been found so far, marked loading. 404 when there's no such game on the platform.")
            .Produces<GameInfo>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/about/{key:guid}/images/{index:int}", async (Guid key, int index, HttpContext http, RomdexDbContext db, GameImages images, CancellationToken ct) =>
            {
                if (await GameDetailsCache.ImageAsync(db, key, index, ct) is not { } image || await images.GetAsync(image.Url, ct) is not { } found)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=604800";
                return Results.File(found.Path, found.ContentType);
            })
            .WithTags("Catalogue").WithName("GetAboutImage")
            .WithSummary("One of the pictures of a game on a platform listed with what it is (about): fetched the first time it's asked for, then kept.")
            .Produces(StatusCodes.Status200OK, contentType: "image/png").Produces(StatusCodes.Status404NotFound);

        api.MapGet("/catalogue/games/{id}/cover", async (string id, HttpContext http, CatalogueGames games, GameImages images, CancellationToken ct) =>
            {
                string? url;
                try
                {
                    url = await games.CoverUrlAsync(id, ct);
                }
                catch (CatalogueUnavailableException)
                {
                    http.Response.Headers.RetryAfter = "30";
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
                if (url is null || await images.GetAsync(url, ct) is not { } found)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=0, stale-while-revalidate=604800";
                return Results.File(found.Path, found.ContentType, lastModified: found.UpdatedAt,
                    entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{found.UpdatedAt.Ticks:x}\""));
            })
            .WithTags("Catalogue").WithName("GetCatalogueGameCover")
            .WithSummary("A game's cover from the catalogue of games, such as IGDB's, whether or not you have it. Fetched the first time it's asked "
                         + "for, then kept. 404 when it has none, 503 when the catalogue can't answer for now.")
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg").Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/catalogue/games/{id}", async (string id, CatalogueGames games, CancellationToken ct) =>
            {
                try
                {
                    return await games.LookUpAsync(id, ct) is { } found ? Results.Ok(ToResult(found)) : Results.NotFound();
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .WithTags("Catalogue").WithName("LookUpCatalogueGame")
            .WithSummary("One game in the catalogue of games, by the catalogue's ID for it, looked up live and not kept. 404 when the catalogue "
                         + "doesn't have it or none is on, 503 when it can't answer for now.")
            .Produces<CatalogueGameResult>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return api;
    }

    private static async Task<IResult> IgnoreEditionAsync(string id, string platform, bool ignore, CatalogueGames games, RomdexDbContext db, CancellationToken ct)
    {
        try
        {
            if (await games.EditionAsync(id, platform, ct) is not { } editionId)
                return Results.NotFound();
            var at = ignore ? DateTime.UtcNow : (DateTime?)null;
            await db.Editions.Where(e => e.Id == editionId && (e.IgnoredAt == null) == ignore).ExecuteUpdateAsync(s => s.SetProperty(e => e.IgnoredAt, at), ct);
            return Results.NoContent();
        }
        catch (CatalogueUnavailableException e)
        {
            return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>Where a catalogue game's cover is, relative to the app's base, by the catalogue's ID for it.</summary>
    public static string CatalogueCoverPath(string id) => $"api/v1/catalogue/games/{Uri.EscapeDataString(id)}/cover";

    private static CatalogueGameResult ToResult(FoundGame found) => ToResult(found, null);

    private static CatalogueGameResult ToResult(FoundGame found, IReadOnlyList<string>? have) => new(
        found.Game.Id, found.Game.Name, found.Game.Kind.ToString(), found.Platforms,
        found.Game.Releases.Where(r => r.Date is not null).Select(r => r.Date!).Order(StringComparer.Ordinal).FirstOrDefault(),
        (found.Game.OtherNames ?? []).Select(n => n.Name).ToList(),
        found.Game.Releases.Select(r => new CatalogueGameRelease(r.PlatformId, r.Region, r.Date, r.Status.ToString(), found.PlatformOf?.GetValueOrDefault(r.PlatformId))).ToList(),
        found.KeptId, CatalogueGames.SafeCover(found.Game.Cover) is null ? null : CatalogueCoverPath(found.Game.Id), have ?? []);

    // How long the status waits for the covers it's asked about.
    private static readonly TimeSpan CoverStatusPatience = TimeSpan.FromMilliseconds(250);

    // How long a game's page waits for its details before it's given what's been found so far.
    private static readonly TimeSpan AboutPatience = TimeSpan.FromSeconds(1);

    private static readonly System.Text.RegularExpressions.Regex EditionCoverUrl =
        new(@"editions/([0-9a-fA-F-]{36})/cover", System.Text.RegularExpressions.RegexOptions.Compiled);

    // Whether an edition has a cover: the catalogue's, or a metadata plugin's for one of the DAT titles that are it, or
    // for the library's copies of it or by its name.
    // The database is read before the first await, so each is read in turn though they're looked for side by side.
    private static async Task<bool> EditionCoverFoundAsync(Guid editionId, RomdexDbContext db, CoverCache covers)
    {
        var edition = db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new { e.Game!.CoverUrl, Titles = db.DatLinks.Where(l => l.EditionId == e.Id).Select(l => l.TitleId).ToList() })
            .FirstOrDefault();
        if (edition is null)
            return false;
        if (edition.CoverUrl is not null)
            return true;
        foreach (var titleId in edition.Titles)
            if (await covers.GetAsync(titleId, CancellationToken.None) is not null)
                return true;
        return await covers.GetEditionAsync(editionId, CancellationToken.None) is not null;
    }

    /// <summary>Dumps with their files, hashes and library places, in the order given.</summary>
    public static async Task<IReadOnlyList<DumpInfo>> DumpInfosAsync(RomdexDbContext db, IEnumerable<DumpView> dumps, IReadOnlySet<Guid>? preferred, CancellationToken ct)
    {
        var list = dumps.ToList();
        var ids = list.Select(d => d.Id).ToList();
        var files = await db.DumpFiles.AsNoTracking().Where(f => ids.Contains(f.DumpId)).ToListAsync(ct);
        var fileIds = files.Select(f => f.Id).ToList();
        var places = (await db.LibraryMatches.AsNoTracking().Where(m => fileIds.Contains(m.DumpFileId))
                .Select(m => new { m.DumpFileId, m.Content!.LibraryFileId, m.Content.File!.Path, m.Content.Entry, m.ManualMatchId })
                .ToListAsync(ct))
            .ToLookup(m => m.DumpFileId, m => new LibraryPlace(m.LibraryFileId, m.Path, m.Entry, m.ManualMatchId));
        var of = await db.Dumps.AsNoTracking().Where(d => ids.Contains(d.Id))
            .Join(db.Systems.AsNoTracking(), d => d.SystemId, s => s.Id, (d, s) => new { d.Id, d.Serial, s.Source })
            .ToDictionaryAsync(d => d.Id, ct);
        var byDump = files.ToLookup(f => f.DumpId);
        return list.Select(d => new DumpInfo(d.Id, d.Name, of.GetValueOrDefault(d.Id)?.Serial, d.Regions, d.Languages, DumpKindNames.FromFlags(d.Kinds), d.Disc, d.Status,
                preferred?.Contains(d.Id) ?? false, d.Hidden,
                byDump[d.Id].OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => new DumpFileInfo(f.Name, f.Size, f.Crc32, f.Md5, f.Sha1, places[f.Id].ToList())).ToList(), d.Tier, of.GetValueOrDefault(d.Id)?.Source))
            .ToList();
    }
}
