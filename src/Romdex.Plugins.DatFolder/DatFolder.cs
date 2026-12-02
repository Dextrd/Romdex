using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Index;

namespace Romdex.Plugins.DatFolder;

/// <summary>Entry point for the DAT folder index plugin.</summary>
public sealed class DatFolderFactory : IPluginFactory
{
    public const string PluginId = "romdex.index.dat-folder";

    /// <summary>The setting that names the folder.</summary>
    public const string FolderSetting = "folder";

    /// <summary>The setting that leaves out DATs of headered entries alone; on unless it's turned off.</summary>
    public const string LeaveOutHeaderedSetting = "leaveOutHeadered";

    /// <summary>The setting's schema, which the libretro DATs plugin offers too.</summary>
    public const string LeaveOutHeaderedSchema = """
        "leaveOutHeadered": {
          "type": "boolean",
          "default": true,
          "title": "Leave out headered DATs",
          "description": "Romdex matches NES, Atari 7800 and Lynx ROMs by what's past their header, whatever header they have, which takes a DAT that lists them without one. A headered DAT only matches ROMs with the very header it gives them, so it's left out: get the headerless one instead. Where a DAT lists games both ways, as libretro's do, the headerless entries are taken either way."
        }
        """;

    /// <summary>Whether the settings leave out headered DATs: unless they say not to.</summary>
    public static bool LeavesOutHeadered(JsonElement settings) =>
        !settings.TryGetProperty(LeaveOutHeaderedSetting, out var value) || value.ValueKind != JsonValueKind.False;

    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        Name = "DAT folder",
        Version = "0.1.0",
        Type = PluginType.Index,
        ContractVersion = ContractVersions.Index.ToString(),
        Description = "Reads No-Intro and Redump DATs from a folder, plain or zipped, as Logiqx XML or clrmamepro. Download them from DAT-o-MATIC and "
                      + "redump.info and drop them in; a newer DAT for a system replaces the older one. Retool's clone lists beside them, "
                      + "such as Sony - PlayStation 2 (Redump).json, make one title of a game released under different names.",
        Access = new PluginAccess { Files = ["DAT folder (read)"] },
        SettingsSchema = JsonDocument.Parse($$"""
            {
              "type": "object",
              "required": ["folder"],
              "properties": {
                "folder": {
                  "type": "string",
                  "default": "/dats",
                  "title": "Folder",
                  "description": "Where the DATs are, as the Romdex server sees it. Subfolders are read too."
                },
                {{LeaveOutHeaderedSchema}}
              }
            }
            """).RootElement,
    };

    public IPlugin Create(PluginContext context) => new DatFolder(
        context.Settings.TryGetProperty(FolderSetting, out var folder) && folder.GetString() is { Length: > 0 } path ? path : "/dats",
        LeavesOutHeadered(context.Settings));
}

/// <summary>
/// The DATs in a folder. Each file is one system; where two describe the same system, the newer version wins. Only
/// headers are read to list systems, so listing stays quick however big the DATs are. A Retool clone list in the folder
/// (<see cref="Retool"/>) is applied to the DAT it's named for.
/// </summary>
public sealed class DatFolder(string folder, bool leaveOutHeadered = true) : IIndexPlugin
{
    private static readonly string[] Extensions = [".dat", ".xml", ".zip"];

