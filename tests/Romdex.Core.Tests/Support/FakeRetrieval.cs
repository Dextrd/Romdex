using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Downloads;
using Romdex.Core.Library;

namespace Romdex.Core.Tests.Support;

/// <summary>
/// Stands in for the igir worker: finds the DAT's files in staging by SHA-1, with or without an iNES header, and files
/// them as igir would, under a folder for the layout. It doesn't check what igir would refuse.
/// </summary>
public sealed class FakeWorker(string staging, string library) : IFilingWorker
{
    public List<FileRequest> Filed { get; } = [];

    // What each "CHD" holds, by its full path: the fake converts by noting the tracks beside the sheet.
    private readonly Dictionary<string, List<ContentHashes>> _discs = [];

    public Task<WorkerVersion> GetVersionAsync(CancellationToken ct) => Task.FromResult(new WorkerVersion("test", "5.8.0", null, null));

    public Task<FileResult> FileAsync(FileRequest request, CancellationToken ct)
    {
        Filed.Add(request);
        var dat = XDocument.Parse(request.Dat);
        var system = dat.Root!.Element("header")!.Element("name")!.Value;
        var game = dat.Root.Element("game")!;
        var name = game.Attribute("name")!.Value;
        var roms = game.Elements("rom").ToDictionary(r => r.Attribute("sha1")!.Value, r => r.Attribute("name")!.Value);
        var directory = Path.Combine(staging, request.StagingDirectory);

        var found = new List<(string Rom, byte[] Data, string Source)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (_discs.TryGetValue(path, out var tracks) && tracks.All(t => roms.ContainsKey(t.Sha1)))
            {
                var relative = Path.Combine(request.Folder, name + ".chd");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(library, relative))!);
                File.Move(path, Path.Combine(library, relative));
                _discs[Path.Combine(library, relative)] = tracks;
                return Task.FromResult(new FileResult([relative.Replace('\\', '/')]));
            }
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(path);
                foreach (var entry in zip.Entries)
                {
                    using var stream = entry.Open();
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    if (Rom(memory.ToArray()) is { } rom)
                        found.Add((rom, memory.ToArray(), path));
                }
            }
            else if (Rom(File.ReadAllBytes(path)) is { } rom)
                found.Add((rom, File.ReadAllBytes(path), path));
        }
        if (found.Count < roms.Count)
            throw new FilingWorkerException($"igir found {found.Count} of {name}'s {roms.Count} files.");

        var folder = request.Folder;
        if (roms.Count > 1)
            folder = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.Combine(library, folder));
        var written = new List<string>();
        if (request.Mode == FilingMode.Zip)
        {
            var relative = Path.Combine(folder, name + ".zip");
            using (var zip = ZipFile.Open(Path.Combine(library, relative), ZipArchiveMode.Create))
                foreach (var (rom, data, _) in found)
                {
                    using var stream = zip.CreateEntry(rom).Open();
                    stream.Write(data);
                }
            written.Add(relative.Replace('\\', '/'));
        }
        else
            foreach (var (rom, data, _) in found)
            {
                var relative = Path.Combine(folder, rom);
                File.WriteAllBytes(Path.Combine(library, relative), data);
                written.Add(relative.Replace('\\', '/'));
            }
        foreach (var source in found.Select(f => f.Source).Distinct())
            File.Delete(source);
        return Task.FromResult(new FileResult(written));

        string? Rom(byte[] data)
        {
            if (roms.TryGetValue(Convert.ToHexStringLower(SHA1.HashData(data)), out var rom))
                return rom;
            return data.Length > 16 && data.AsSpan(0, 4).SequenceEqual("NES\x1A"u8) && roms.TryGetValue(Convert.ToHexStringLower(SHA1.HashData(data.AsSpan(16))), out rom)
                ? rom : null;
        }
    }

    public List<PlaceRequest> Placed { get; } = [];

    public Task<PlaceResult> PlaceAsync(PlaceRequest request, CancellationToken ct)
    {
        Placed.Add(request);
        var source = Path.Combine(staging, request.StagingDirectory, request.From ?? "");
        var target = Path.Combine(library, request.Folder, request.Name);
        if (Directory.Exists(target))
            throw new FilingWorkerException($"{request.Folder}/{request.Name} is already in the library.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(source, target);
        Directory.CreateDirectory(Path.Combine(staging, request.StagingDirectory));
        return Task.FromResult(new PlaceResult(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(library, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList()));
    }

    public List<ConvertRequest> Converted { get; } = [];

    /// <summary>Puts a "CHD" of these tracks in the library, as if converted before Romdex was there.</summary>
    public void PutChd(string relative, params byte[][] tracks)
    {
        var path = Path.Combine(library, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "a made-up CHD");
        _discs[path] = tracks
            .Select(d => new ContentHashes(null, d.Length, ContentHasher.Crc32Of(d), Convert.ToHexStringLower(MD5.HashData(d)), Convert.ToHexStringLower(SHA1.HashData(d))))
            .ToList();
    }

    /// <summary>Makes CHDs that can't be read back, as chdman does with a disc of a few sectors.</summary>
    public bool Unreadable { get; set; }

    public Task<ConvertResult> ConvertAsync(ConvertRequest request, CancellationToken ct)
    {
        Converted.Add(request);
        var source = Path.Combine(staging, request.StagingDirectory, request.Source);
        var output = Path.ChangeExtension(source, "." + request.Format);
        File.WriteAllText(output, "a made-up CHD");
        if (Unreadable)
            return Task.FromResult(new ConvertResult(Path.GetRelativePath(Path.Combine(staging, request.StagingDirectory), output)));
        _discs[output] = Directory.EnumerateFiles(Path.GetDirectoryName(source)!).Where(f => f != source && f != output).Order(StringComparer.Ordinal)
            .Select(f => File.ReadAllBytes(f))
            .Select(d => new ContentHashes(null, d.Length, ContentHasher.Crc32Of(d), Convert.ToHexStringLower(MD5.HashData(d)), Convert.ToHexStringLower(SHA1.HashData(d))))
            .ToList();
        return Task.FromResult(new ConvertResult(Path.GetRelativePath(Path.Combine(staging, request.StagingDirectory), output)));
    }

    /// <summary>Names every system's folder after the layout, but for <c>datName</c>.</summary>
    public Task<FolderResult> FolderAsync(FolderRequest request, CancellationToken ct) =>
        Task.FromResult(new FolderResult(request.Layout == "datName" ? request.DatName : request.Layout));

    public Task<MoveResult> MoveAsync(MoveRequest request, CancellationToken ct)
    {
        var moved = new List<LibraryMove>();
        var failed = new List<FailedMove>();
        foreach (var move in request.Moves)
        {
            var (source, target) = (Path.Combine(library, move.From), Path.Combine(library, move.To));
            if (!File.Exists(source) || File.Exists(target))
            {
                failed.Add(new FailedMove(move.From, move.To, File.Exists(target) ? $"{move.To} is already there." : $"{move.From} isn't there."));
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target);
            if (_discs.Remove(source, out var tracks))
                _discs[target] = tracks;
            moved.Add(move);
            for (var folder = Path.GetDirectoryName(source)!; folder != library && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!)
                Directory.Delete(folder);
        }
        return Task.FromResult(new MoveResult(moved, failed));
    }

    public Task<StageResult> StageAsync(StageRequest request, CancellationToken ct)
    {
        var source = Path.Combine(library, request.Path);
        var target = Path.Combine(staging, request.StagingDirectory, Path.GetFileName(source));
        if (!File.Exists(source))
            throw new FilingWorkerException($"{request.Path} isn't a file in the library.");
        File.Move(source, target);
        return Task.FromResult(new StageResult([Path.GetFileName(target)]));
    }

    public Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken ct)
    {
        var path = Path.Combine(request.Root == "staging" ? staging : library, request.Path);
        return _discs.TryGetValue(path, out var contents)
            ? Task.FromResult(new ReadResult(contents))
            : throw new FilingWorkerException($"The fake worker has no CHD at {path}.");
    }
}

