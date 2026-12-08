using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Downloads;

/// <summary>
/// How each platform's arrivals are filed: the folder layout, the storage format and what to do with alternatives. Kept
/// by the platform's short name, as preferences are, shared by its DATs; a DAT system Romdex doesn't know the platform
/// of keeps its own by its name, as every system's were before.
/// </summary>
public sealed class Filing(RomdexDbContext db)
{
    private static readonly string[] DiscExtensions = [".cue", ".gdi", ".iso", ".bin", ".img", ".chd"];

    private const string FormatKey = "library:format";

    private static string KeyOf(string systemName) => $"filing:{systemName}";

    private static string PlatformKeyOf(string platform) => $"filing:platform:{platform}";

    /// <summary>The library's layout, which systems follow unless they have their own.</summary>
    public async Task<LibraryFormat> GetFormatAsync(CancellationToken ct) =>
        await db.Settings.FindAsync([FormatKey], ct) is { } setting
            ? JsonSerializer.Deserialize<LibraryFormat>(setting.ValueJson, RomdexJson.Options) ?? LibraryFormat.Default
            : LibraryFormat.Default;

    public Task SaveFormatAsync(LibraryFormat value, CancellationToken ct) => SaveAsync(FormatKey, JsonSerializer.Serialize(value, RomdexJson.Options), ct);

    /// <summary>How a DAT system's arrivals are filed: its platform's way, or from before that, its own.</summary>
    public async Task<FilingSettings> GetAsync(string systemName, CancellationToken ct) =>
        (Catalogue.Preferences.PlatformOf(systemName) is { } platform ? await ReadAsync(PlatformKeyOf(platform), ct) : null)
        ?? await ReadAsync(KeyOf(systemName), ct) ?? FilingSettings.Default;

    /// <summary>How a platform's arrivals are filed.</summary>
    public async Task<FilingSettings> GetPlatformAsync(string platform, CancellationToken ct) =>
        await ReadAsync(PlatformKeyOf(platform), ct) ?? FilingSettings.Default;

    /// <summary>A DAT system's own way of filing, kept by its name, from before it was kept by platform.</summary>
    internal Task<FilingSettings?> ReadLegacyAsync(string systemName, CancellationToken ct) => ReadAsync(KeyOf(systemName), ct);

    /// <summary>Saves how a DAT system's arrivals are filed, as its platform's where Romdex knows it.</summary>
    public async Task SaveAsync(string systemName, FilingSettings value, CancellationToken ct)
    {
        if (Catalogue.Preferences.PlatformOf(systemName) is not { } platform)
        {
            await SaveAsync(KeyOf(systemName), JsonSerializer.Serialize(value, RomdexJson.Options), ct);
            return;
        }
        await RemoveAsync(KeyOf(systemName), ct);
        await SavePlatformAsync(platform, value, ct);
    }

    public Task SavePlatformAsync(string platform, FilingSettings value, CancellationToken ct) =>
        SaveAsync(PlatformKeyOf(platform), JsonSerializer.Serialize(value, RomdexJson.Options), ct);

    internal async Task RemoveAsync(string key, CancellationToken ct)
    {
        if (await db.Settings.FindAsync([key], ct) is { } setting)
        {
            db.Settings.Remove(setting);
            await db.SaveChangesAsync(ct);
        }
    }

    internal static string LegacyKeyOf(string systemName) => KeyOf(systemName);

    private async Task<FilingSettings?> ReadAsync(string key, CancellationToken ct) =>
        await db.Settings.FindAsync([key], ct) is { } setting
            ? JsonSerializer.Deserialize<FilingSettings>(setting.ValueJson, RomdexJson.Options)
            : null;

    private async Task SaveAsync(string key, string json, CancellationToken ct)
    {
        if (await db.Settings.FindAsync([key], ct) is { } setting)
            setting.ValueJson = json;
        else
            db.Settings.Add(new Setting { Key = key, ValueJson = json });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A folder inside the library as it's kept: forward slashes, none at either end. Null when it isn't one, such as
    /// one that climbs out with <c>..</c>.
    /// </summary>
    public static string? CleanFolder(string? folder)
    {
        var parts = (folder ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(p => p is "." or ".." || p.Contains(':') || p.Any(char.IsControl)))
            return null;
        return string.Join('/', parts);
    }

    /// <summary>
    /// The storage formats that make sense for a DAT's system: its platform's (see <see cref="FormatsForPlatformAsync"/>);
    /// for a system Romdex doesn't know, discs where most of its DAT's files are disc images.
    /// </summary>
    public async Task<IReadOnlyList<StorageFormat>> FormatsForAsync(CatalogueSystem system, CancellationToken ct)
    {
        if (KnownSystems.Find(system.Name) is { } known)
            return Formats(known);
        var names = await db.DumpFiles.Where(f => f.Dump!.SystemId == system.Id).Select(f => f.Name).Take(200).ToListAsync(ct);
        var discs = names.Count > 0 && names.Count(n => DiscExtensions.Contains(Path.GetExtension(n), StringComparer.OrdinalIgnoreCase)) * 2 >= names.Count;
        return !discs ? Cartridges : IsDolphin(system.Name) ? DolphinDiscs : Discs;
    }

    /// <summary>
    /// The storage formats that make sense for a platform, built in: a disc platform's games are kept as they came or as
    /// a CHD, or, for Dolphin's, an RVZ; any other's as they came, loose or zipped; and those nothing plays from a CHD,
    /// as they came only. No verifier is needed.
    /// </summary>
    public Task<IReadOnlyList<StorageFormat>> FormatsForPlatformAsync(KnownSystem platform, CancellationToken ct) => Task.FromResult(Formats(platform));

    private static IReadOnlyList<StorageFormat> Formats(KnownSystem platform) =>
        platform.Formats ?? (!PlatformFiles.Of(platform.Short).Disc ? Cartridges : IsDolphin(platform.Dats[0]) ? DolphinDiscs : Discs);

    private static readonly StorageFormat[] Cartridges = [StorageFormat.Keep, StorageFormat.Loose, StorageFormat.Zip];
    private static readonly StorageFormat[] Discs = [StorageFormat.Keep, StorageFormat.Chd];
    private static readonly StorageFormat[] DolphinDiscs = [StorageFormat.Keep, StorageFormat.Rvz];

    // Dolphin's systems: their DATs list one iso per disc, which RVZ holds whole.
    internal static bool IsDolphin(string name) =>
        name.Contains("GameCube", StringComparison.OrdinalIgnoreCase) || name.EndsWith(" - Wii", StringComparison.OrdinalIgnoreCase);
}
