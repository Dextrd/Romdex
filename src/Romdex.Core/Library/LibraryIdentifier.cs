using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Library;

/// <summary>A game a name lookup found: one named as the name is (exact), or only somewhat like it.</summary>
/// <param name="Id">The catalogue's ID for it.</param>
/// <param name="Regions">The catalogue's regions it came out in on the platform; empty when it doesn't say.</param>
public sealed record NameCandidate(string Id, string Name, bool Exact, IReadOnlyList<string> Regions);

/// <summary>
/// Says which region of which game each file in the library is. First by its name: the name, without tags such as
/// <c>(USA)</c>, is searched in the catalogue on the file's platform, and a game named so, or with that as one of its
/// other names, is the one; where several are, the regions in the name pick the one that came out there. The name's
/// tags say its region; where it has none, its DAT's dump of that game does. Only where its name can't say which game
/// it is does its DAT: a file whose hashes match a dump is that dump's game, in its regions. A file whose region
/// nothing says isn't linked: it waits in Review, where a person can link it without one. Then the verifiers check
/// each link by the file's hashes: another game, or another region, than its link says is flagged, never changed. A
/// link someone made is never changed.
/// </summary>
public sealed partial class LibraryIdentifier(RomdexDbContext db, CatalogueGames catalogue, EditionDumps dats, ILogger<LibraryIdentifier> logger)
{
    /// <summary>How long a name that found nothing to link waits before it's asked about again.</summary>
    public static readonly TimeSpan AskAgain = TimeSpan.FromDays(30);

    private const int Suggestions = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What identifying did.</summary>
    /// <param name="Files">Files that weren't linked yet.</param>
    /// <param name="Linked">Of those, how many were linked now.</param>
    /// <param name="Asked">Names searched in the catalogue.</param>
    /// <param name="Error">Why it stopped before the end, if it did; what's left is tried next time.</param>
    public sealed record Result(int Files, int Linked, int Asked, string? Error = null);

    /// <summary>A file, as identifying sees it.</summary>
    /// <param name="Key">Its largest content's SHA-1: what its link is keyed on.</param>
    /// <param name="Platform">Its platform's short name, such as <c>PS2</c>; null when nothing says.</param>
    /// <param name="Name">What it's named, as searched: without tags, with articles in front.</param>
    /// <param name="Regions">The regions its name has, such as <c>USA</c>.</param>
    /// <param name="Dats">The DATs' dumps its hashes match.</param>
    internal sealed record FileFacts(Guid Id, string Path, string Key, string? Platform, string Name, IReadOnlyList<string> Regions, IReadOnlyList<DatDump> Dats);

    /// <summary>A DAT's dump a file's hashes match, with its title's name as people write it, and its regions.</summary>
    /// <param name="Host">The platform it came out on when that's another than its DAT's, such as the Wii U for a DS game's
    /// <c>(Wii U Virtual Console)</c> dump.</param>
    internal sealed record DatDump(Guid DumpId, Guid TitleId, string Name, string Title, IReadOnlyList<string> Regions, string? Host = null);

