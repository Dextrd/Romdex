using System.Globalization;
using System.Text;
using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Plugins.Shared;

// Shared by the catalogue plugins that read a list a source publishes, such as titledb's or NoPayStation's, rather than
// ask an API: each is compiled into the plugin that uses it, as plugins only reference the contracts.

/// <summary>
/// Lists a catalogue downloads into its data folder and reads again every so often: one that can't be fetched is read
/// as it was last fetched, and tried again an hour later; without one fetched before, the catalogue is unavailable.
/// </summary>
internal sealed class ListFiles(HttpClient http, string folder, TimeSpan every)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    private readonly Dictionary<string, DateTime> _failedAt = new(StringComparer.Ordinal);

    /// <summary>Where a list is kept, by its name.</summary>
    public string PathOf(string name) => Path.Combine(folder, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));

    /// <summary>Whether a list kept is older than <c>every</c>, or isn't kept.</summary>
    public bool Due(string name) => !File.Exists(PathOf(name)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(PathOf(name)) >= every;

    /// <summary>
    /// A list's path, fetched first when it's due and wasn't tried within the hour. Streamed to disk, so a big list
    /// needn't be held whole.
    /// </summary>
    /// <param name="read">Checks a list fetched is one before it replaces the one kept; throws when it isn't.</param>
    public async Task<string> FetchAsync(string name, string url, CancellationToken ct, Func<string, CancellationToken, Task>? read = null)
    {
        var path = PathOf(name);
        if (!Due(name) || File.Exists(path) && _failedAt.TryGetValue(name, out var failed) && DateTime.UtcNow - failed < RetryAfter)
            return path;
        try
        {
            Directory.CreateDirectory(folder);
            var part = path + ".part";
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"{new Uri(url).Host} answered {(int)response.StatusCode} for {name}");
                await using var to = File.Create(part);
                await (await response.Content.ReadAsStreamAsync(ct)).CopyToAsync(to, ct);
            }
            if (read is not null)
                await read(part, ct);
            File.Move(part, path, overwrite: true);
            _failedAt.Remove(name);
            return path;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _failedAt[name] = DateTime.UtcNow;
            if (File.Exists(path))
                return path;
            throw new CatalogueUnavailableException($"Couldn't fetch {name}: {e.Message}", e);
        }
    }
}

/// <summary>Names as the list catalogues compare them, and their search.</summary>
internal static class ListNames
{
    /// <summary>A name as it's shown: without trademark signs, and with its spaces tidied.</summary>
    public static string Clean(string name) =>
        string.Join(' ', name.Replace("™", "").Replace("®", "").Replace("©", "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>A name's words, lower-cased, without accents or punctuation, as the core's game names are compared.</summary>
    public static string[] Words(string name)
    {
        var key = new StringBuilder(name.Length);
        foreach (var c in name.Replace("&", " and ").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c))
                key.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                key.Append(' ');
        return key.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// What's named like the text: every word of it in the name, the name itself first, then names that start with it,
    /// then the shortest.
    /// </summary>
    public static IReadOnlyList<T> Search<T>(IEnumerable<T> items, Func<T, string> name, string text, int limit)
    {
        var words = Words(text);
        if (words.Length == 0)
            return [];
        var key = string.Concat(words);
        return items.Select(i => (Item: i, Words: Words(name(i))))
            .Where(x => words.All(w => x.Words.Contains(w)))
            .OrderBy(x => string.Concat(x.Words) == key ? 0 : string.Concat(x.Words).StartsWith(key, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(x => x.Words.Length)
            .Take(Math.Max(limit, 1))
            .Select(x => x.Item).ToList();
    }
}