    // What reading a DAT through says about its headers, for each version of each file, so it's read once.
    private static readonly ConcurrentDictionary<(string File, DateTime Written, long Length), (bool Taken, bool Headered)> HeaderLooks = new();

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
            return Task.FromResult(new HealthReport(HealthStatus.Unhealthy, $"There's no folder {folder}, or Romdex can't see it."));
        (Dictionary<string, (IndexSystem System, string File, Retool.CloneList? Clones)> Systems, List<string> Unreadable) read;
        try
        {
            read = Read(cancellationToken);
        }
        catch (UnauthorizedAccessException e)
        {
            return Task.FromResult(new HealthReport(HealthStatus.Unhealthy, e.Message));
        }
        var (systems, unreadable) = read;
        var skipped = unreadable.Count == 0 ? "" : $" {Count(unreadable.Count, "file")} couldn't be read as DATs: {string.Join(", ", unreadable.Take(3))}{(unreadable.Count > 3 ? "…" : "")}.";
        var headered = HeaderedNote(null, cancellationToken);
        var listed = systems.Count - (leaveOutHeadered ? HeaderedSystems(null, cancellationToken).Count : 0);
        return Task.FromResult(systems.Count == 0
            ? new HealthReport(HealthStatus.Degraded, $"No DATs in {folder} yet. Drop No-Intro or Redump DATs in.{skipped}")
            : new HealthReport(unreadable.Count == 0 && headered is null ? HealthStatus.Healthy : HealthStatus.Degraded,
                $"{Count(listed, "system")} in {folder}{Grouped(systems.Values.Count(s => s.Clones is not null))}.{skipped}{(headered is null ? "" : " " + headered)}"));
    }

    /// <summary>The headered DATs read, of the systems named (all when null), by their DAT's name.</summary>
    public IReadOnlyList<string> HeaderedSystems(IReadOnlyCollection<string>? only, CancellationToken ct) =>
        Read(ct).Systems.Values
            .Where(s => only is null || only.Contains(s.System.Name, StringComparer.OrdinalIgnoreCase))
            .Where(s => Look(s.System, s.File, ct).Headered).Select(s => s.System.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>What health says of headered DATs, of the systems named (all when null); null when there are none.</summary>
    public string? HeaderedNote(IReadOnlyCollection<string>? only, CancellationToken ct)
    {
        var headered = HeaderedSystems(only, ct);
        if (headered.Count == 0)
            return null;
        var names = string.Join(", ", headered);
        var them = headered.Count == 1 ? "it" : "them";
        return leaveOutHeadered
            ? $"Left out as headered: {names}. Get the headerless DAT for {them}, which matches ROMs whatever their header, or turn off Leave out headered DATs."
            : $"Headered: {names}. Only ROMs with the very header the DAT gives them match {them}; the headerless DAT matches ROMs whatever their header.";
    }

    public Task<IReadOnlyList<IndexSystem>> ListSystemsAsync(CancellationToken cancellationToken)
    {
        var (systems, _) = Read(cancellationToken);
        var listed = new List<IndexSystem>();
        foreach (var (system, file, _) in systems.Values)
        {
            var (taken, headered) = Look(system, file, cancellationToken);
            if (!(headered && leaveOutHeadered))
                listed.Add(taken ? Marked(system) : system);
        }
        return Task.FromResult<IReadOnlyList<IndexSystem>>(listed.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    // A DAT whose headerless entries are taken says so in its version, keeping its date, so a catalogue imported from
    // it before they were is imported again.
    private static IndexSystem Marked(IndexSystem system) =>
        system with { Version = $"{system.Version} {Headers.Mark}", Date = Dats.DateOf(system) };

    // Whether the DAT's headerless entries are taken, and whether it's headered, reading it through only for systems
    // that may have headers, once for each version of the file.
    private static (bool Taken, bool Headered) Look(IndexSystem system, string file, CancellationToken ct)
    {
        if (!Headers.MayHave(system.Name))
            return (false, false);
        var info = new FileInfo(file);
        return HeaderLooks.GetOrAdd((file, info.LastWriteTimeUtc, info.Length), _ =>
        {
            var result = Headers.Prefer(system.Name, ReadDat(file, s => Dats.ReadDumps(s, ct)));
            return (result.Taken, result.Headered);
        });
    }

    public Task<IndexSystemDetail?> GetSystemAsync(string systemId, CancellationToken cancellationToken)
    {
        var (systems, _) = Read(cancellationToken);
        if (!systems.TryGetValue(systemId, out var found))
            return Task.FromResult<IndexSystemDetail?>(null);
        var dumps = ReadDat(found.File, s => Dats.ReadDumps(s, cancellationToken));
        var system = found.System;
        if (Headers.MayHave(system.Name))
        {
            var headers = Headers.Prefer(system.Name, dumps);
            if (headers.Headered && leaveOutHeadered)
                return Task.FromResult<IndexSystemDetail?>(null);
            dumps = headers.Dumps;
            if (headers.Taken)
                system = Marked(system);
        }
        if (found.Clones is { } clones)
            dumps = Retool.Apply(dumps, clones);
        return Task.FromResult<IndexSystemDetail?>(new IndexSystemDetail(system, dumps));
    }

    // Every DAT's header, the newest for each system, with its clone list if there is one, and the files that weren't DATs.
    private (Dictionary<string, (IndexSystem System, string File, Retool.CloneList? Clones)> Systems, List<string> Unreadable) Read(CancellationToken ct)
    {
        var (dats, unreadable) = ReadDats(ct);
        var clones = ReadCloneLists(ct);
        var systems = new Dictionary<string, (IndexSystem System, string File, Retool.CloneList? Clones)>(StringComparer.Ordinal);
        foreach (var (id, (system, file)) in dats)
        {
            var list = clones.GetValueOrDefault(Retool.SystemKey(system.Name));
            systems[id] = (list is null ? system : system with { CloneList = list.Version }, file, list);
        }
        return (systems, unreadable);
    }

    // The newest clone list for each system, by its key.
    private Dictionary<string, Retool.CloneList> ReadCloneLists(CancellationToken ct)
    {
        var lists = new Dictionary<string, Retool.CloneList>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
            return lists;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            ct.ThrowIfCancellationRequested();
            Retool.CloneList? list;
            try
            {
                using var stream = File.OpenRead(file);
                list = Retool.Read(stream);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                list = null;
            }
            if (list is not null && (!lists.TryGetValue(Retool.SystemKey(list.System), out var kept) || string.CompareOrdinal(list.Version, kept.Version) > 0))
                lists[Retool.SystemKey(list.System)] = list;
        }
        return lists;
    }

    private (Dictionary<string, (IndexSystem System, string File)> Systems, List<string> Unreadable) ReadDats(CancellationToken ct)
    {
        var systems = new Dictionary<string, (IndexSystem System, string File)>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        if (!Directory.Exists(folder))
            return (systems, unreadable);
        // Unreadable subfolders are skipped below, but an unreadable DAT folder would look empty.
        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException($"Romdex isn't allowed to read the DAT folder {folder}. Check its permissions, and on SELinux hosts its label.");
        }
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            IndexSystem? system;
            try
            {
                system = ReadDat(file, Dats.ReadHeader);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
            {
                system = null;
            }
            if (system is null)
                unreadable.Add(Path.GetRelativePath(folder, file));
            else if (!systems.TryGetValue(system.Id, out var kept) || Dats.IsNewer(system, kept.System))
                systems[system.Id] = (system, file);
        }
        return (systems, unreadable);
    }

    // The DAT itself, or the first DAT inside a zip, which is how DAT-o-MATIC and Redump hand them out.
    private static T ReadDat<T>(string file, Func<Stream, T> read)
    {
        if (!Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var plain = File.OpenRead(file);
            return read(plain);
        }
        using var zip = ZipFile.OpenRead(file);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("The zip has no DAT in it.");
        using var stream = entry.Open();
        return read(stream);
    }

    private static string Grouped(int n) => n == 0 ? "" : $", {n} with a Retool clone list";

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}
