using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Romdex.Client;
using Romdex.Core.Data;
using DownloadState = Romdex.Core.Data.DownloadState;
using Romdex.Core.Library;
using Romdex.Core.Apps;
using Romdex.Core.Catalogue;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Downloads;

/// <summary>
/// Takes one staged item to the library: identifies it by hash, decides whether it's wanted, converts it if its system
/// says to, has the igir worker file it, and records what it filed. Anything that matches nothing, is incomplete or
/// isn't what was asked for is held for review, and filed only if someone accepts it.
/// </summary>
public sealed class DownloadPipeline(
    RomdexDbContext db,
    ContainerReader reader,
    IFilingWorker worker,
    Filing filing,
    LibraryFolders folders,
    LibraryViewBuilder views,
    LibraryScanner scanner,
    LibraryMatcher matcher,
    ConnectorPlugins connectors,
    AppSync appSync,
    TaskQueue tasks,
    DownloadService downloads,
    DownloadSignal signal,
    PlatformFormats formats,
    Preferences preferences,
    LibraryEditions editions,
    LibraryIdentifier identifier,
    IOptions<RomdexOptions> options,
    ILogger<DownloadPipeline> logger)
{
    // Sheets a CHD makes up its own of, so the DAT's can't be expected: a disc in a CHD is whole when its tracks are.
    private static readonly string[] Sheets = [".cue", ".gdi"];

    /// <summary>A staged file, or a file inside a staged archive, hashed.</summary>
    private sealed record Staged(string Path, Container Container, ContentHashes? Hashes, string? Error)
    {
        /// <summary>The dump files it is, and whether each matched only without its header.</summary>
        public List<(DumpFile File, bool Headerless)> Matches { get; } = [];
    }

    /// <param name="accepted">Someone accepted it from review: it's filed as what it is, even if it isn't what was asked for.</param>
    public async Task RunAsync(Download item, bool accepted, IProgress<string> progress, CancellationToken ct)
    {
        var directory = StagingDirectory(item);
        if (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any())
        {
            // The plugin's fetching went wrong, not the offer: tried again when it's looked for again.
            item.FetchFailed = true;
            await SetAsync(item, DownloadState.Failed, "The plugin staged nothing.", ct);
            return;
        }

        progress.Report($"Identifying {item.Name}");
        var staged = await HashAsync(directory, ct);
        var (whole, partial) = await IdentifyAsync(staged, ct);
        item.FilesJson = JsonSerializer.Serialize(staged.Select(Info).ToList(), RomdexJson.Options);
        // Identified afresh each run, as the catalogue may have changed since.
        db.DownloadDumps.RemoveRange(item.Dumps);
        item.Dumps.Clear();
        await db.SaveChangesAsync(ct);

        // A game asked for by its name, that no verifier knows, is taken by its name and the platform's formats.
        if (item.EditionId is { } editionId && await ByNameAsync(item, editionId, accepted, staged, whole, partial, directory, progress, ct))
            return;

        if (whole.Count == 0)
        {
            var message = partial.Count > 0
                ? $"It's incomplete: {partial[0].Dump.Name} is missing {Names(partial[0].Missing)}."
                : staged.All(s => s.Error is not null) ? "None of its files could be read." : "It matches nothing in the catalogue.";
            var reason = partial.Count > 0 ? HoldReason.Incomplete : staged.All(s => s.Error is not null) ? HoldReason.Unreadable : HoldReason.Unmatched;
            await SetAsync(item, DownloadState.NeedsReview, message, ct, reason);
            return;
        }

        foreach (var dump in whole)
            item.Dumps.Add(new DownloadDump { DumpId = dump.Id, Alternative = false });

        // Decide: a dump already in the library isn't filed again; another dump of a title you have is an
        // alternative, which each system files, holds or discards.
        var toFile = new List<(Dump Dump, CatalogueSystem System, FilingSettings Settings)>();
        var notes = new List<string>();
        foreach (var dump in whole)
        {
            var system = (await db.Systems.FindAsync([dump.SystemId], ct))!;
            var owner = system.BiosForId is { } parentId ? (await db.Systems.FindAsync([parentId], ct))! : system;
            var settings = await filing.GetAsync(owner.Name, ct);
            var (status, alternative) = await StandingAsync(owner.Id, dump, ct);
            item.Dumps.First(d => d.DumpId == dump.Id).Alternative = alternative;
            if (status == DumpStatus.Good)
            {
                notes.Add($"{dump.Name} is already in the library");
                continue;
            }
            if (alternative && settings.Alternatives == AlternativePolicy.Discard && !accepted)
            {
                notes.Add($"{dump.Name} is another dump of a game you have, which {owner.Name} discards");
                continue;
            }
            toFile.Add((dump, system, settings));
        }
        if (toFile.Count == 0)
        {
            DeleteStaging(directory);
            await SetAsync(item, DownloadState.Discarded, Sentence(notes), ct);
            return;
        }

        await db.SaveChangesAsync(ct);
        var filed = new List<string>();
        foreach (var (dump, system, settings) in toFile)
        {
            if (settings.Storage is StorageFormat.Chd or StorageFormat.Rvz)
            {
                progress.Report($"Converting {dump.Name} to {settings.Storage.ToString().ToUpperInvariant()}");
                var dumpFiles = await db.DumpFiles.AsNoTracking().Where(f => f.DumpId == dump.Id).ToListAsync(ct);
                if (await ConvertAsync(item, directory, staged, dump, dumpFiles, settings.Storage, ct) is { } note)
                    notes.Add(note);
            }
            progress.Report($"Filing {dump.Name}");
            var mode = settings.Storage switch
            {
                StorageFormat.Loose => FilingMode.Extract,
                StorageFormat.Zip => FilingMode.Zip,
                _ => FilingMode.Move,
            };
            // igir only looks for headers inside an archive when it writes the files out of it, and moves an archive
            // whole, extras and all; either way, that dump is zipped afresh.
            if (mode == FilingMode.Move && NeedsRewriting(staged, dump))
                mode = FilingMode.Zip;
            var files = await db.DumpFiles.AsNoTracking().Where(f => f.DumpId == dump.Id).ToListAsync(ct);
            // Where the library's layout keeps the rest of the system's games, or its BIOS files.
            var folder = await folders.ForAsync(system, dump.Kinds.HasFlag(DumpKinds.Bios), [.. files.Select(f => f.Name)], ct);
            var result = await worker.FileAsync(new FileRequest(item.StagingDirectory, OneEntryDat.For(system.Name, dump, files), folder, mode), ct);
            if (result.Files.Count == 0)
                throw new FilingWorkerException($"igir filed nothing for {dump.Name}.");
            item.Dumps.First(d => d.DumpId == dump.Id).FiledPaths = string.Join('|', result.Files);
            filed.AddRange(result.Files);
            logger.LogInformation("[{Item}] Filed {Dump} as {Paths}", item.Name, dump.Name, string.Join(", ", result.Files));
        }

        progress.Report($"Recording {item.Name}");
        await scanner.ScanPathsAsync(filed, ct);
        // The scan lets go of everything it tracked, the item included.
        db.Update(item);
        await matcher.MatchAsync(ct);
        foreach (var (dump, system, _) in toFile)
            if ((await StandingAsync(system.BiosForId ?? system.Id, dump, ct)).Status != DumpStatus.Good)
                throw new FilingWorkerException($"{dump.Name} was filed but doesn't verify in the library. Look at {string.Join(", ", filed)}.");

        // What's of the game asked for is linked to it now, so the request knows it's in. Another game someone accepted
        // in its place isn't that game: identifying the library links it to its own.
        if (item.EditionId is { } askedEdition && await OfGameAsync(askedEdition, toFile.Select(f => f.Dump), ct) is { Count: > 0 } asked)
        {
            var ids = asked.Select(d => d.Id).ToHashSet();
            var paths = item.Dumps.Where(d => ids.Contains(d.DumpId) && d.FiledPaths is not null).SelectMany(d => d.FiledPaths!.Split('|')).ToList();
            await LinkAsync(askedEdition, paths, asked.SelectMany(d => d.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries)).Distinct().ToList(), LinkCheck.Confirmed, ct);
        }

        DeleteStaging(directory);
        notes.Insert(0, $"Filed {Names(toFile.Select(f => f.Dump.Name))}");
        if (await ReplaceAsync(item, filed, toFile.Select(f => f.Dump.Id).ToHashSet(), ct) is { } replaced)
            notes.Add(replaced);
        await SetAsync(item, DownloadState.Filed, Sentence(notes), ct);

        // The connected app, if any, scans for it and gives its ID; a metadata plugin, if any, finds its cover.
        if (await connectors.GetActiveAsync(ct) is not null)
            appSync.Add(filed);
        await ArtLookupTask.QueueIfUsefulAsync(db, tasks, ct);
    }

    /// <summary>
    /// Deletes the library files a download fetched from Review replaces, such as an unverified copy, now that what replaces
    /// them is filed and verifies. A file it was filed over stays, and so does one that holds another game too.
    /// Returns a note for the item's message, if any went.
    /// </summary>
    private async Task<string?> ReplaceAsync(Download item, List<string> filed, HashSet<Guid> dumpIds, CancellationToken ct)
    {
        if (item.Replaces is null)
            return null;
        var gone = new List<string>();
        foreach (var id in item.Replaces.Split('|').Select(Guid.Parse))
        {
            if (await db.LibraryFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is not { } file || filed.Contains(file.Path))
                continue;
            if (await db.LibraryMatches.AnyAsync(m => m.Content!.LibraryFileId == id && m.ManualMatchId == null && !dumpIds.Contains(m.DumpFile!.DumpId), ct))
            {
                logger.LogInformation("[{Item}] Kept {Path}, which it replaces, as it holds another game too", item.Name, file.Path);
                continue;
            }
            await downloads.DeleteFromLibraryAsync(file, ct, $"Replaced by {item.Name}, and deleted.");
            gone.Add(file.Path);
        }
        // Deleting lets go of everything the context tracked, the item included.
        db.Update(item);
        if (gone.Count == 0)
            return null;
        await matcher.MatchAsync(ct);
        return $"replacing {Names(gone)}, now deleted";
    }

    /// <summary>
    /// Converts a staged disc to CHD or RVZ, in staging, and keeps the result only if what it holds matches the DAT;
    /// else the disc is filed as it came. Returns a note for the item's message, if there's something to say.
    /// </summary>
    private async Task<string?> ConvertAsync(Download item, string directory, List<Staged> staged, Dump dump, IReadOnlyList<DumpFile> files, StorageFormat format,
        CancellationToken ct)
    {
        var target = format == StorageFormat.Chd ? Container.Chd : Container.Rvz;
        var own = staged.Where(s => s.Matches.Any(m => m.File.DumpId == dump.Id)).ToList();
        if (own.Any(s => s.Container == target))
            return null;
        if (own.Any(s => s.Container != Container.Raw))
            return $"{dump.Name} came in an archive, so it's filed as it is rather than as {format.ToString().ToUpperInvariant()}";
        var source = format == StorageFormat.Chd
            ? files.FirstOrDefault(f => Sheets.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase))
              ?? files.FirstOrDefault(f => Path.GetExtension(f.Name).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            : files.FirstOrDefault(f => Path.GetExtension(f.Name) is ".iso" or ".gcm");
        if (source is null)
            return $"{dump.Name} isn't a disc image {format.ToString().ToUpperInvariant()} can be made from, so it's filed as it is";

        // The tool reads the cue sheet's own file names, which are the DAT's, so the files take those names first, in a
        // folder of their own.
        var folder = $"convert-{dump.Id:N}";
        Directory.CreateDirectory(Path.Combine(directory, folder));
        // The worker runs as another user and writes the converted file here.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(directory, folder), (UnixFileMode)0b111_111_111);
        foreach (var file in files)
            if (own.FirstOrDefault(s => s.Matches.Any(m => m.File.Id == file.Id)) is { } match)
                File.Move(Path.Combine(directory, match.Path), Path.Combine(directory, folder, file.Name), overwrite: true);

        var kind = format.ToString().ToLowerInvariant();
        ConvertResult converted;
        IReadOnlyList<ContentHashes> contents;
        try
        {
            converted = await worker.ConvertAsync(new ConvertRequest(item.StagingDirectory, kind, $"{folder}/{source.Name}"), ct);
            contents = (await worker.ReadAsync(new ReadRequest("staging", $"{item.StagingDirectory}/{converted.File}"), ct)).Contents;
        }
        catch (FilingWorkerException e)
        {
            // The tool failed, or made something it can't read back. The originals are untouched, so they're filed; what
            // it made, beside them, goes.
            File.Delete(Path.Combine(directory, folder, Path.ChangeExtension(source.Name, "." + kind)));
            logger.LogWarning("[{Item}] {Dump} couldn't be converted to {Format}, so the original is kept: {Reason}", item.Name, dump.Name, kind, e.Message);
            return $"{dump.Name} couldn't be converted to {kind.ToUpperInvariant()}, so it's filed as it came";
        }
        var verified = files.Where(f => !(format == StorageFormat.Chd && Sheets.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase)))
            .All(f => contents.Any(c => Same(c.Sha1, c.Md5, c.Crc32, c.Size, f)));
        var convertedPath = Path.Combine(directory, converted.File);
        if (!verified)
        {
            File.Delete(convertedPath);
            logger.LogWarning("[{Item}] {Dump} as {Format} didn't match the DAT, so the original is kept", item.Name, dump.Name, kind);
            return $"{dump.Name} didn't match the DAT once converted to {kind.ToUpperInvariant()}, so it's filed as it came";
        }
        // Verified, the originals can go: only the converted file is left for igir to file.
        foreach (var file in files)
            File.Delete(Path.Combine(directory, folder, file.Name));
        return null;
    }

    /// <summary>
    /// An arrival for a game asked for by its name (an edition). One a verifier knows is left to the DATs' way, filed
    /// under the DAT's name, when it's this game (by the DATs' link, or by its name); another game is held. One no
    /// verifier knows is taken when its name says it's the game, it's in a format the platform takes, and the platform
    /// doesn't take verified dumps only; it's then filed under the catalogue's name, with the tags from its own name,
    /// such as its regions, and linked to the game. True once it's dealt with; false to go on the DATs' way.
    /// </summary>
    /// <summary>The dumps that are the game on its platform: their DAT titles are linked to it, or their names are its.</summary>
    private async Task<List<Dump>> OfGameAsync(Guid editionId, IEnumerable<Dump> dumps, CancellationToken ct)
    {
        if (await db.Editions.AsNoTracking().Where(e => e.Id == editionId).Select(e => new { e.Game!.Name, e.Game.OtherNamesJson }).FirstOrDefaultAsync(ct) is not { } game)
            return [];
        var names = GameNames.Of(game.Name, game.OtherNamesJson);
        var linked = (await db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.TitleId).ToListAsync(ct)).ToHashSet();
        return dumps.Where(d => linked.Contains(d.TitleId) || names.Matches(DumpNames.Display(DumpNames.Parse(d.Name).Title))).ToList();
    }

    private async Task<bool> ByNameAsync(Download item, Guid editionId, bool accepted, List<Staged> staged, List<Dump> whole,
        List<(Dump Dump, List<string> Missing)> partial, string directory, IProgress<string> progress, CancellationToken ct)
    {
        var edition = await db.Editions.AsNoTracking().Include(e => e.Game).Include(e => e.Platform).FirstOrDefaultAsync(e => e.Id == editionId, ct);
        if (edition is null)
            return false;
        var game = edition.Game!;
        var platform = edition.Platform!;
        var names = GameNames.Of(game.Name, game.OtherNamesJson);
        if (whole.Count > 0)
        {
            if (accepted || (await OfGameAsync(editionId, whole, ct)).Count > 0)
                return false;
            await SetAsync(item, DownloadState.NeedsReview, $"It isn't what was asked for, {game.Name}: it's {Names(whole.Select(d => d.Name))}.", ct, HoldReason.NotAskedFor);
            return true;
        }
        // Part of a dump a verifier knows, or nothing readable: as the DATs' way says.
        if (partial.Count > 0 || staged.All(s => s.Error is not null))
            return false;

        var games = staged.Where(s => s.Hashes is not null && !PlatformFormats.Beside(PathOf(s))).ToList();
        if (games.Count == 0)
        {
            await SetAsync(item, DownloadState.NeedsReview, "Nothing in it is a game: only pictures, text and the like.", ct, HoldReason.Unmatched);
            return true;
        }
        // Its name: the source's, else its files'.
        var named = new[] { item.Name }.Concat(games.Select(PathOf)).Select(n => (Path: n, Name: LibraryIdentifier.NameOf(n).Name))
            .FirstOrDefault(n => n.Name.Length > 0 && names.Matches(n.Name));
        if (named.Name is null && !accepted)
        {
            await SetAsync(item, DownloadState.NeedsReview, $"No verifier knows it, and its name doesn't say it's {game.Name}: it's {item.Name}.", ct, HoldReason.NotAskedFor);
            return true;
        }

        var known = KnownSystems.All.FirstOrDefault(s => s.Short == platform.Key);
        var takes = known is null ? [new CopyFormat("any", "Any game file", [])] : await formats.ForAsync(known, ct);
        var format = PlatformFormats.Of(takes, staged.Select(PathOf).ToList());
        if (format is null)
        {
            var came = games.Select(s => Path.GetExtension(PathOf(s)).ToLowerInvariant()).Where(e => e.Length > 0).Distinct().Order(StringComparer.Ordinal);
            await SetAsync(item, DownloadState.NeedsReview,
                $"It's {Names(came)} files, and {platform.Name} games are taken as {Names(takes.Select(t => t.Name.ToLowerInvariant()))}. Set the platform's formats under Filing, or accept it to file it anyway.",
                ct, HoldReason.WrongFormat);
            if (!accepted)
                return true;
            format = new CopyFormat("any", "Any game file", []);
        }
        if (format.IsFolder && staged.Any(s => s.Container != Container.Raw))
        {
            await SetAsync(item, DownloadState.NeedsReview, $"It's a {format.Name.ToLowerInvariant()} that came in an archive; {platform.Name} games of folders are taken unpacked.",
                ct, HoldReason.WrongFormat);
            return true;
        }
        var prefs = (await preferences.GetPlatformAsync(platform.Key, ct)).Preferences;
        // Hashes someone vouched for as this game count as verified, as a verifier's would.
        var shas = games.Select(g => g.Hashes!.Sha1).ToList();
        // Without a verifier, nothing is verified: taking verified dumps only would take nothing.
        if (prefs.VerifiedOnly && !accepted && await Plugins.IndexPlugins.AnyOnAsync(db, ct) && !await db.VerifiedCopies.AnyAsync(v => v.EditionId == editionId && shas.Contains(v.Sha1), ct))
        {
            await SetAsync(item, DownloadState.NeedsReview, $"No verifier knows its checksums, and {platform.Name} takes verified dumps only.", ct, HoldReason.Unverified);
            return true;
        }

        // Already in: nothing to file. Another copy of a game you have goes as the platform's filing says.
        var standing = await editions.StandingAsync(editionId, ct);
        if (standing is not null && games.Any(s => standing.Keys.Contains(s.Hashes!.Sha1)))
        {
            DeleteStaging(directory);
            await SetAsync(item, DownloadState.Discarded, $"{game.Name} is already in the library as it is.", ct);
            return true;
        }
        var system = await SystemNameAsync(db, editionId, known, platform.Name, ct);
        var settings = await filing.GetAsync(system, ct);
        if (standing is { Keys.Count: > 0 } && settings.Alternatives == AlternativePolicy.Discard && !accepted)
        {
            DeleteStaging(directory);
            await SetAsync(item, DownloadState.Discarded, $"It's another copy of {game.Name}, which you have, and {platform.Name} discards those.", ct);
            return true;
        }

        // Named as the catalogue names the game, with what its own name says of it, such as (USA) or (Rev 1).
        var tags = Tags(named.Path ?? item.Name);
        if (tags.Length == 0 && item.RequestId is { } requestId
            && await db.Requests.AsNoTracking().Where(r => r.Id == requestId).Select(r => r.Regions).FirstOrDefaultAsync(ct) is { Length: > 0 } asked)
            tags = $"({asked.Replace(",", ", ")})";
        // An update is named as its game is: its version says which it is, as it isn't the game.
        if (game.Kind == Contracts.Plugins.Catalogue.CatalogueGameKind.Update && game.Version is { } version && !AddOnNames.Says(tags, version))
            tags = (tags + $" (Update {version})").Trim();
        var name = FileName(game.Name) + (tags.Length > 0 ? " " + tags : "");
        var roms = games.Select(s => Path.GetFileName(PathOf(s))).ToList();
        var folder = await folders.GamesFolderAsync(system, roms, ct);

        List<string> filed;
        var notes = new List<string>();
        if (format.IsFolder)
        {
            // The folder that holds the marker, such as PS3_GAME, is the game: placed whole.
            var marked = staged.Select(s => s.Path.Replace('\\', '/').Split('/')).First(p => p.SkipLast(1).Any(x => x.Equals(format.Folder, StringComparison.OrdinalIgnoreCase)));
            var holder = string.Join('/', marked.TakeWhile(x => !x.Equals(format.Folder, StringComparison.OrdinalIgnoreCase)));
            progress.Report($"Placing {name}");
            filed = [.. (await worker.PlaceAsync(new PlaceRequest(item.StagingDirectory, holder.Length == 0 ? null : holder, folder, name), ct)).Files];
        }
        else
        {
            // A DAT of one entry, made from its own files' checksums, so igir files it as it does any other.
            var dump = new Dump { Id = Guid.NewGuid(), Name = name, Description = name, Release = name };
            var files = games.Select(s => new DumpFile
            {
                Id = Guid.NewGuid(), DumpId = dump.Id, Dump = dump, Size = s.Hashes!.Size, Crc32 = s.Hashes.Crc32, Md5 = s.Hashes.Md5, Sha1 = s.Hashes.Sha1,
                Name = games.Count == 1 ? name + Path.GetExtension(PathOf(s)) : Path.GetFileName(PathOf(s)),
            }).ToList();
            foreach (var (s, file) in games.Zip(files))
                s.Matches.Add((file, false));
            if (settings.Storage is StorageFormat.Chd or StorageFormat.Rvz && format.Token is not ("chd" or "rvz"))
            {
                progress.Report($"Converting {name} to {settings.Storage.ToString().ToUpperInvariant()}");
                if (await ConvertAsync(item, directory, staged, dump, files, settings.Storage, ct) is { } note)
                    notes.Add(note);
            }
            var mode = settings.Storage switch
            {
                StorageFormat.Loose => FilingMode.Extract,
                StorageFormat.Zip => FilingMode.Zip,
                _ => FilingMode.Move,
            };
            // An archive is written afresh, so what's in it takes the name too.
            if (mode == FilingMode.Move && games.Any(s => s.Container is Container.Zip or Container.SevenZip))
                mode = FilingMode.Zip;
            progress.Report($"Filing {name}");
            var result = await worker.FileAsync(new FileRequest(item.StagingDirectory, OneEntryDat.For(system, dump, files), folder, mode), ct);
            if (result.Files.Count == 0)
                throw new FilingWorkerException($"igir filed nothing for {name}.");
            filed = [.. result.Files];
        }
        logger.LogInformation("[{Item}] Filed {Game} by its name as {Paths}", item.Name, game.Name, string.Join(", ", filed));

        progress.Report($"Recording {item.Name}");
        await scanner.ScanPathsAsync(filed, ct);
        db.Update(item);
        await LinkAsync(editionId, filed, DumpNames.Parse(name).Regions, LinkCheck.Unchecked, ct);
        item.FiledPaths = string.Join('|', filed);
        DeleteStaging(directory);
        notes.Insert(0, $"Filed {name}, named by the catalogue: no verifier knows it");
        // What it replaces goes, unless it holds a game other than this one.
        var own = (await (from l in db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId)
                          join d in db.Dumps.AsNoTracking() on l.TitleId equals d.TitleId
                          select d.Id).ToListAsync(ct)).ToHashSet();
        if (await ReplaceAsync(item, filed, own, ct) is { } replaced)
            notes.Add(replaced);
        await SetAsync(item, DownloadState.Filed, Sentence(notes), ct);
        if (await connectors.GetActiveAsync(ct) is not null)
            appSync.Add(filed);
        return true;
    }

    // A staged file's path, or, inside an archive, its entry's.
    private static string PathOf(Staged s) => s.Hashes?.Entry is { Length: > 0 } entry ? entry : s.Path;

    // The DAT system the platform's games are filed as: the one a verifier lists the game under, else the platform's first.
    internal static async Task<string> SystemNameAsync(RomdexDbContext db, Guid editionId, KnownSystem? known, string platform, CancellationToken ct) =>
        await (from l in db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId)
               join t in db.Titles.AsNoTracking() on l.TitleId equals t.Id
               join s in db.Systems.AsNoTracking() on t.SystemId equals s.Id
               where s.BiosForId == null
               select s.Name).FirstOrDefaultAsync(ct)
        ?? known?.Dats.FirstOrDefault() ?? platform;

    /// <summary>The bracketed tags of a name, such as <c>(USA) (Rev 1)</c>, as they're written; empty for none.</summary>
    internal static string Tags(string name) =>
        string.Join(' ', System.Text.RegularExpressions.Regex.Matches(Path.GetFileNameWithoutExtension(name.Replace('_', ' ')), @"\([^()]*\)|\[[^\[\]]*\]").Select(m => m.Value));

    /// <summary>A game's name as a file can be called: <c>Kite Story: Return</c> is <c>Kite Story - Return</c>.</summary>
    internal static string FileName(string name)
    {
        var clean = name.Replace(": ", " - ").Replace(':', '-');
        foreach (var bad in "\\/*?\"<>|")
            clean = clean.Replace(bad.ToString(), "");
        return string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
    }

    // Links filed files to the game asked for, as a retriever brought them; a link someone made stays as it is.
    private async Task LinkAsync(Guid editionId, IReadOnlyList<string> filed, IReadOnlyList<string> regions, LinkCheck check, CancellationToken ct)
    {
        var coarse = string.Join(',', regions.Select(LibraryIdentifier.CatalogueRegion).OfType<string>().Distinct());
        var fine = string.Join(',', regions.Distinct(StringComparer.OrdinalIgnoreCase));
        var ids = await db.LibraryFiles.AsNoTracking().Where(f => filed.Contains(f.Path)).Select(f => f.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            if (await identifier.KeyAsync(id, ct) is not { } key)
                continue;
            var link = await db.CopyLinks.FirstOrDefaultAsync(l => l.Sha1 == key, ct);
            if (link?.Method == LinkMethod.Person)
                continue;
            if (link is null)
                db.CopyLinks.Add(link = new CopyLink { Sha1 = key });
            link.EditionId = editionId;
            link.Regions = coarse;
            link.DatRegions = fine;
            link.Method = LinkMethod.Retriever;
            link.Check = check == LinkCheck.Unchecked && await db.VerifiedCopies.AnyAsync(v => v.Sha1 == key && v.EditionId == editionId, ct) ? LinkCheck.Confirmed : check;
            link.CheckedAs = null;
            link.LinkedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    public string StagingDirectory(Download item) => Path.Combine(Path.GetFullPath(options.Value.StagingPath), item.StagingDirectory);

    public static void DeleteStaging(string directory)
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private async Task<List<Staged>> HashAsync(string directory, CancellationToken ct)
    {
        var staged = new List<Staged>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (LibraryScanner.Ignored.Contains(Path.GetExtension(path)))
                continue;
            var relative = LibraryScanner.Relative(directory, path);
            var container = ContainerReader.ContainerOf(path);
            try
            {
                foreach (var hashes in await reader.ReadAsync(path, ct))
                    staged.Add(new Staged(relative, container, hashes, null));
            }
            catch (Exception e) when (e is UnreadableFileException or IOException or UnauthorizedAccessException)
            {
                staged.Add(new Staged(relative, container, null, e.Message));
            }
        }
        return staged;
    }

    /// <summary>
    /// The dumps the staged files hold whole, and those they hold only some of, most complete first. Matched as the
    /// library is: by SHA-1 where the DAT gives one, else MD5, else CRC32, and always size; with and without a header.
    /// </summary>
    private async Task<(List<Dump> Whole, List<(Dump Dump, List<string> Missing)> Partial)> IdentifyAsync(List<Staged> staged, CancellationToken ct)
    {
        var hashes = staged.Where(s => s.Hashes is not null).SelectMany(s => s.Hashes!.Headerless is { } bare
            ? new[] { (s.Hashes.Sha1, s.Hashes.Md5, s.Hashes.Crc32), (bare.Sha1, bare.Md5, bare.Crc32) }
            : [(s.Hashes.Sha1, s.Hashes.Md5, s.Hashes.Crc32)]).ToList();
        var shas = hashes.Select(h => h.Item1).Distinct().ToList();
        var md5s = hashes.Select(h => h.Item2).Distinct().ToList();
        var crcs = hashes.Select(h => h.Item3).Distinct().ToList();
        var candidates = await db.DumpFiles.AsNoTracking().Include(f => f.Dump)
            .Where(f => shas.Contains(f.Sha1!) || f.Sha1 == null && (md5s.Contains(f.Md5!) || f.Md5 == null && crcs.Contains(f.Crc32!)))
            .ToListAsync(ct);

        foreach (var s in staged.Where(s => s.Hashes is not null))
            foreach (var file in candidates)
            {
                if (Same(s.Hashes!.Sha1, s.Hashes.Md5, s.Hashes.Crc32, s.Hashes.Size, file))
                    s.Matches.Add((file, false));
                else if (s.Hashes.Headerless is { } bare && Same(bare.Sha1, bare.Md5, bare.Crc32, bare.Size, file))
                    s.Matches.Add((file, true));
            }

        var dumpIds = staged.SelectMany(s => s.Matches).Select(m => m.File.DumpId).Distinct().ToList();
        var dumps = await db.Dumps.AsNoTracking().Include(d => d.Files).Where(d => dumpIds.Contains(d.Id)).ToListAsync(ct);
        var matched = staged.SelectMany(s => s.Matches.Select(m => (s, m.File.Id))).ToLookup(x => x.Id, x => x.s);

        bool Whole(Dump dump)
        {
            var fromChd = dump.Files.Any(f => matched[f.Id].Any(s => s.Container == Container.Chd));
            return dump.Files.Count > 0 && dump.Files.All(f => matched[f.Id].Any() || fromChd && Sheets.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase));
        }
        var whole = dumps.Where(Whole).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var wholeIds = whole.Select(d => d.Id).ToHashSet();
        // A track shared with a whole dump of another region doesn't make that region look partly here.
        var explained = staged.Where(s => s.Matches.Any(m => wholeIds.Contains(m.File.DumpId))).ToHashSet();
        var partial = dumps.Where(d => !wholeIds.Contains(d.Id) && d.Files.Any(f => matched[f.Id].Any(s => !explained.Contains(s))))
            .Select(d => (Dump: d, Missing: d.Files.Where(f => !matched[f.Id].Any()).Select(f => f.Name).ToList()))
            .OrderBy(p => p.Missing.Count).ThenBy(p => p.Dump.Name, StringComparer.Ordinal).ToList();
        return (whole, partial);
    }

    private static bool Same(string sha1, string md5, string crc32, long size, DumpFile file) =>
        (file.Size == size || size < 0) && (file.Sha1 is not null ? file.Sha1 == sha1 : file.Md5 is not null ? file.Md5 == md5 : file.Crc32 == crc32);

    /// <summary>Whether a dump comes in an archive igir can't move as it is: one with other files in it, or a header to leave out.</summary>
    private static bool NeedsRewriting(List<Staged> staged, Dump dump)
    {
        var own = staged.Where(s => s.Matches.Any(m => m.File.DumpId == dump.Id) && s.Container is Container.Zip or Container.SevenZip).ToList();
        return own.Any(s => s.Matches.Any(m => m.File.DumpId == dump.Id && m.Headerless))
            || own.Select(s => s.Path).Distinct().Any(archive => staged.Any(s => s.Path == archive && !s.Matches.Any(m => m.File.DumpId == dump.Id)));
    }

    /// <summary>Where a dump stands in the library, and whether another dump of its title is there.</summary>
    private async Task<(DumpStatus Status, bool Alternative)> StandingAsync(Guid systemId, Dump dump, CancellationToken ct)
    {
        var view = await views.GetAsync(systemId, ct);
        if (view is null)
            return (DumpStatus.Missing, false);
        if (view.ById.GetValueOrDefault(dump.TitleId) is { } title)
        {
            var status = title.Dumps.FirstOrDefault(d => d.Id == dump.Id)?.Status ?? DumpStatus.Missing;
            // Another disc of the same release is part of the same game, not an alternative to it.
            var other = title.Dumps.Any(d => d.Id != dump.Id && d.Release != dump.Release && d.Status == DumpStatus.Good);
            return (status, other);
        }
        return (view.Bios.FirstOrDefault(b => b.Id == dump.Id)?.Status ?? DumpStatus.Missing, false);
    }

    private static StagedFileInfo Info(Staged s) => new(
        s.Path, s.Hashes?.Entry, s.Hashes?.Size ?? 0, s.Hashes?.Crc32, s.Hashes?.Sha1,
        s.Matches.Select(m => $"{m.File.Dump!.Name}: {m.File.Name}{(m.Headerless ? " (without its header)" : "")}").ToList(), s.Error);

    private async Task SetAsync(Download item, DownloadState state, string? message, CancellationToken ct, HoldReason? heldFor = null)
    {
        item.State = state;
        item.HeldFor = heldFor;
        item.Message = message;
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // A request it's an attempt for moves on now, rather than at the watcher's next look.
        if (item.RequestId is not null && state is DownloadState.Filed or DownloadState.NeedsReview or DownloadState.Discarded or DownloadState.Failed)
            signal.Wake();
        var log = state is DownloadState.Failed or DownloadState.NeedsReview ? LogLevel.Warning : LogLevel.Information;
        logger.Log(log, "[{Item}] {State}: {Message}", item.Name, state, message);
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "nothing",
            1 => list[0],
            _ => string.Join(", ", list[..^1]) + " and " + list[^1],
        };
    }

    private static string Sentence(List<string> parts) => parts.Count == 0 ? "" : string.Join("; ", parts) + ".";
}
