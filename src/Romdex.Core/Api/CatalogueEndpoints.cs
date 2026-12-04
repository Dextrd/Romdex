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

/// <summary>Systems and titles with where each stands, 1G1R preferences, and what's ignored.</summary>
public static class CatalogueEndpoints
{
    public static RouteGroupBuilder MapCatalogueEndpoints(this RouteGroupBuilder api)
    {
        var systems = api.MapGroup("/systems").WithTags("Catalogue");

        systems.MapGet("", async (LibraryViewBuilder views, CancellationToken ct) =>
                (await views.GetAllAsync(ct)).Select(v => v.Summary).ToList())
            .WithName("ListSystems").WithSummary("Every system with how much of it is owned, after 1G1R, and its DAT's version.");

        systems.MapGet("/{id:guid}", async (Guid id, LibraryViewBuilder views, CancellationToken ct) =>
                await views.GetAsync(id, ct) is { } view ? Results.Ok(view.Summary) : Results.NotFound())
            .WithName("GetSystem")
            .WithSummary("A system: its DAT, and how much of it the library has, after its 1G1R preferences.")
            .Produces<SystemSummary>().Produces(StatusCodes.Status404NotFound);

        systems.MapGet("/{id:guid}/art", async (Guid id, HttpContext http, RomdexDbContext db, SystemArt art, CancellationToken ct) =>
            {
                if (await db.Systems.AsNoTracking().Where(s => s.Id == id).Select(s => s.Name).FirstOrDefaultAsync(ct) is not { } name
                    || await art.GetAsync(name, ct) is not { } path)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=604800";
                return Results.File(path, "image/png", lastModified: File.GetLastWriteTimeUtc(path));
            })
            .WithName("GetSystemArt")
            .WithSummary("A picture of the system: libretro's drawing of the console, from RetroArch's Systematic theme (CC BY 4.0), fetched the first time "
                         + "it's asked for, then kept. 404 when libretro has none.")
            .Produces(StatusCodes.Status200OK, contentType: "image/png").Produces(StatusCodes.Status404NotFound);

        systems.MapGet("/{id:guid}/titles", async (Guid id, LibraryViewBuilder views, TitleStatus? status, string? q, bool? ignored, bool? hidden,
                bool? have, RegionFit? fit, int? skip, int? take, CancellationToken ct) =>
            {
                if (await views.GetAsync(id, ct) is not { } view)
                    return Results.NotFound();
                var titles = Filter(view.Titles, status, q, have == true ? null : ignored ?? false, hidden ?? false, have ?? false, fit);
                return Results.Ok(Page(titles.Select(t => Summary(id, t)), skip, take));
            })
            .WithName("ListTitles")
            .WithSummary("A system's titles, by name. By default the ones its preferences list and nobody ignored; ignored=true lists the ignored ones, hidden=true adds those the preferences leave out, have=true lists only what the library has some of, and fit lists only those whose region dot is that.")
            .Produces<TitlePage>().Produces(StatusCodes.Status404NotFound);

        systems.MapGet("/{id:guid}/bios", async (Guid id, LibraryViewBuilder views, RomdexDbContext db, PlayService play, CancellationToken ct) =>
                await views.GetAsync(id, ct) is { } view
                    ? Results.Ok(new BiosList(await DumpInfosAsync(db, view.Bios, null, ct), await play.BiosNeedAsync(view, ct)))
                    : Results.NotFound())
            .WithName("ListBios")
            .WithSummary("A system's BIOS and firmware files, which many of its games need to run, and the BIOS its emulator in the browser looks for.")
            .Produces<BiosList>().Produces(StatusCodes.Status404NotFound);

        systems.MapGet("/{id:guid}/preferences", async (Guid id, RomdexDbContext db, Preferences preferences, CancellationToken ct) =>
            {
                if (await db.Systems.FindAsync([id], ct) is not { } system)
                    return Results.NotFound();
                var (found, own) = await preferences.GetAsync(system.Name, ct);
                return Results.Ok(new SystemPreferencesInfo(found, own));
            })
            .WithName("GetSystemPreferences")
            .WithSummary("A system's 1G1R preferences: its own, or everyone's default when it has none.")
            .Produces<SystemPreferencesInfo>().Produces(StatusCodes.Status404NotFound);
        systems.MapPut("/{id:guid}/preferences", async (Guid id, SystemPreferences body, RomdexDbContext db, Preferences preferences, CancellationToken ct) =>
            {
                if (await db.Systems.FindAsync([id], ct) is not { } system)
                    return Results.NotFound();
                if (Preferences.Validate(body) is { Count: > 0 } errors)
                    return Results.ValidationProblem(errors);
                await preferences.SaveAsync(system.Name, body, ct);
                return Results.Ok(new SystemPreferencesInfo(body, true));
            })
            .RequireScope(Scopes.Download).WithName("SetSystemPreferences").WithSummary("Gives a system 1G1R preferences of its own.")
            .Produces<SystemPreferencesInfo>().ProducesValidationProblem().Produces(StatusCodes.Status404NotFound);
        systems.MapDelete("/{id:guid}/preferences", async (Guid id, RomdexDbContext db, Preferences preferences, CancellationToken ct) =>
            {
                if (await db.Systems.FindAsync([id], ct) is not { } system)
                    return Results.NotFound();
                await preferences.SaveAsync(system.Name, null, ct);
                return Results.Ok(new SystemPreferencesInfo(await preferences.GetDefaultAsync(ct), false));
            })
            .RequireScope(Scopes.Download).WithName("ResetSystemPreferences").WithSummary("Puts a system back on everyone's default preferences.")
            .Produces<SystemPreferencesInfo>().Produces(StatusCodes.Status404NotFound);

        systems.MapGet("/{id:guid}/report.csv", async (Guid id, LibraryViewBuilder views, RomdexDbContext db, CancellationToken ct) =>
                await views.GetAsync(id, ct) is { } view ? Results.Text(await IgirReport.WriteAsync(db, view, ct), "text/csv") : Results.NotFound())
            .WithName("GetSystemReport")
            .WithSummary("Every dump in the system's DAT and whether the library has it whole, in the shape of igir's report, to compare the two.")
            .Produces<string>(contentType: "text/csv").Produces(StatusCodes.Status404NotFound);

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

        var titles = api.MapGroup("/titles").WithTags("Catalogue");

        titles.MapGet("", async (LibraryViewBuilder views, HttpContext http, Marks.MarkService marks, TitleStatus? status, string? q, bool? ignored,
                bool? hidden, bool? have, RegionFit? fit, bool? starred, string? sort, bool? descending, int? skip, int? take, CancellationToken ct) =>
            {
                // Only what you've starred, as Melodex's Library star shows.
                var stars = starred == true && Access.Caller.Of(http).UserId is { } user ? await marks.StarredAsync(user, ct) : null;
                var found = new List<(TitleSummary Title, string System)>();
                foreach (var view in await views.GetAllAsync(ct))
                    found.AddRange(Filter(view.Titles, status, q, have == true ? null : ignored ?? false, hidden ?? false, have ?? false, fit)
                        .Where(t => starred != true || stars?.Contains(t.Id) == true)
                        .Select(t => (Summary(view.Summary.Id, t), view.Summary.Name)));
                return Page(SortTitles(found, sort, descending ?? false), skip, take);
            })
            .WithName("ListAllTitles")
            .WithSummary("Every system's titles together, filtered as a system's are; with starred, only those you've starred. Sorted by name, or by sort: "
                         + "system, regions (by region dot, the best first when descending) or status (verified first when descending).");

        titles.MapGet("/{id:guid}", async (Guid id, RomdexDbContext db, LibraryViewBuilder views, Games games, CancellationToken ct) =>
                await DetailAsync(id, db, views, ct, games) is { } detail ? Results.Ok(detail) : Results.NotFound())
            .WithName("GetTitle").WithSummary("A title with every dump of it, their hashes, which one 1G1R prefers, and where the library has them.")
            .Produces<TitleDetail>().Produces(StatusCodes.Status404NotFound);

        titles.MapGet("/{id:guid}/cover", async (Guid id, HttpContext http, CoverCache covers, CancellationToken ct) =>
            {
                // A cover not looked up yet can take a while, as sources are rate-limited. Browsers make only a few
                // requests at once to a server, so a page of covers on their way would hold up everything else: answer
                // 503 at once instead. The page asks after them all together (covers/status).
                var finding = covers.GetAsync(id, ct);
                if (await Task.WhenAny(finding, Task.Delay(CoverPatience, ct)) != finding)
                {
                    http.Response.Headers.RetryAfter = "2";
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
                if (await finding is not { } found)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=0, stale-while-revalidate=604800";
                return Results.File(found.Path, found.ContentType, lastModified: found.UpdatedAt,
                    entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{found.UpdatedAt.Ticks:x}\""));
            })
            .WithName("GetTitleCover")
            .WithSummary("The title's cover, from the metadata plugins, such as Hasheous, whether the library has the game or not: looked up the first time "
                         + "it's asked for, then kept. 404 when there's none; 503 with Retry-After while it's still being looked up.")
            .Produces(StatusCodes.Status200OK, contentType: "image/png").Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        titles.MapGet("/{id:guid}/images/{index:int}", async (Guid id, int index, HttpContext http, RomdexDbContext db, GameImages images, CancellationToken ct) =>
            {
                if (await GameDetailsCache.ImageAsync(db, id, index, ct) is not { } image || await images.GetAsync(image.Url, ct) is not { } found)
                    return Results.NotFound();
                http.Response.Headers.CacheControl = "private, max-age=604800";
                return Results.File(found.Path, found.ContentType);
            })
            .WithName("GetGameImage")
            .WithSummary("One of the pictures of the title's game listed with what it is (about): fetched from where the metadata plugin found it the first "
                         + "time it's asked for, then kept.")
            .Produces(StatusCodes.Status200OK, contentType: "image/png").Produces(StatusCodes.Status404NotFound);

        titles.MapGet("/{id:guid}/about", async (Guid id, bool? partial, RomdexDbContext db, GameDetailsCache details, CancellationToken ct) =>
                !await db.Titles.AnyAsync(t => t.Id == id, ct) ? Results.NotFound()
                : Results.Ok(partial == true ? await details.GetSoFarAsync(id, AboutPatience, ct) : await details.GetAsync(id, ct)))
            .WithName("GetGameInfo")
            .WithSummary("What the title's game is, from the metadata plugins, such as Hasheous and Wikipedia: what it's about, when it came out, who made it, "
                         + "its reviews, age ratings, pictures, the other games in its series and pages about it elsewhere. Looked up the first time it's "
                         + "asked for, which can take a few seconds, then kept, and looked up again each time it's asked for more than ten minutes after it "
                         + "last was. With partial=true, what's kept, or what's been found so far, after a second at most, marked loading until there's no "
                         + "more to come; coverUpdatedAt says when the cover last changed.")
            .Produces<GameInfo>().Produces(StatusCodes.Status404NotFound);

        titles.MapPost("/covers/status", async (string[] urls, CoverCache covers) =>
            {
                // Each is looked for at once, and those still on their way after a moment are pending.
                var asked = urls.Distinct().Take(500).Select(url => (Url: url, Match: CoverUrl.Match(url))).ToList();
                var finding = asked.Where(a => a.Match.Success).ToDictionary(a => a.Url, a => covers.GetAsync(Guid.Parse(a.Match.Groups[1].Value), CancellationToken.None));
                await Task.WhenAny(Task.WhenAll(finding.Values), Task.Delay(CoverStatusPatience));
                return asked.ToDictionary(a => a.Url, a => !finding.TryGetValue(a.Url, out var found) ? "none"
                    : !found.IsCompleted ? "pending"
                    : found.IsCompletedSuccessfully && found.Result is not null ? "ready" : "none");
            })
            .WithName("GetCoverStatus")
            .WithSummary("For covers that answered 503, which are ready now, which there are none of, and which are still pending, by URL. "
                         + "One request for a page of them, rather than one each.");

        titles.MapPost("/{id:guid}/ignore", (Guid id, RomdexDbContext db, LibraryViews cache, LibraryViewBuilder views, CancellationToken ct) =>
                SetIgnoredAsync(id, true, db, cache, views, ct))
            .RequireScope(Scopes.Download).WithName("IgnoreTitle").WithSummary("Never list the title as missing. Doing it again changes nothing.")
            .Produces<TitleDetail>().Produces(StatusCodes.Status404NotFound);
        titles.MapDelete("/{id:guid}/ignore", (Guid id, RomdexDbContext db, LibraryViews cache, LibraryViewBuilder views, CancellationToken ct) =>
                SetIgnoredAsync(id, false, db, cache, views, ct))
            .RequireScope(Scopes.Download).WithName("UnignoreTitle").WithSummary("List the title again.")
            .Produces<TitleDetail>().Produces(StatusCodes.Status404NotFound);

        titles.MapPut("/{id:guid}/preferred", async (Guid id, ChoosePreferred body, RomdexDbContext db, LibraryViews cache, LibraryViewBuilder views, CancellationToken ct) =>
            {
                if (await db.Titles.FindAsync([id], ct) is not { } title)
                    return Results.NotFound();
                if (body.DumpId is { } dumpId && !await db.Dumps.AnyAsync(d => d.Id == dumpId && d.TitleId == id, ct))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["dumpId"] = ["That isn't a dump of this title."] });
                title.PreferredDumpId = body.DumpId;
                await db.SaveChangesAsync(ct);
                cache.Invalidate();
                return Results.Ok(await DetailAsync(id, db, views, ct));
            })
            .RequireScope(Scopes.Download).WithName("ChoosePreferredDump").WithSummary("Prefer one dump of a title over what 1G1R picks, or let 1G1R pick again.")
            .Produces<TitleDetail>().ProducesValidationProblem().Produces(StatusCodes.Status404NotFound);

        api.MapGet("/catalogue/search", async (string q, Games games, Guid? system, bool? have, int? skip, int? take, CancellationToken ct) =>
            {
                var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (words.Length == 0)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Say what to search for."] });
                // A game matches when any of its titles does, as its name elsewhere may not be what was searched for. Its
                // titles are put in order again: owned first, as before, then the one named as searched for, which names it.
                var found = new List<(IReadOnlyList<GameTitle> Titles, int Rank)>();
                var seen = new HashSet<Guid>();
                foreach (var (_, game) in await games.GetAsync(ct))
                {
                    if (!seen.Add(game[0].Title.Id))
                        continue;
                    var ranked = game.Select(t => (Title: t, Rank: SearchRank(t.Title, q.Trim(), words) ?? int.MaxValue)).ToList();
                    var rank = ranked.Min(r => r.Rank);
                    if (rank == int.MaxValue)
                        continue;
                    found.Add((ranked.OrderBy(r => r.Title.Title.Status).ThenBy(r => r.Rank).Select(r => r.Title).ToList(), rank));
                }
                var matched = found
                    .Where(g => system is not { } id || g.Titles.Any(t => t.System.Summary.Id == id))
                    .Where(g => have is null || have == (g.Titles[0].Title.Status != TitleStatus.Missing))
                    .OrderBy(g => g.Rank).ThenByDescending(g => Games.Reach(g.Titles)).ThenByDescending(g => g.Titles.Count)
                    .ThenBy(g => DumpNames.SortKey(g.Titles[0].Title.Name), StringComparer.OrdinalIgnoreCase)
                    .Select(g => Game(g.Titles))
                    .ToList();
                return Results.Ok(new GamePage(matched.Skip(Math.Max(0, skip ?? 0)).Take(Math.Clamp(take ?? 100, 1, 1000)).ToList(), matched.Count));
            })
            .WithTags("Catalogue").WithName("SearchCatalogue")
            .WithSummary("Every game the DATs list, in the library or not, whose name or a dump's name has every word searched for, once with its title on every "
                         + "system it's on. A game named just that comes first, then those whose names have the words, then those only a dump's name "
                         + "has; among each, the most widely released first, counting the regions it came out in on each system. system narrows it to "
                         + "games on one system, have to games the library has on some system (true) or on none (false).")
            .Produces<GamePage>().ProducesValidationProblem();

        api.MapPost("/catalogue/refresh", async (TaskQueue queue, TaskTitles titles, CancellationToken ct) =>
                titles.ToInfo(await queue.EnqueueAsync(CatalogueRefreshTask.TaskKind, null, ct)))
            .RequireScope(Scopes.Scan).WithTags("Catalogue").WithName("RefreshCatalogue")
            .WithSummary("Fetches new DATs where a plugin can, and imports every DAT that changed. Asking while one is queued returns that one.");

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
                        || await requests.StartEditionAsync(editionId, body?.DumpId, body?.Region, body?.Replaces, ct) is not { } started)
                        return Results.NotFound();
                    var infos = await requests.InfoAsync(started.Requests, ct);
                    var problems = started.Problems.Concat(infos.Where(r => r.State == RequestState.Failed).Select(r => r.Message ?? "")).ToList();
                    return Results.Ok(new TitleFetch(infos.SelectMany(r => r.Attempts).FirstOrDefault(), problems, infos));
                }
                catch (CatalogueUnavailableException e)
                {
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .RequireScope(Scopes.Download).WithName("GetCatalogueGame")
            .WithSummary("Gets a game on a platform, keeping it: as POST /editions/{id}/get. 404 when there's no such game on the platform, 503 when the "
                         + "catalogue can't answer for now.")
            .Produces<TitleFetch>().Produces(StatusCodes.Status404NotFound);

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

        api.MapGet("/titles/{id:guid}/game", async (Guid id, RomdexDbContext db, CatalogueGames games, CancellationToken ct) =>
            {
                var scheme = (await games.PluginAsync(ct))?.Scheme;
                return await db.DatLinks.AsNoTracking().Where(l => l.TitleId == id && (scheme == null || l.Edition!.Game!.Scheme == scheme))
                        .Select(l => new TitleGame(l.Edition!.Game!.SourceId, l.Edition.Platform!.Key, l.EditionId)).FirstOrDefaultAsync(ct) is { } game
                    ? Results.Ok(game)
                    : Results.NotFound();
            })
            .WithTags("Catalogue").WithName("GetTitleGame")
            .WithSummary("The catalogue's game a DAT title is, on its platform: where its page is. 404 when the title isn't linked to one.")
            .Produces<TitleGame>().Produces(StatusCodes.Status404NotFound);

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

    // How long a cover is waited for before answering 503, and how long the status waits for those it's asked about.
    private static readonly TimeSpan CoverPatience = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CoverStatusPatience = TimeSpan.FromMilliseconds(250);

    // How long a game's page waits for its details before it's given what's been found so far.
    private static readonly TimeSpan AboutPatience = TimeSpan.FromSeconds(1);

    private static readonly System.Text.RegularExpressions.Regex CoverUrl =
        new(@"titles/([0-9a-fA-F-]{36})/cover", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static IEnumerable<TitleView> Filter(IEnumerable<TitleView> titles, TitleStatus? status, string? q, bool? ignored, bool hidden, bool have = false,
        RegionFit? fit = null) =>
        titles.Where(t => (hidden || t.Shown)
                          && (fit is null || t.Fit == fit)
                          && (!have || t.Status != TitleStatus.Missing)
                          && (ignored is null || t.Ignored == ignored)
                          && (status is null || t.Status == status)
                          && (string.IsNullOrWhiteSpace(q) || t.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)
                                                           || t.Dumps.Any(d => d.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase))));

    // How close a title is to what was searched for, best first; null when it doesn't match. Its own name counts for
    // more than its dumps', which also name regions and versions. Where a name only starts with what was searched for
    // doesn't count: "zelda" is as much The Legend of Zelda as Zelda's Adventure.
    private static int? SearchRank(TitleView title, string q, string[] words)
    {
        bool Has(string name) => words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Games.Key(title.Name) == Games.Key(q))
            return 0;
        if (Has(title.Name))
            return 1;
        return title.Dumps.Any(d => Has(d.Name)) ? 2 : null;
    }

    // Every system's titles in the order asked for, as Melodex's Library sorts: the name settles ties, always A to Z.
    private static IEnumerable<TitleSummary> SortTitles(List<(TitleSummary Title, string System)> titles, string? sort, bool descending)
    {
        static string Name((TitleSummary Title, string System) t) => DumpNames.SortKey(t.Title.Name);
        var text = StringComparer.OrdinalIgnoreCase;
        IOrderedEnumerable<(TitleSummary Title, string System)> ordered = sort switch
        {
            "system" => descending ? titles.OrderByDescending(t => t.System, text) : titles.OrderBy(t => t.System, text),
            // Gold first when descending, and a game with no whole release last.
            "regions" => descending ? titles.OrderByDescending(t => FitRank(t.Title.Fit)) : titles.OrderBy(t => FitRank(t.Title.Fit)),
            // Verified first when descending, then partial, then bad.
            "status" => descending ? titles.OrderBy(t => t.Title.Status) : titles.OrderByDescending(t => t.Title.Status),
            _ => descending ? titles.OrderByDescending(Name, text) : titles.OrderBy(Name, text),
        };
        return ordered.ThenBy(Name, text).Select(t => t.Title);
    }

    private static int FitRank(RegionFit? fit) => fit is { } f ? RegionFit.Never - f + 1 : 0;

    public static TitleSummary Summary(Guid systemId, TitleView t) =>
        new(t.Id, systemId, t.Name, t.Status, t.Preferred.Ref, t.Have?.Ref, t.Ignored, t.Dumps.Count, CoverPath(t.Id), t.Fit, t.WantedMissing);

    // A game, named and pictured as its best title, the one the library has if any.
    public static GameSummary Game(IReadOnlyList<GameTitle> titles) =>
        new(titles[0].Title.Id, titles[0].Title.Name, titles[0].Title.Status, CoverPath(titles[0].Title.Id),
            titles.Select(t => Summary(t.System.Summary.Id, t.Title)).ToList());

    public static string CoverPath(Guid titleId) => $"api/v1/titles/{titleId}/cover";

    public static string SystemArtPath(Guid systemId) => $"api/v1/systems/{systemId}/art";

    public static TitlePage Page(IEnumerable<TitleSummary> items, int? skip, int? take)
    {
        var all = items.ToList();
        return new TitlePage(all.Skip(Math.Max(0, skip ?? 0)).Take(Math.Clamp(take ?? 100, 1, 1000)).ToList(), all.Count);
    }

    private static async Task<IResult> SetIgnoredAsync(Guid id, bool ignored, RomdexDbContext db, LibraryViews cache, LibraryViewBuilder views, CancellationToken ct)
    {
        if (await db.Titles.FindAsync([id], ct) is not { } title)
            return Results.NotFound();
        if (ignored != title.IgnoredAt is not null)
        {
            title.IgnoredAt = ignored ? DateTime.UtcNow : null;
            await db.SaveChangesAsync(ct);
            cache.Invalidate();
        }
        return Results.Ok(await DetailAsync(id, db, views, ct));
    }

    // Its versions on other systems are listed when games are given: they're worked out across the whole catalogue.
    private static async Task<TitleDetail?> DetailAsync(Guid id, RomdexDbContext db, LibraryViewBuilder views, CancellationToken ct, Games? games = null)
    {
        var title = await db.Titles.AsNoTracking().Include(t => t.System).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (title is null || await views.GetAsync(title.SystemId, ct) is not { } view || !view.ById.TryGetValue(id, out var titleView))
            return null;
        var preferred = titleView.Dumps.Where(d => d.Release == titleView.Preferred.Release).Select(d => d.Id).ToHashSet();
        var dumps = await DumpInfosAsync(db, titleView.Dumps.OrderBy(d => !preferred.Contains(d.Id)).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase), preferred, ct);
        var art = await CoverCache.BestAsync(db, id, ct);
        var knownAs = art?.Name is { } name && !Games.Key(name).Equals(Games.Key(title.Name), StringComparison.Ordinal) ? name : null;
        var versions = games is null || !(await games.GetAsync(ct)).TryGetValue(id, out var game) ? null
            : game.Select(t => new TitleVersion(t.Title.Id, t.System.Summary.Id, t.System.Summary.ShortName ?? t.System.Summary.Name, t.Title.Name, t.Title.Status)).ToList();
        return new TitleDetail(title.Id, title.SystemId, title.System!.Name, title.Name, titleView.Status, titleView.Ignored, title.PreferredDumpId, dumps,
            CoverPath(id), knownAs, versions, titleView.Fit, titleView.WantedMissing);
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
        var serials = await db.Dumps.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Serial, ct);
        var byDump = files.ToLookup(f => f.DumpId);
        return list.Select(d => new DumpInfo(d.Id, d.Name, serials.GetValueOrDefault(d.Id), d.Regions, d.Languages, DumpKindNames.FromFlags(d.Kinds), d.Disc, d.Status,
                preferred?.Contains(d.Id) ?? false, d.Hidden,
                byDump[d.Id].OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => new DumpFileInfo(f.Name, f.Size, f.Crc32, f.Md5, f.Sha1, places[f.Id].ToList())).ToList(), d.Tier))
            .ToList();
    }
}