/// <summary>
/// A retriever answering over HTTP, in process: it lists what's been dropped into it and offers the same for any
/// search, and stages a candidate by writing its files into the folder the core gives it.
/// </summary>
public sealed class FakeRetriever(string staging) : HttpMessageHandler
{
    public const string Endpoint = "http://fake-retriever/";

    private readonly Dictionary<string, (Candidate Candidate, List<(string Name, byte[] Data)> Files)> _items = [];

    /// <summary>Something that arrived, listed until it's staged.</summary>
    public void Drop(string name, params (string Name, byte[] Data)[] files) =>
        _items[name] = (new Candidate(name, name, "the test", Notes: $"{files.Length} files"), files.ToList());

    /// <summary>The dump each dropped item says it is, by its name, when it says.</summary>
    public Dictionary<string, string> DumpNames { get; } = [];

    /// <summary>How sure the plugin says it is of each dropped item, by its name, when it says.</summary>
    public Dictionary<string, double> Scores { get; } = [];

    public IReadOnlyList<SearchRequest> Searches => _searches;

    /// <summary>Which searches find what's dropped, such as only those by the game's name; null for every one.</summary>
    public Func<SearchRequest, bool>? Finds { get; set; }

    /// <summary>
    /// Whether what's dropped is listed as arriving by itself, as an inbox's is; off, it's only found by searching, so a
    /// request's fetch of it isn't raced by the check for arrivals.
    /// </summary>
    public bool Lists { get; set; } = true;