    /// <summary>
    /// Links each file not yet linked that its name, or else its DAT, says the game and region of, asking the catalogue
    /// once for each name on each platform, then checks every link. A catalogue that can't answer stops it; the rest
    /// wait for next time.
    /// </summary>
    /// <param name="retry">Whether to ask again now about names that found nothing to link, as when someone asks.</param>
    /// <param name="everything">
    /// Whether to match every file again from scratch: every name is asked about afresh, and the links Romdex made by name
    /// or by DAT are made again from what the catalogue says, each once it has answered. Those someone made, and those a
    /// fetch made, stay.
    /// </param>
    public async Task<Result> IdentifyAsync(IProgress<string>? progress, CancellationToken ct, bool retry = false, bool everything = false)
    {
        if (await catalogue.PluginAsync(ct) is not { } plugin)
            return new Result(0, 0, 0);
        // Links Romdex made before it knew regions are made again.
        // Not those a retriever brought in for the game asked for: what it was is known.
        await db.CopyLinks.Where(l => l.Method != LinkMethod.Person && l.Method != LinkMethod.Retriever && l.Method != LinkMethod.Id && l.Regions == "").ExecuteDeleteAsync(ct);
        // The DATs' titles that are kept games, for DATs added or updated since.
        await dats.LinkAsync(ct);
        var datLinks = await db.DatLinks.AsNoTracking().ToDictionaryAsync(l => l.TitleId, l => l.EditionId, ct);
        // Matching everything again, the links Romdex made are made afresh: each stays until the catalogue has answered for
        // its file, so a catalogue that can't answer leaves them as they were.
        var again = everything
            ? (await db.CopyLinks.AsNoTracking().Where(l => l.Method == LinkMethod.Name || l.Method == LinkMethod.Dat).Select(l => l.Sha1).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal)
            : [];
        var linked = (await db.CopyLinks.AsNoTracking().Select(l => l.Sha1).ToListAsync(ct)).Where(k => !again.Contains(k)).ToHashSet(StringComparer.Ordinal);
        var files = (await FactsAsync(ct)).Where(f => !linked.Contains(f.Key)).ToList();
        var lookups = await db.NameLookups.Where(l => l.Scheme == plugin.Scheme).ToDictionaryAsync(l => (l.Platform, l.Key), ct);
        var editions = new Dictionary<(string, string), Guid?>();
        var askedNow = new HashSet<(string, string)>();
        int linkedNow = 0, asked = 0, done = 0;
        string? error = null;

        async Task<NameLookup> LookupAsync(string platform, string name)
        {
            var key = (platform, Games.Key(name));
            if (!lookups.TryGetValue(key, out var lookup) || everything && !askedNow.Contains(key)
                || lookup.Result != NameLookupResult.Found && (retry || DateTime.UtcNow - lookup.LookedUpAt > AskAgain))
            {
                lookups[key] = lookup = await LookUpAsync(plugin.Scheme, platform, key.Item2, name, lookup, ct);
                askedNow.Add(key);
                asked++;
            }
            return lookup;
        }

        // A game's edition on the platform, kept, with the DATs' titles that are it linked.
        async Task<Guid?> EditionOfAsync(string catalogueId, string platform)
        {
            if (editions.TryGetValue((catalogueId, platform), out var known))
                return known;
            Guid? edition = await catalogue.KeepAsync(catalogueId, ct) is { } gameId ? await EditionAsync(gameId, platform, ct) : null;
            if (edition is { } id)
            {
                await dats.LinkAsync(ct, [id]);
                foreach (var title in await db.DatLinks.AsNoTracking().Where(l => l.EditionId == id).Select(l => l.TitleId).ToListAsync(ct))
                    datLinks[title] = id;
            }
            return editions[(catalogueId, platform)] = edition;
        }

        // By its name: the game, and the region its name's tags say, or else its DAT's dump of that game.
        async Task<CopyLink?> ByNameAsync(FileFacts file, string platform)
        {
            var lookup = await LookupAsync(platform, file.Name);
            if (lookup.Result != NameLookupResult.Found || Pick(Candidates(lookup), file.Regions) is not { } game
                || await EditionOfAsync(game.Id, platform) is not { } edition)
                return null;
            var fine = file.Regions.Count > 0 ? file.Regions
                : file.Dats.Where(d => datLinks.GetValueOrDefault(d.TitleId) == edition).SelectMany(d => d.Regions).Distinct().ToList();
            return Coarse(fine).Count == 0 ? null : NewLink(file.Key, edition, fine, LinkMethod.Name);
        }

        // Only where its name can't say: the game its DAT's dump is, in the dump's regions.
        async Task<CopyLink?> ByDatAsync(FileFacts file, string platform)
        {
            // A dump that came out on another platform is its game there, not the edition its DAT's title is.
            foreach (var dump in file.Dats.Where(d => d.Host is null))
                if (datLinks.TryGetValue(dump.TitleId, out var edition) && Coarse(dump.Regions).Count > 0)
                    return NewLink(file.Key, edition, dump.Regions, LinkMethod.Dat);
            foreach (var dump in file.Dats.Where(d => Coarse(d.Regions).Count > 0 && (d.Host ?? platform) == platform).DistinctBy(d => d.TitleId))
            {
                var lookup = await LookupAsync(platform, dump.Title);
                if (lookup.Result != NameLookupResult.Found || Pick(Candidates(lookup), dump.Regions) is not { } game
                    || await EditionOfAsync(game.Id, platform) is not { } edition)
                    continue;
                if (dump.Host is null && !datLinks.ContainsKey(dump.TitleId))
                {
                    db.DatLinks.Add(new DatLink { TitleId = dump.TitleId, EditionId = edition });
                    datLinks[dump.TitleId] = edition;
                }
                return NewLink(file.Key, edition, dump.Regions, LinkMethod.Dat);
            }
            return null;
        }

        // Where neither its name nor a DAT says its region: the game, by its name, where the catalogue has it come out in
        // only one region on the platform. Otherwise it waits in Review for someone to say.
        async Task<CopyLink?> ByOnlyRegionAsync(FileFacts file, string platform)
        {
            if (file.Regions.Count > 0)
                return null;
            var lookup = await LookupAsync(platform, file.Name);
            if (lookup.Result != NameLookupResult.Found || Pick(Candidates(lookup), file.Regions) is not { } game
                || await EditionOfAsync(game.Id, platform) is not { } edition)
                return null;
            var regions = await db.EditionReleases.AsNoTracking()
                .Where(r => r.EditionId == edition && r.Region != null && r.Status != CatalogueReleaseStatus.Cancelled)
                .Select(r => r.Region!).Distinct().ToListAsync(ct);
            return regions.Count != 1 ? null : new CopyLink { Sha1 = file.Key, EditionId = edition, Method = LinkMethod.Name, Regions = regions[0], DatRegions = "" };
        }

        try
        {
            // A file whose platform nothing says is only ever given suggestions.
            foreach (var group in files.GroupBy(f => (Platform: f.Platform ?? "", Key: Games.Key(f.Name))).Where(g => g.Key.Key.Length > 0))
            {
                if (group.Key.Platform.Length == 0)
                    await LookupAsync("", group.First().Name);
                else
                    foreach (var file in group)
                    {
                        var link = await ByNameAsync(file, group.Key.Platform) ?? await ByDatAsync(file, group.Key.Platform)
                                   ?? await ByOnlyRegionAsync(file, group.Key.Platform);
                        if (again.Remove(file.Key))
                            await db.CopyLinks.Where(l => l.Sha1 == file.Key).ExecuteDeleteAsync(ct);
                        if (link is not null && linked.Add(link.Sha1))
                        {
                            db.CopyLinks.Add(link);
                            linkedNow++;
                        }
                    }
                await db.SaveChangesAsync(ct);
                done += group.Count();
                progress?.Report($"{done:N0} of {files.Count:N0} files looked at, {linkedNow:N0} linked");
            }
        }
        catch (Exception e) when (e is CatalogueUnavailableException or HttpRequestException)
        {
            logger.LogWarning(e, "Couldn't identify the rest of the library in {Scheme}", plugin.Scheme);
            error = e.Message;
        }
        await db.SaveChangesAsync(ct);
        await CheckAsync(ct);
        // What the hashes of each file they contradict say it is, looked up too, for Review to suggest.
        if (error is null)
            try
            {
                var contradicted = (await db.CopyLinks.AsNoTracking().Where(l => l.Check == LinkCheck.Contradicted && l.Method != LinkMethod.Person)
                    .Select(l => l.Sha1).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
                if (contradicted.Count > 0)
                    foreach (var (platform, title) in (await FactsAsync(ct)).Where(f => f.Platform is not null && contradicted.Contains(f.Key))
                                 .SelectMany(f => f.Dats.Where(d => !datLinks.ContainsKey(d.TitleId)).Select(d => (f.Platform!, d.Title))).Distinct())
                        await LookupAsync(platform, title);
            }
            catch (Exception e) when (e is CatalogueUnavailableException or HttpRequestException)
            {
                logger.LogWarning(e, "Couldn't look up what contradicted links' hashes say in {Scheme}", plugin.Scheme);
                error = e.Message;
            }
        // The DATs' serials of what's linked now, which find a game's updates and DLC in the catalogues after the core one.
        if (error is null)
            try
            {
                await catalogue.FillFromDatsAsync(ct);
            }
            catch (Exception e) when (e is CatalogueUnavailableException or HttpRequestException)
            {
                logger.LogWarning(e, "Couldn't fill games in from their DATs' serials");
            }
        // The games' updates and DLC, which their files' names, or hashes, say they are, rather than the game itself.
        linkedNow += await LinkAddOnsAsync(ct);
        return new Result(files.Count, linkedNow, asked, error);
    }

    /// <summary>
    /// Links each file that's a kept game's update or DLC, by its hashes or by the title ID and version its name has, to
    /// that add-on rather than the game, unless someone or a fetch linked it. Each matches only an add-on of its own
    /// platform, where that's known.
    /// </summary>
    /// <returns>How many files were linked, or linked anew.</returns>
    public async Task<int> LinkAddOnsAsync(CancellationToken ct)
    {
        var addOns = await AddOnFiles.LoadAsync(db, ct);
        if (addOns.All.Count == 0)
            return 0;
        var links = await db.CopyLinks.ToDictionaryAsync(l => l.Sha1, StringComparer.Ordinal, ct);
        var count = 0;
        foreach (var file in await FactsAsync(ct))
        {
            if (addOns.Match(file.Key, Path.GetFileName(file.Path), file.Platform) is not { } addOn)
                continue;
            var link = links.GetValueOrDefault(file.Key);
            if (link is { Method: LinkMethod.Person or LinkMethod.Retriever } || link?.EditionId == addOn.EditionId)
                continue;
            if (link is null)
                db.CopyLinks.Add(links[file.Key] = link = new CopyLink { Sha1 = file.Key, EditionId = addOn.EditionId });
            var fine = file.Regions.Count > 0 ? file.Regions : addOn.Regions.Select(LibraryEditions.DatRegion).ToList();
            link.EditionId = addOn.EditionId;
            link.Method = LinkMethod.Id;
            link.Regions = string.Join(',', Coarse(fine));
            link.DatRegions = string.Join(',', fine.Where(r => CatalogueRegion(r) is not null).Distinct(StringComparer.OrdinalIgnoreCase));
            link.Check = LinkCheck.Unchecked;
            link.CheckedAs = null;
            link.LinkedAt = DateTime.UtcNow;
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    private static CopyLink NewLink(string key, Guid edition, IReadOnlyCollection<string> fine, LinkMethod method) => new()
    {
        Sha1 = key, EditionId = edition, Method = method,
        Regions = string.Join(',', Coarse(fine)),
        DatRegions = string.Join(',', fine.Where(r => CatalogueRegion(r) is not null).Distinct(StringComparer.OrdinalIgnoreCase)),
    };

    /// <summary>The catalogue's regions the DATs' finer ones are part of, such as Europe for France.</summary>
    internal static IReadOnlyList<string> Coarse(IEnumerable<string> fine) => fine.Select(CatalogueRegion).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    // Whether two lists of the catalogue's regions meet: a worldwide one meets any.
    private static bool Overlap(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b) =>
        a.Contains(CatalogueRegions.Worldwide) || b.Contains(CatalogueRegions.Worldwide) || a.Intersect(b, StringComparer.Ordinal).Any();

    private static readonly HashSet<string> CatalogueRegionNames = new(StringComparer.Ordinal)
    {
        CatalogueRegions.Worldwide, CatalogueRegions.NorthAmerica, CatalogueRegions.Europe, CatalogueRegions.Japan, CatalogueRegions.Asia,
        CatalogueRegions.Australia, CatalogueRegions.NewZealand, CatalogueRegions.Korea, CatalogueRegions.China, CatalogueRegions.Brazil,
    };

    /// <summary>
    /// Links a file to a game on a platform, as someone said, in a region or none: Romdex never changes it. The game is
    /// looked up and kept.
    /// </summary>
    /// <param name="region">The catalogue's regions, such as <c>europe</c>, or a DAT's, such as <c>France</c>, comma-separated; null when they don't know.</param>
    /// <exception cref="InvalidOperationException">The file, the game, its edition on the platform or the region isn't there.</exception>
    public async Task<CopyLink> LinkAsync(Guid fileId, string catalogueId, string platform, CancellationToken ct, string? region = null)
    {
        var key = await KeyAsync(fileId, ct) ?? throw new InvalidOperationException("That file isn't in the library, or hasn't been read yet.");
        List<string> coarse = [], fine = [];
        foreach (var each in (region ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (CatalogueRegionNames.Contains(each))
                coarse.Add(each);
            else if (CatalogueRegion(each) is { } of && DumpNames.KnownRegions.FirstOrDefault(r => r.Equals(each, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                coarse.Add(of);
                fine.Add(known);
            }
            else
                throw new InvalidOperationException($"{each} isn't a region Romdex knows.");
        }
        var gameId = await catalogue.KeepAsync(catalogueId, ct) ?? throw new InvalidOperationException("The catalogue doesn't have that game, or no catalogue plugin is on.");
        var edition = await EditionAsync(gameId, platform, ct)
                      ?? throw new InvalidOperationException($"The catalogue doesn't have that game on {platform}.");
        var link = await db.CopyLinks.FindAsync([key], ct);
        if (link is null)
            db.CopyLinks.Add(link = new CopyLink { Sha1 = key, EditionId = edition });
        link.EditionId = edition;
        link.Regions = string.Join(',', coarse.Distinct());
        link.DatRegions = string.Join(',', fine.Distinct());
        link.Method = LinkMethod.Person;
        link.LinkedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await dats.LinkAsync(ct, [edition]);
        await CheckAsync(ct, key);
        return link;
    }

    /// <summary>
    /// Says of each link, or of the one given, whether the file's hashes confirm it, contradict it or say nothing. A
    /// DAT's dump of the hashes that's the linked game (linked to it, named as it is, or given its IGDB ID by a metadata
    /// plugin) in a region the link has, confirms it; one of the game in another region, or of another game,
    /// contradicts it. A link with no region is confirmed by any dump of its game. One no DAT knows the hashes of is
    /// confirmed when someone vouched for them as that game.
    /// </summary>
    public async Task CheckAsync(CancellationToken ct, string? only = null)
    {
        var links = await db.CopyLinks.Where(l => only == null || l.Sha1 == only)
            .Select(l => new { Link = l, l.Edition!.GameId }).ToListAsync(ct);
        if (links.Count == 0)
            return;
        var gameIds = links.Select(l => l.GameId).Distinct().ToList();
        var games = await db.Games.AsNoTracking().Where(g => gameIds.Contains(g.Id))
            .Select(g => new { g.Id, g.Name, g.OtherNamesJson, Igdb = g.ExternalIds.Where(i => i.Scheme == "igdb").Select(i => i.Value).FirstOrDefault() })
            .ToDictionaryAsync(g => g.Id, ct);
        var keys = links.Select(l => l.Link.Sha1).ToList();
        var systemNames = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        // What the DATs matched the bytes to, by the hashes they matched on, as they are or without their header.
        var dumps = (await db.LibraryMatches.AsNoTracking()
                .Where(m => m.ManualMatchId == null && (keys.Contains(m.Content!.Sha1) || keys.Contains(m.Content.HeaderlessSha1!)))
                .Select(m => new { m.Content!.Sha1, m.Content.HeaderlessSha1, DumpId = m.DumpFile!.DumpId, m.DumpFile.Dump!.TitleId, m.DumpFile.Dump.Name, m.DumpFile.Dump.Regions, m.DumpFile.Dump.SystemId })
                .ToListAsync(ct))
            // One that came out on another platform, such as on the Wii U's Virtual Console, isn't the edition its title is.
            .Select(m => (m.Sha1, m.HeaderlessSha1, m.DumpId, m.TitleId, m.Name, m.Regions, Guest: VirtualConsole.HostOf(m.Name, KnownSystems.Find(systemNames.GetValueOrDefault(m.SystemId) ?? "")?.Short) is not null))
            .SelectMany(m => new[] { (Key: m.Sha1, m.DumpId, m.TitleId, m.Name, m.Regions, m.Guest), (Key: m.HeaderlessSha1 ?? "", m.DumpId, m.TitleId, m.Name, m.Regions, m.Guest) })
            .Where(m => keys.Contains(m.Key)).Distinct().ToLookup(m => m.Key, StringComparer.Ordinal);
        var dumpIds = dumps.SelectMany(d => d.Select(x => x.DumpId)).Distinct().ToList();
        var titleIds = dumps.SelectMany(d => d.Select(x => x.TitleId)).Distinct().ToList();
        var datLinks = await db.DatLinks.AsNoTracking().Where(l => titleIds.Contains(l.TitleId)).ToDictionaryAsync(l => l.TitleId, l => l.EditionId, ct);
        var vouched = await db.VerifiedCopies.AsNoTracking().Where(v => keys.Contains(v.Sha1)).ToDictionaryAsync(v => v.Sha1, v => v.EditionId, ct);
        var igdbOf = (await db.DumpArt.AsNoTracking().Where(a => dumpIds.Contains(a.DumpId) && a.IdsJson.Contains("\"igdb\"")).ToListAsync(ct))
            .Select(a => (a.DumpId, Igdb: Igdb(a.IdsJson))).Where(a => a.Igdb is not null).ToDictionary(a => a.DumpId, a => a.Igdb!);

        foreach (var (link, gameId) in links.Select(l => (l.Link, l.GameId)))
        {
            var game = games[gameId];
            var names = GameNames.Of(game.Name, game.OtherNamesJson);
            var known = dumps[link.Sha1].ToList();
            var same = known.Where(d => !d.Guest && datLinks.TryGetValue(d.TitleId, out var edition) ? edition == link.EditionId
                    : names.Matches(DumpNames.Display(DumpNames.Parse(d.Name).Title)) || game.Igdb is not null && igdbOf.GetValueOrDefault(d.DumpId) == game.Igdb)
                .ToList();
            var regions = link.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (known.Count == 0)
                (link.Check, link.CheckedAs) = (vouched.TryGetValue(link.Sha1, out var edition) && edition == link.EditionId ? LinkCheck.Confirmed : LinkCheck.Unchecked, null);
            else if (same.Count == 0 && link.Method == LinkMethod.Id)
                (link.Check, link.CheckedAs) = (LinkCheck.Unchecked, null);
            else if (same.Count == 0)
                (link.Check, link.CheckedAs) = (LinkCheck.Contradicted, known[0].Name);
            else if (regions.Length == 0 || same.Any(d => Overlap(regions, Coarse(d.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries)))))
                (link.Check, link.CheckedAs) = (LinkCheck.Confirmed, null);
            else
                (link.Check, link.CheckedAs) = (LinkCheck.Contradicted, same[0].Name);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>How much of the library is linked, and what the verifiers say of the links.</summary>
    public async Task<Romdex.Client.LibraryGamesSummary> SummarizeAsync(CancellationToken ct)
    {
        var plugin = await catalogue.PluginAsync(ct);
        var facts = await FactsAsync(ct);
        var checks = await ChecksAsync(ct);
        var linked = facts.Where(f => checks.ContainsKey(f.Key)).Select(f => checks[f.Key]).ToList();
        // Review lists neither those unknown nor those contradicted once someone has deferred them.
        var deferred = (await db.LibraryFiles.AsNoTracking().Where(f => f.DeferredAt != null).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        var listed = facts.Where(f => !deferred.Contains(f.Id)).ToList();
        return new Romdex.Client.LibraryGamesSummary(plugin?.Scheme, facts.Count, linked.Count, listed.Count(f => !checks.ContainsKey(f.Key)),
            linked.Count(c => c == LinkCheck.Confirmed), listed.Count(f => checks.GetValueOrDefault(f.Key) == LinkCheck.Contradicted && checks.ContainsKey(f.Key)),
            linked.Count(c => c == LinkCheck.Unchecked));
    }

    /// <summary>The game a file is linked to; null when it isn't.</summary>
    public async Task<Romdex.Client.LinkedGame?> LinkedAsync(Guid fileId, CancellationToken ct) =>
        await KeyAsync(fileId, ct) is { } key ? (await LinkedAsync([key], ct)).GetValueOrDefault(key) : null;

    internal async Task<Dictionary<string, Romdex.Client.LinkedGame>> LinkedAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
        (await db.CopyLinks.AsNoTracking().Where(l => keys.Contains(l.Sha1))
            .Select(l => new
            {
                l.Sha1, l.EditionId, l.Edition!.GameId, l.Edition.Game!.SourceId, l.Edition.Game.Name, l.Edition.Platform!.Key, l.Method, l.Check, l.CheckedAs, l.Regions, l.DatRegions,
                VerifiedBy = db.VerifiedCopies.Where(v => v.Sha1 == l.Sha1 && v.EditionId == l.EditionId).Select(v => v.VerifiedBy).FirstOrDefault(),
            })
            .ToListAsync(ct))
        .ToDictionary(l => l.Sha1, l => new Romdex.Client.LinkedGame(l.GameId, l.SourceId, l.Name, l.Key, l.Method.ToString(), l.Check.ToString(), l.CheckedAs, l.EditionId,
                l.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries), l.DatRegions.Split(',', StringSplitOptions.RemoveEmptyEntries), l.VerifiedBy),
            StringComparer.Ordinal);

    /// <summary>
    /// Vouches for a linked file no verifier knows: its hashes are its game's, in the link's regions, as a DAT's dump's
    /// would be. The link becomes the person's, so matching again never changes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file isn't linked, or a verifier knows its hashes.</exception>
    public async Task VerifyAsync(Guid fileId, string by, CancellationToken ct)
    {
        var key = await KeyAsync(fileId, ct) ?? throw new InvalidOperationException("That file isn't in the library, or hasn't been read yet.");
        var link = await db.CopyLinks.FindAsync([key], ct) ?? throw new InvalidOperationException("It isn't linked to a game yet: match it first.");
        if (link.Check != LinkCheck.Unchecked)
            throw new InvalidOperationException(link.Check == LinkCheck.Confirmed ? "It's verified already." : "A verifier says it's another game: see Matching.");
        await db.VerifiedCopies.Where(v => v.Sha1 == key).ExecuteDeleteAsync(ct);
        db.VerifiedCopies.Add(new VerifiedCopy { Sha1 = key, EditionId = link.EditionId, Regions = link.Regions, DatRegions = link.DatRegions, VerifiedBy = by });
        link.Method = LinkMethod.Person;
        await db.SaveChangesAsync(ct);
        await CheckAsync(ct, key);
    }

    /// <summary>Takes back vouching for a copy: it's unverified again, unless a verifier knows it by now.</summary>
    /// <returns>Whether anyone had vouched for it.</returns>
    public async Task<bool> UnverifyAsync(string sha1, CancellationToken ct)
    {
        if (await db.VerifiedCopies.Where(v => v.Sha1 == sha1).ExecuteDeleteAsync(ct) == 0)
            return false;
        await CheckAsync(ct, sha1);
        return true;
    }

    /// <summary>
    /// Review's Matching list, by path: files with no game, each with the game its name found most like it, and files whose
    /// hashes say they're another game than their link, each with the game they say. Each says why, in a sentence.
    /// </summary>
    public async Task<Romdex.Client.GameReviewPage> ReviewAsync(int skip, int take, CancellationToken ct)
    {
        var facts = await FactsAsync(ct);
        var checks = await ChecksAsync(ct);
        var deferred = (await db.LibraryFiles.AsNoTracking().Where(f => f.DeferredAt != null).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        var listed = facts.Where(f => !deferred.Contains(f.Id))
            .Where(f => !checks.TryGetValue(f.Key, out var check) || check == LinkCheck.Contradicted)
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var page = listed.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 1000)).ToList();
        var linked = await LinkedAsync(page.Select(f => f.Key).ToList(), ct);
        var scheme = (await catalogue.PluginAsync(ct))?.Scheme;
        var lookups = scheme is null ? [] : await db.NameLookups.AsNoTracking().Where(l => l.Scheme == scheme).ToDictionaryAsync(l => (l.Platform, l.Key), ct);
        IReadOnlyList<NameCandidate> CandidatesOf(string? platform, string name) =>
            lookups.GetValueOrDefault((platform ?? "", Games.Key(name))) is { } lookup ? Candidates(lookup) : [];

        // What the hashes of each contradicted file say it is: the DATs' dump they match, and the game it's linked to.
        var said = page.Where(f => linked.GetValueOrDefault(f.Key)?.Check == nameof(LinkCheck.Contradicted))
            .ToDictionary(f => f.Id, f => f.Dats.FirstOrDefault(d => d.Name == linked[f.Key].CheckedAs) ?? f.Dats.FirstOrDefault());
        var titleIds = said.Values.OfType<DatDump>().Select(d => d.TitleId).Distinct().ToList();
        var datGames = await db.DatLinks.AsNoTracking().Where(l => titleIds.Contains(l.TitleId))
            .Select(l => new { l.TitleId, l.Edition!.Game!.SourceId, l.Edition.Game.Name }).ToDictionaryAsync(l => l.TitleId, ct);

        Romdex.Client.GameReviewFile Item(FileFacts f)
        {
            var link = linked.GetValueOrDefault(f.Key);
            if (link is not null && said.TryGetValue(f.Id, out var dump))
            {
                // Its DAT's dump's game: linked to it, or else what the dump's title found in the catalogue.
                var suggestion = dump is null ? null
                    : datGames.TryGetValue(dump.TitleId, out var game)
                        ? new Romdex.Client.GameSuggestion(game.SourceId, game.Name, true, Coarse(dump.Regions), 0.95, Api.CatalogueEndpoints.CatalogueCoverPath(game.SourceId))
                        : Suggest(f with { Name = dump.Title, Regions = dump.Regions }, CandidatesOf(f.Platform, dump.Title));
                var was = link.DatRegions.Count > 0 ? $" ({string.Join(", ", link.DatRegions)})" : "";
                return new Romdex.Client.GameReviewFile(f.Id, f.Path, f.Platform, f.Name, link, suggestion,
                    (dump?.Regions ?? []).Where(r => CatalogueRegion(r) is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    $"Matched as {link.Name}{was}, but its hashes say it's {link.CheckedAs ?? dump?.Name ?? "another game"}.");
            }
            var lookup = lookups.GetValueOrDefault((f.Platform ?? "", Games.Key(f.Name)));
            var candidates = lookup is null ? [] : Candidates(lookup);
            return new Romdex.Client.GameReviewFile(f.Id, f.Path, f.Platform, f.Name, link, Suggest(f, candidates),
                f.Regions.Where(r => CatalogueRegion(r) is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Reason(f, lookup, candidates));
        }

        return new Romdex.Client.GameReviewPage(page.Select(Item).ToList(), listed.Count);
    }

    // The other ways a name was searched for, as the end of a sentence: ", nor as “A”, “B” or “C”".
    private static string Tried(NameLookup lookup)
    {
        var tried = lookup.Tried.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(t => $"\u201c{t}\u201d").ToList();
        return tried.Count switch
        {
            0 => "",
            1 => $", nor as {tried[0]}",
            _ => $", nor as {string.Join(", ", tried[..^1])} or {tried[^1]}",
        };
    }

    /// <summary>Why a file has no game, in a sentence: what its platform, its name's lookup and its regions left undecided.</summary>
    internal static string Reason(FileFacts file, NameLookup? lookup, IReadOnlyList<NameCandidate> candidates)
    {
        if (file.Platform is null)
            return "Nothing says which platform it's for: not its folders, the files beside it, or a verifier.";
        if (lookup is null)
            return "It hasn't been looked for yet: Match again looks for it.";
        if (lookup.Result == NameLookupResult.Nothing)
            return $"Nothing was found for \u201c{file.Name}\u201d{Tried(lookup)}.";
        if (lookup.Result == NameLookupResult.Suggested)
            return $"No game is named \u201c{file.Name}\u201d, only some like it.";
        var regions = Coarse(file.Regions);
        if (Pick(candidates, file.Regions) is not { } game)
            return $"{candidates.Count(c => c.Exact)} games are named \u201c{file.Name}\u201d, and "
                   + (regions.Count == 0 ? "its name doesn't say its region." : "none came out in its region alone.");
        if (regions.Count == 0)
            return file.Dats.Count == 0 ? "Its name doesn't say its region, and no verifier knows it." : "Neither its name nor its verifier says its region.";
        return $"The catalogue doesn't list {game.Name} on {file.Platform}.";
    }

    // The game a file most likely is, of those its name found, with how sure that is; null when it found none.
    private static Romdex.Client.GameSuggestion? Suggest(FileFacts file, IReadOnlyList<NameCandidate> candidates)
    {
        var wanted = Coarse(file.Regions);
        var exact = candidates.Count(c => c.Exact);
        var best = candidates.Select(c => (Candidate: c, Confidence: Confidence(file.Name, c, wanted, exact)))
            .OrderByDescending(c => c.Confidence).FirstOrDefault();
        return best.Candidate is not { } game ? null
            : new Romdex.Client.GameSuggestion(game.Id, game.Name, game.Exact, game.Regions, Math.Round(best.Confidence, 2),
                Api.CatalogueEndpoints.CatalogueCoverPath(game.Id));
    }

    /// <summary>
    /// How sure a suggestion is, from 0 to 1. Named as the file is, it's sure but for doubt: other games named so too, no
    /// release on the file's platform, or none in a region the file's name has. Else by how near the names are.
    /// </summary>
    internal static double Confidence(string name, NameCandidate candidate, IReadOnlyCollection<string> regions, int exact)
    {
        var score = candidate.Exact ? (exact > 1 ? 0.85 : 1.0) : 0.9 * Likeness(name, candidate.Name);
        if (candidate.Regions.Count == 0)
            score *= 0.75;
        else if (regions.Count > 0 && !Overlap(regions, candidate.Regions))
            score *= 0.9;
        return Math.Clamp(score, 0, 1);
    }

    /// <summary>How alike two names are, from 0 to 1: by their letters, as <c>Games.Key</c> has them, or by their words where they're reordered.</summary>
    internal static double Likeness(string a, string b)
    {
        var (keyA, keyB) = (Games.Key(a), Games.Key(b));
        if (keyA.Length == 0 || keyB.Length == 0)
            return 0;
        if (keyA == keyB)
            return 1;
        var letters = 1 - (double)Distance(keyA, keyB) / Math.Max(keyA.Length, keyB.Length);
        var (ours, theirs) = (Words(a), Words(b));
        var words = ours.Count == 0 || theirs.Count == 0 ? 0 : (double)ours.Intersect(theirs).Count() / ours.Union(theirs).Count();
        return Math.Max(letters, words);
    }

    private static HashSet<string> Words(string name) =>
        new string(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // Levenshtein's distance: the fewest letters added, taken away or changed to make one the other.
    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    // Each link's check, by its key. A link someone made stands, whatever the hashes say: they've decided.
    private async Task<Dictionary<string, LinkCheck>> ChecksAsync(CancellationToken ct) =>
        (await db.CopyLinks.AsNoTracking().Select(l => new { l.Sha1, l.Check, l.Method }).ToListAsync(ct))
        .ToDictionary(l => l.Sha1, l => l.Method == LinkMethod.Person && l.Check == LinkCheck.Contradicted ? LinkCheck.Confirmed : l.Check, StringComparer.Ordinal);

    /// <summary>The suggestions for a file's name on its platform, from its lookup, best first; empty when there's none.</summary>
    internal static IReadOnlyList<NameCandidate> Candidates(NameLookup lookup)
    {
        try
        {
            return JsonSerializer.Deserialize<List<NameCandidate>>(lookup.CandidatesJson, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // The one game named so. Of several, the one that came out in a region the file's name has; where that leaves
    // more than one, or the name has none, the one that came out much more widely than the rest, as a game's main
    // entry does beside its re-releases. Else none: they're suggestions.
    private static NameCandidate? Pick(IReadOnlyList<NameCandidate> candidates, IReadOnlyList<string> regions)
    {
        var exact = candidates.Where(c => c.Exact).ToList();
        if (exact.Count <= 1)
            return exact.FirstOrDefault();
        var wanted = regions.Select(CatalogueRegion).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0)
            return Widest(exact);
        var there = exact.Where(c => c.Regions.Any(wanted.Contains)).ToList();
        if (there.Count >= 1)
            return there.Count == 1 ? there[0] : Widest(there);
        // None out there by name, but one out everywhere.
        var everywhere = exact.Where(c => c.Regions.Contains(CatalogueRegions.Worldwide)).ToList();
        return everywhere.Count == 1 ? everywhere[0] : null;
    }

    // The one out in more regions than any other, by at least two; null when none is.
    private static NameCandidate? Widest(IReadOnlyList<NameCandidate> candidates)
    {
        var ordered = candidates.OrderByDescending(c => c.Regions.Count).ToList();
        return ordered.Count == 1 || ordered[0].Regions.Count >= ordered[1].Regions.Count + 2 ? ordered[0] : null;
    }

    private async Task<NameLookup> LookUpAsync(string scheme, string platform, string key, string name, NameLookup? lookup, CancellationToken ct)
    {
        var platformKey = platform.Length == 0 ? null : platform;
        var found = (await catalogue.SearchAsync(name, platformKey, 20, ct) ?? []).ToList();
        // A name with a subtitle the catalogue writes otherwise, as Dr Kawashima's Brain Training: How Old Is Your Brain
        // is IGDB's Brain Age, with the whole as one of its other names: found by its main title.
        if (!found.Any(f => GameNames.Of(f.Game).Matches(name)) && name.IndexOf(':') is var colon and > 2)
            found.AddRange((await catalogue.SearchAsync(name[..colon].Trim(), platformKey, 20, ct) ?? []).Where(f => found.All(g => g.Game.Id != f.Game.Id)));
        // Still no game named so: searched as the catalogue may write it, as Club House Games is IGDB's Clubhouse Games
        // and Sonic Colours its Sonic Colors, until one is named as searched. What only those find is a suggestion,
        // never linked by itself.
        var respelled = new HashSet<string>(StringComparer.Ordinal);
        var tried = new List<string>();
        if (!found.Any(f => GameNames.Of(f.Game).Matches(name)))
            foreach (var other in Respellings(name))
            {
                tried.Add(other);
                var more = (await catalogue.SearchAsync(other, platformKey, 20, ct) ?? []).Where(f => found.All(g => g.Game.Id != f.Game.Id)).ToList();
                found.AddRange(more);
                respelled.UnionWith(more.Select(f => f.Game.Id));
                if (more.Any(f => GameNames.Of(f.Game).Matches(other)))
                    break;
            }
        var sources = platform.Length == 0 ? null
            : (await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme && s.Platform!.Key == platform).Select(s => s.SourceId).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        // Named so only where its words are the name's, whatever their order or punctuation: Clubhouse Games isn't Club
        // House Games, though it's likely it, so it's only suggested.
        var candidates = found.Select(f => new NameCandidate(f.Game.Id, f.Game.Name,
                !respelled.Contains(f.Game.Id) && GameNames.Of(f.Game).MatchesWords(name),
                f.Game.Releases.Where(r => sources is null || sources.Contains(r.PlatformId)).Select(r => r.Region).OfType<string>().Distinct().ToList()))
            .ToList();
        // Every game named so, then the few of the rest most like it.
        var kept = candidates.Where(c => c.Exact).Concat(candidates.Where(c => !c.Exact).OrderByDescending(c => Likeness(name, c.Name)).Take(Suggestions)).ToList();
        if (lookup is null)
        {
            lookup = new NameLookup { Platform = platform, Key = key, Name = name, Scheme = scheme };
            db.NameLookups.Add(lookup);
        }
        lookup.Name = name;
        lookup.Result = kept.Any(c => c.Exact) ? NameLookupResult.Found : kept.Count > 0 ? NameLookupResult.Suggested : NameLookupResult.Nothing;
        lookup.CandidatesJson = JsonSerializer.Serialize(kept, Json);
        lookup.Tried = string.Join('|', tried);
        lookup.LookedUpAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return lookup;
    }

    /// <summary>
    /// Other ways a name may be written, to search for when it finds nothing named so, likeliest first: in the other
    /// English spelling, either way (Colours as Colors, Colors as Colours); with its numbers written the other way (7 as
    /// VII, VII as 7); and with each two words side by side written as one (Club House as Clubhouse).
    /// </summary>
    internal static IEnumerable<string> Respellings(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var others = new List<string>
        {
            string.Join(' ', words.Select(American)),
            string.Join(' ', words.Select(British)),
            string.Join(' ', words.Select((w, i) => OtherNumber(w, i == words.Length - 1))),
        };
        for (var i = 0; i + 1 < words.Length; i++)
            if (words[i].All(char.IsLetter) && words[i + 1].All(char.IsLetter))
                others.Add(string.Join(' ', words[..i].Append(words[i] + words[i + 1].ToLowerInvariant()).Concat(words[(i + 2)..])));
        foreach (var other in others)
            if (seen.Add(other))
                yield return other;
    }

    // Words spelt one way in Britain and another in America, as Britain spells them; endings that differ are below.
    private static readonly Dictionary<string, string> BritishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["centre"] = "center", ["centres"] = "centers", ["theatre"] = "theater", ["metre"] = "meter", ["fibre"] = "fiber", ["spectre"] = "specter",
        ["sabre"] = "saber", ["calibre"] = "caliber", ["defence"] = "defense", ["offence"] = "offense", ["licence"] = "license", ["grey"] = "gray",
        ["programme"] = "program", ["aluminium"] = "aluminum", ["tyre"] = "tire", ["tyres"] = "tires", ["pyjamas"] = "pajamas", ["mum"] = "mom",
        ["manoeuvre"] = "maneuver", ["plough"] = "plow", ["jewellery"] = "jewelry", ["travelling"] = "traveling", ["travelled"] = "traveled",
        ["traveller"] = "traveler", ["travellers"] = "travelers", ["catalogue"] = "catalog", ["cheque"] = "check", ["kerb"] = "curb",
        ["sceptic"] = "skeptic", ["moustache"] = "mustache", ["axe"] = "ax", ["storey"] = "story", ["cosy"] = "cozy",
    };

    private static readonly Dictionary<string, string> AmericanWords =
        BritishWords.Where(w => w.Key != "storey" && w.Value != "check" && w.Value != "ax").ToDictionary(w => w.Value, w => w.Key, StringComparer.OrdinalIgnoreCase);

    // Words America spells with -or that Britain spells with -our; others, such as actor, are the same in both.
    private static readonly HashSet<string> OurWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "honor", "armor", "harbor", "flavor", "favor", "labor", "rumor", "vapor", "valor", "behavior", "neighbor", "savior",
        "humor", "splendor", "endeavor", "odor", "rigor", "parlor", "clamor", "fervor", "vigor", "ardor", "candor", "glamor",
    };

    // Words ending as British spellings do that aren't them, such as promise; and as American ones do, such as size.
    private static readonly HashSet<string> NotBritish = new(StringComparer.OrdinalIgnoreCase)
    {
        "advertise", "advise", "chastise", "comprise", "compromise", "despise", "devise", "disguise", "enterprise", "excise", "exercise",
        "expertise", "franchise", "improvise", "merchandise", "otherwise", "premise", "promise", "revise", "supervise", "surmise",
        "surprise", "televise", "paradise", "precise", "concise", "treatise", "likewise", "clockwise", "noise", "praise", "raise", "poise",
        "capsize", "seize", "prize", "size", "baize",
    };

    private static readonly (string British, string American)[] Endings =
    [
        ("isations", "izations"), ("isation", "ization"), ("ising", "izing"), ("ised", "ized"), ("ises", "izes"), ("ise", "ize"),
        ("ours", "ors"), ("oured", "ored"), ("ouring", "oring"), ("our", "or"), ("yse", "yze"),
    ];

    // A word as America spells it, as colour is color and realise realize; as it was where it isn't British.
    private static string American(string word) => Respell(word, toAmerican: true);

    // A word as Britain spells it, as color is colour and realize realise; as it was where it isn't American.
    private static string British(string word) => Respell(word, toAmerican: false);

    private static string Respell(string word, bool toAmerican)
    {
        var (bare, tail) = Bare(word);
        if ((toAmerican ? BritishWords : AmericanWords).TryGetValue(bare, out var whole))
            return Cased(bare, whole) + tail;
        foreach (var (british, american) in Endings)
        {
            var (from, to) = toAmerican ? (british, american) : (american, british);
            if (!bare.EndsWith(from, StringComparison.OrdinalIgnoreCase) || bare.Length - from.Length < 3)
                continue;
            var stem = bare[..^from.Length];
            if (british.StartsWith('o'))
            {
                // Colour and color: by the word, as -our and -or both end many words that never change.
                if (!OurWords.Contains(stem + "or"))
                    return word;
            }
            else if (NotBritish.Contains(stem + (british.StartsWith('i') ? "ise" : "yse")) || NotBritish.Contains(stem + (british.StartsWith('i') ? "ize" : "yze"))
                     || stem.Length < 4)
                return word;
            return Cased(bare, stem + to) + tail;
        }
        return word;
    }

    private static readonly string[] Roman = ["", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII", "XIII", "XIV", "XV", "XVI", "XVII", "XVIII", "XIX", "XX"];

    // A number from 1 to 20 written the other way: 7 as VII, VII as 7. I, V and X alone are only numbers last in a name,
    // as in Final Fantasy V; elsewhere they're as likely letters or a word.
    private static string OtherNumber(string word, bool last)
    {
        var (bare, tail) = Bare(word);
        if (int.TryParse(bare, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 20)
            return Roman[n] + tail;
        var at = Array.IndexOf(Roman, bare.ToUpperInvariant());
        return at >= 1 && (bare.Length > 1 || last) && bare.All(char.IsUpper) ? at.ToString(System.Globalization.CultureInfo.InvariantCulture) + tail : word;
    }

    // A word without the punctuation after it, such as the colon before a subtitle, and that punctuation.
    private static (string Bare, string Tail) Bare(string word)
    {
        var end = word.Length;
        while (end > 0 && !char.IsLetterOrDigit(word[end - 1]))
            end--;
        return (word[..end], word[end..]);
    }

    private static string Cased(string like, string word) =>
        like.Length == 0 || word.Length == 0 ? word
        : like.Length > 1 && like.All(c => !char.IsLetter(c) || char.IsUpper(c)) ? word.ToUpperInvariant()
        : char.IsUpper(like[0]) ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    private async Task<Guid?> EditionAsync(Guid gameId, string platform, CancellationToken ct) =>
        await db.Editions.Where(e => e.GameId == gameId && e.Platform!.Key == platform).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);

    /// <summary>A file's key: its largest content's SHA-1. Null when it isn't in the library or hasn't been read.</summary>
    internal async Task<string?> KeyAsync(Guid fileId, CancellationToken ct) =>
        await db.LibraryContents.AsNoTracking().Where(c => c.LibraryFileId == fileId)
            .OrderByDescending(c => c.Size).ThenBy(c => c.Sha1).Select(c => c.Sha1).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Every file the library can identify: read, not hidden, and not a BIOS. Each with its key, its platform (by its
    /// DAT's system, else by its extension where only one platform has it, else by the files around it, else by its
    /// folders' names), and its name and regions.
    /// </summary>
    internal async Task<IReadOnlyList<FileFacts>> FactsAsync(CancellationToken ct)
    {
        var files = await db.LibraryFiles.AsNoTracking().Where(f => f.HiddenAt == null && f.Error == null && f.HashedAt != null)
            .Select(f => new { f.Id, f.Path }).ToListAsync(ct);
        var largest = (await db.LibraryContents.AsNoTracking().Select(c => new { c.LibraryFileId, c.Sha1, c.Size, c.Entry }).ToListAsync(ct))
            .GroupBy(c => c.LibraryFileId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Size).ThenBy(c => c.Sha1, StringComparer.Ordinal).First());
        var keys = largest.ToDictionary(c => c.Key, c => c.Value.Sha1);
        var matched = (await db.LibraryMatches.AsNoTracking()
                .Select(m => new { m.Content!.LibraryFileId, System = m.DumpFile!.Dump!.SystemId, m.DumpFile.Dump.Kinds }).Distinct().ToListAsync(ct))
            .ToLookup(m => m.LibraryFileId);
        var systems = await db.Systems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => new { s.Name, s.BiosForId }, ct);
        // The DATs' own matches, not links people made, with what each dump is.
        var datDumps = (await db.LibraryMatches.AsNoTracking().Where(m => m.ManualMatchId == null)
                .Select(m => new { m.Content!.LibraryFileId, m.DumpFile!.DumpId, m.DumpFile.Dump!.TitleId, m.DumpFile.Dump.Name, Title = m.DumpFile.Dump.Title!.Name, m.DumpFile.Dump.Regions, m.DumpFile.Dump.SystemId })
                .Distinct().ToListAsync(ct))
            .ToLookup(m => m.LibraryFileId, m => new DatDump(m.DumpId, m.TitleId, m.Name, DumpNames.Display(m.Title),
                m.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), VirtualConsole.HostOf(m.Name, PlatformOfDat(m.SystemId))));

        string? PlatformOfDat(Guid systemId) =>
            systems.TryGetValue(systemId, out var s) && s.BiosForId is null ? KnownSystems.Find(s.Name)?.Short : null;

        // A file's platform by its extension, where only one platform's games have it, such as .gba, inside an archive by
        // its largest file's; it's no BIOS's.
        string? PlatformOfExtension(Guid fileId, string path) =>
            PlatformFiles.PlatformOf(path) ?? (largest.GetValueOrDefault(fileId)?.Entry is { } entry ? PlatformFiles.PlatformOf(entry) : null);

        // A file's platform by its DAT, else by its extension; and each folder's by most of the files in it either says.
        var byFile = new Dictionary<Guid, string>();
        var folders = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var dumps = matched[file.Id].ToList();
            if ((dumps.Select(d => PlatformOfDat(d.System)).OfType<string>().FirstOrDefault() ?? PlatformOfExtension(file.Id, file.Path)) is not { } platform)
                continue;
            byFile[file.Id] = platform;
            for (var folder = Folder(file.Path); folder is not null; folder = Folder(folder))
            {
                var counts = folders.TryGetValue(folder, out var c) ? c : folders[folder] = new Dictionary<string, int>(StringComparer.Ordinal);
                counts[platform] = counts.GetValueOrDefault(platform) + 1;
            }
        }

        string? PlatformOfFolder(string path)
        {
            for (var folder = Folder(path); folder is not null; folder = Folder(folder))
            {
                if (folders.TryGetValue(folder, out var counts) && counts.MaxBy(c => c.Value) is var (platform, n) && n * 2 > counts.Values.Sum())
                    return platform;
                if (FolderNames.TryGetValue(Games.Key(System.IO.Path.GetFileName(folder)), out var named))
                    return named;
            }
            return null;
        }

        var facts = new List<FileFacts>();
        foreach (var file in files)
        {
            if (!keys.TryGetValue(file.Id, out var key))
                continue;
            // A BIOS, by its DAT or by its name as emulators look for it, is no game.
            if (matched[file.Id].Any(m => (m.Kinds & DumpKinds.Bios) != 0 || systems.TryGetValue(m.System, out var s) && s.BiosForId is not null)
                || PlatformFiles.IsBios(file.Path) || largest.GetValueOrDefault(file.Id)?.Entry is { } inside && PlatformFiles.IsBios(inside))
                continue;
            var (name, regions) = NameOf(file.Path);
            if (name.Length == 0)
                continue;
            // One that came out on another platform, such as on the Wii U's Virtual Console, is that platform's release
            // of the game, by its DAT's dump or else its own name.
            var dats = datDumps[file.Id].DistinctBy(d => d.DumpId).ToList();
            var platform = byFile.GetValueOrDefault(file.Id) ?? PlatformOfFolder(file.Path);
            platform = dats.Select(d => d.Host).FirstOrDefault(h => h is not null)
                       ?? (dats.Count == 0 ? VirtualConsole.HostOf(System.IO.Path.GetFileNameWithoutExtension(file.Path), platform) : null) ?? platform;
            facts.Add(new FileFacts(file.Id, file.Path, key, platform, name, regions, dats));
        }
        return facts;
    }

    /// <summary>
    /// What a file is named, to search for, and the regions its name has: its name without its tags, with articles in
    /// front, as <c>Legend of Zelda, The (USA)</c> is <c>The Legend of Zelda</c>. A name that says nothing, such as a
    /// disc's <c>Track 01</c>, is its folder's.
    /// </summary>
    internal static (string Name, IReadOnlyList<string> Regions) NameOf(string path)
    {
        var parsed = DumpNames.Parse(Path.GetFileNameWithoutExtension(path).Replace('_', ' '));
        if (Generic().IsMatch(parsed.Title) && Folder(path) is { } folder)
        {
            var outer = DumpNames.Parse(Path.GetFileName(folder).Replace('_', ' '));
            parsed = outer with { Regions = parsed.Regions.Count > 0 ? parsed.Regions : outer.Regions };
        }
        var name = DumpNames.Display(parsed.Title).Trim();
        return Generic().IsMatch(name) ? ("", []) : (name, parsed.Regions);
    }

    /// <summary>A DAT's region, such as <c>USA</c> or <c>France</c>, as the catalogue's coarser ones have it; null for one that doesn't say.</summary>
    internal static string? CatalogueRegion(string region) => region switch
    {
        "World" => CatalogueRegions.Worldwide,
        "USA" or "Canada" => CatalogueRegions.NorthAmerica,
        "Japan" => CatalogueRegions.Japan,
        "Australia" => CatalogueRegions.Australia,
        "New Zealand" => CatalogueRegions.NewZealand,
        "Korea" => CatalogueRegions.Korea,
        "China" or "Taiwan" or "Hong Kong" => CatalogueRegions.China,
        "Brazil" => CatalogueRegions.Brazil,
        "Asia" or "Singapore" or "Thailand" or "Indonesia" or "India" => CatalogueRegions.Asia,
        "Unknown" or "Latin America" or "Mexico" or "Argentina" or "South Africa" or "Israel" or "United Arab Emirates" => null,
        _ => CatalogueRegions.Europe,
    };

    // A game's name and its other names, as keys.
    private static string? Igdb(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)?.GetValueOrDefault("igdb");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Folder(string path) => path.LastIndexOf('/') is var i and > 0 ? path[..i] : null;

    // Folders named for a platform, as the library layouts name them (RomM, ES-DE, Batocera, MiSTer, DAT names).
    private static readonly Dictionary<string, string> FolderNames = BuildFolderNames();

    private static Dictionary<string, string> BuildFolderNames()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string name, string platform)
        {
            if (Games.Key(name) is { Length: > 0 } key)
                names.TryAdd(key, platform);
        }
        foreach (var system in KnownSystems.All)
        {
            Add(system.Short, system.Short);
            Add(system.Name, system.Short);
            foreach (var dat in system.Dats)
            {
                Add(dat, system.Short);
                Add(dat[(dat.IndexOf(" - ", StringComparison.Ordinal) + 3)..], system.Short);
            }
            foreach (var also in system.Also ?? [])
                Add(also, system.Short);
        }
        foreach (var (name, platform) in new[]
                 {
                     ("famicom", "NES"), ("fc", "NES"), ("sfc", "SNES"), ("ngc", "GC"), ("gamecube", "GC"), ("wiiu", "Wii U"), ("nds", "DS"),
                     ("n3ds", "3DS"), ("psx", "PS1"), ("ps", "PS1"), ("playstation", "PS1"), ("psvita", "PSV"), ("vita", "PSV"),
                     ("megadrive", "MD"), ("genesis", "MD"), ("mastersystem", "SMS"), ("gamegear", "GG"), ("sega32x", "32X"),
                     ("segacd", "MCD"), ("megacd", "MCD"), ("saturn", "SAT"), ("dreamcast", "DC"), ("xbox360", "X360"),
                     ("pcengine", "PCE"), ("tg16", "PCE"), ("turbografx16", "PCE"), ("pcenginecd", "PCECD"), ("tgcd", "PCECD"),
                     ("pcfx", "PC-FX"), ("neogeocd", "NGCD"), ("ngp", "NGP"), ("ngpc", "NGPC"), ("wonderswan", "WS"),
                     ("wonderswancolor", "WSC"), ("atari2600", "2600"), ("atari7800", "7800"), ("atarilynx", "Lynx"),
                     ("atarijaguar", "Jaguar"), ("colecovision", "CV"), ("virtualboy", "VB"), ("gb", "GB"), ("gbc", "GBC"), ("gba", "GBA"),
                 })
            Add(name, platform);
        return names;
    }

    // A name that says nothing of the game, such as a disc's track or a numbered file.
    [GeneratedRegex(@"^\s*((track|disc|disk|cd)\s*)?\d*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Generic();
}
