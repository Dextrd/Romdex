using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A picture of each system, for the Library's grid of them: libretro's drawing of the console from RetroArch's
/// Systematic theme (retroarch-assets, CC BY 4.0), which it names as the DATs name systems. Fetched the first time it's
/// shown and kept in the data folder's <c>system-art</c> folder; one libretro hasn't is asked after again in a week.
/// </summary>
public sealed class SystemArt(IHttpClientFactory clients, IOptions<RomdexOptions> options, ILogger<SystemArt> logger)
{
    /// <summary>Where libretro keeps the drawings, each at <c>{base}/{DAT name}.png</c>.</summary>
    public const string BaseUrl = "https://raw.githubusercontent.com/libretro/retroarch-assets/master/xmb/systematic/png";

    /// <summary>How long before a system libretro had no picture of is asked after again.</summary>
    public static readonly TimeSpan NoneAgain = TimeSpan.FromDays(7);

    private readonly ConcurrentDictionary<string, Task<string?>> _finding = new(StringComparer.Ordinal);

    private string Root => Path.Combine(options.Value.DataPath, "system-art");

    /// <summary>The kept picture of the system with this DAT name, fetching it if it isn't kept; null when libretro has none.</summary>
    public async Task<string?> GetAsync(string systemName, CancellationToken ct)
    {
        var path = Path.Combine(Root, Safe(systemName) + ".png");
        if (File.Exists(path))
            return path;
        var none = path + ".none";
        if (File.Exists(none) && File.GetLastWriteTimeUtc(none) > DateTime.UtcNow - NoneAgain)
            return null;
        return await _finding.GetOrAdd(systemName, name => FetchAsync(name, path, none)).WaitAsync(ct);
    }

    // The names libretro may have it under: as its DAT names it, without what's in brackets, and as other DATs name it.
    private static IEnumerable<string> Names(string systemName) =>
        new[] { systemName, systemName.Split(" (")[0] }.Concat(KnownSystems.Find(systemName)?.Dats ?? []).Distinct(StringComparer.Ordinal);

    private async Task<string?> FetchAsync(string systemName, string path, string none)
    {
        try
        {
            using var http = clients.CreateClient(CoverCache.HttpClientName);
            foreach (var name in Names(systemName))
            {
                using var response = await http.GetAsync($"{BaseUrl}/{Uri.EscapeDataString(name)}.png");
                if (!response.IsSuccessStatusCode)
                    continue;
                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (!bytes.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]))
                    continue;
                Directory.CreateDirectory(Root);
                await File.WriteAllBytesAsync(path, bytes);
                File.Delete(none);
                return path;
            }
            Directory.CreateDirectory(Root);
            await File.WriteAllTextAsync(none, "");
            return null;
        }
        catch (HttpRequestException e)
        {
            logger.LogInformation("Couldn't fetch a picture of {System}: {Message}", systemName, e.Message);
            return null;
        }
        finally
        {
            _finding.TryRemove(systemName, out _);
        }
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