    /// <summary>Dropped items, by name, whose fetch keeps running until they're taken out of this.</summary>
    public HashSet<string> Held { get; } = [];

    /// <summary>Dropped items, by name, whose fetch fails with this error, staging nothing; they stay to be fetched again.</summary>
    public Dictionary<string, string> Failing { get; } = [];

    // The item each fetch is of, by its job.
    private readonly Dictionary<string, string> _jobs = [];

    private readonly List<SearchRequest> _searches = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath.TrimStart('/');
        return path switch
        {
            "v1/manifest" => Json(new PluginManifest
            {
                Id = "test.retrieval.fake",
                Name = "Fake retriever",
                Version = "0.1.0",
                Type = PluginType.Retrieval,
                ContractVersion = "1.0",
                Capabilities = [RetrievalCapabilities.Search, RetrievalCapabilities.List],
            }),
            "v1/health" => Json(HealthReport.Healthy()),
            "v1/list" => Json(new ListResponse(Lists ? _items.Values.Select(i => i.Candidate).ToList() : [])),
            "v1/search" => Search(await Read<SearchRequest>(request, ct)),
            "v1/fetch" => Fetch(await Read<FetchRequest>(request, ct)),
            _ when path.StartsWith("v1/fetch/") => Status(path["v1/fetch/".Length..].Split('/')[0]),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private HttpResponseMessage Search(SearchRequest search)
    {
        _searches.Add(search);
        if (Finds?.Invoke(search) == false)
            return Json(new SearchResponse([]));
        return Json(new SearchResponse(_items.Values.Select(i => i.Candidate with
        {
            DumpName = DumpNames.GetValueOrDefault(i.Candidate.CandidateId),
            Score = Scores.TryGetValue(i.Candidate.CandidateId, out var score) ? score : null,
        }).ToList()));
    }

    private HttpResponseMessage Fetch(FetchRequest fetch)
    {
        if (Failing.TryGetValue(fetch.Candidate.CandidateId, out var error))
        {
            _failed[fetch.JobId] = error;
            return Status(fetch.JobId);
        }
        var (_, files) = _items[fetch.Candidate.CandidateId];
        _items.Remove(fetch.Candidate.CandidateId);
        foreach (var (name, data) in files)
        {
            var path = Path.Combine(staging, fetch.StagingDirectory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
        }
        _jobs[fetch.JobId] = fetch.Candidate.CandidateId;
        return Status(fetch.JobId);
    }

    private readonly Dictionary<string, string> _failed = [];

    private HttpResponseMessage Status(string job) => _failed.TryGetValue(job, out var error)
        ? Json(new FetchStatus(job, FetchState.Failed, Error: error))
        : Json(new FetchStatus(job, _jobs.TryGetValue(job, out var name) && Held.Contains(name) ? FetchState.Running : FetchState.Completed));

    private static async Task<T> Read<T>(HttpRequestMessage request, CancellationToken ct) =>
        (await request.Content!.ReadFromJsonAsync<T>(RetrievalJson.Options, ct))!;

    private static HttpResponseMessage Json<T>(T body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: RetrievalJson.Options) };
}

/// <summary>Builds the bytes of a zip, for staging one.</summary>
public static class Zips
{
    public static byte[] Of(params (string Name, byte[] Data)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(data);
            }
        return memory.ToArray();
    }
}
