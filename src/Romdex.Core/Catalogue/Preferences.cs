using System.Text.Json;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// 1G1R preferences: everyone's default, and a platform's own where it has them, shared by every DAT of the platform,
/// such as No-Intro's and Redump's PSP. Kept by the platform's short name, such as <c>PSP</c>; a DAT system Romdex
/// doesn't know the platform of keeps its own by its name, as every system's were before.
/// </summary>
public sealed class Preferences(RomdexDbContext db, LibraryViews views)
{
    private const string DefaultKey = "preferences";

    private static string KeyOf(string systemName) => $"preferences:{systemName}";

    private static string PlatformKeyOf(string platform) => $"preferences:platform:{platform}";

    /// <summary>The platform a DAT system is of, by its short name, such as <c>PSP</c>; null for one Romdex doesn't know.</summary>
    public static string? PlatformOf(string systemName) => KnownSystems.Find(systemName)?.Short;

    /// <summary>A platform's preferences, and whether they're its own rather than the default.</summary>
    public async Task<(SystemPreferences Preferences, bool Own)> GetPlatformAsync(string platform, CancellationToken ct) =>
        await ReadAsync(PlatformKeyOf(platform), ct) is { } own ? (own, true) : (await GetDefaultAsync(ct), false);

    /// <summary>Saves a platform's own preferences; null goes back to the default.</summary>
    public Task SavePlatformAsync(string platform, SystemPreferences? value, CancellationToken ct) => WriteAsync(PlatformKeyOf(platform), value, ct);

    /// <summary>A DAT system's own preferences, kept by its name, from before they were kept by platform.</summary>
    internal Task<SystemPreferences?> ReadLegacyAsync(string systemName, CancellationToken ct) => ReadAsync(KeyOf(systemName), ct);

    /// <summary>Saves or, with null, removes a DAT system's own preferences kept by its name.</summary>
    internal Task SaveLegacyAsync(string systemName, SystemPreferences? value, CancellationToken ct) => WriteAsync(KeyOf(systemName), value, ct);

    public async Task<SystemPreferences> GetDefaultAsync(CancellationToken ct) =>
        await ReadAsync(DefaultKey, ct) ?? SystemPreferences.Default;

    /// <summary>
    /// A system's preferences, and whether they're its own rather than the default: its platform's, or from before
    /// they were kept by platform, its own.
    /// </summary>
    public async Task<(SystemPreferences Preferences, bool Own)> GetAsync(string systemName, CancellationToken ct) =>
        ((PlatformOf(systemName) is { } platform ? await ReadAsync(PlatformKeyOf(platform), ct) : null) ?? await ReadAsync(KeyOf(systemName), ct)) is { } own
            ? (own, true)
            : (await GetDefaultAsync(ct), false);

    public Task SaveDefaultAsync(SystemPreferences value, CancellationToken ct) => WriteAsync(DefaultKey, value, ct);

    /// <summary>Saves a system's own preferences, as its platform's; null goes back to the default.</summary>
    public async Task SaveAsync(string systemName, SystemPreferences? value, CancellationToken ct)
    {
        if (PlatformOf(systemName) is not { } platform)
        {
            await WriteAsync(KeyOf(systemName), value, ct);
            return;
        }
        // Its own from before goes, so it doesn't come back when the platform's are taken away.
        await WriteAsync(KeyOf(systemName), null, ct);
        await WriteAsync(PlatformKeyOf(platform), value, ct);
    }

    /// <summary>What's wrong with some preferences, by field; empty when nothing is.</summary>
    public static Dictionary<string, string[]> Validate(SystemPreferences value)
    {
        var errors = new Dictionary<string, string[]>();
        var all = value.Wanted.Concat(value.Fallback).Concat(value.Never).ToList();
        var unknown = all.Where(r => !DumpNames.KnownRegions.Contains(r, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();
        if (unknown.Count > 0)
            errors["regions"] = [$"Not regions the DATs use: {string.Join(", ", unknown)}."];
        else if (all.GroupBy(r => r, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList() is { Count: > 0 } twice)
            errors["regions"] = [$"A region goes in one tier only: {string.Join(", ", twice)} {(twice.Count == 1 ? "is" : "are")} in more than one."];
        if (value.Wanted.Count == 0)
            errors["wanted"] = ["Want at least one region."];
        if (value.Languages.Any(l => l.Length is < 2 or > 8))
            errors["languages"] = ["Languages are codes such as En or Fr."];
        return errors;
    }

    private async Task<SystemPreferences?> ReadAsync(string key, CancellationToken ct)
    {
        if (await db.Settings.FindAsync([key], ct) is not { } setting)
            return null;
        using var json = JsonDocument.Parse(setting.ValueJson);
        return json.RootElement.TryGetProperty("wanted", out _)
            ? json.RootElement.Deserialize<SystemPreferences>(RomdexJson.Options)
            : FromRegionList(json.RootElement.Deserialize<RegionList>(RomdexJson.Options)!);
    }

    /// <summary>Preferences saved before the tiers, as one ordered list of regions and whether to keep to it.</summary>
    internal sealed record RegionList(IReadOnlyList<string> Regions, IReadOnlyList<string> Languages, bool OnlyListedRegions, IReadOnlyList<DumpKind> Hidden);

    /// <summary>
    /// The tiers for preferences saved as a list: the first region wanted and the rest fallbacks, in order; keeping to
    /// the list makes every other region never. Saved again, they're saved as tiers.
    /// </summary>
    internal static SystemPreferences FromRegionList(RegionList old)
    {
        var listed = old.Regions.Count > 0 ? old.Regions : SystemPreferences.Default.Wanted;
        var never = old.OnlyListedRegions
            ? DumpNames.KnownRegions.Where(r => !listed.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList()
            : [];
        return new SystemPreferences([listed[0]], [.. listed.Skip(1)], never, old.Languages, old.Hidden);
    }

    private async Task WriteAsync(string key, SystemPreferences? value, CancellationToken ct)
    {
        var setting = await db.Settings.FindAsync([key], ct);
        if (value is null)
        {
            if (setting is not null)
                db.Settings.Remove(setting);
        }
        else if (setting is null)
            db.Settings.Add(new Setting { Key = key, ValueJson = JsonSerializer.Serialize(value, RomdexJson.Options) });
        else
            setting.ValueJson = JsonSerializer.Serialize(value, RomdexJson.Options);
        await db.SaveChangesAsync(ct);
        views.Invalidate();
    }
}

/// <summary>Between the API's kinds of dump and the catalogue's flags.</summary>
public static class DumpKindNames
{
    public static DumpKinds ToFlags(IEnumerable<DumpKind> kinds) =>
        kinds.Aggregate(DumpKinds.None, (all, kind) => all | Enum.Parse<DumpKinds>(kind.ToString()));

    public static IReadOnlyList<DumpKind> FromFlags(DumpKinds kinds) =>
        Enum.GetValues<DumpKind>().Where(k => kinds.HasFlag(Enum.Parse<DumpKinds>(k.ToString()))).ToList();
}
