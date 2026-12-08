namespace Romdex.Core.Catalogue;

/// <summary>
/// One way a platform's games come, which a copy of a game must be in to be taken: a disc image, a cartridge's ROM, a
/// PS3 game's folder, a PKG with its licence, and so on.
/// </summary>
/// <param name="Token">What retrievers are told, such as <c>iso</c>, <c>cue+bin</c> or <c>pkg+rap</c>.</param>
/// <param name="Name">What people are told, such as <c>PKG with its RAP licence</c>.</param>
/// <param name="Extensions">The extensions of the file that makes a copy this format, such as <c>.pkg</c>; empty for a folder.</param>
/// <param name="Folder">For a folder: what's in it, such as <c>PS3_GAME</c>; the copy is the folder holding it.</param>
/// <param name="With">An extension the copy needs a file of besides, such as <c>.rap</c> for a PKG.</param>
public sealed record CopyFormat(string Token, string Name, string[] Extensions, string? Folder = null, string? With = null)
{
    /// <summary>A folder, kept whole as it is, rather than files igir files.</summary>
    public bool IsFolder => Folder is not null;

    /// <summary>
    /// Whether some files are a copy in this format: their paths, relative to where they arrived, inside archives by the
    /// entry's name.
    /// </summary>
    public bool Holds(IReadOnlyCollection<string> paths)
    {
        if (Folder is { } marker)
            return paths.Any(p => p.Replace('\\', '/').Split('/').SkipLast(1).Any(part => part.Equals(marker, StringComparison.OrdinalIgnoreCase)));
        var extensions = paths.Select(p => Path.GetExtension(p).ToLowerInvariant()).ToHashSet();
        return Extensions.Any(extensions.Contains) && (With is null || extensions.Contains(With));
    }
}

/// <summary>
/// The formats each platform's games are taken in, the most wanted first. Some are set here, for platforms whose games
/// come in ways a file's extension doesn't say, such as the PS3's; the rest are its game files' extensions, built in
/// (see <see cref="PlatformFiles"/>), with CHD for discs and RVZ for GameCube and Wii. A platform Romdex has none for
/// takes any file but a picture, a text or a web link.
/// </summary>
public sealed class PlatformFormats
{
    private static readonly Dictionary<string, CopyFormat[]> Set = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PS3"] =
        [
            new("iso", "A disc image", [".iso"]),
            new("folder", "The game's folder, with PS3_GAME in it", [], Folder: "PS3_GAME"),
            new("pkg+rap", "A PKG with its RAP licence", [".pkg"], With: ".rap"),
        ],
        ["PSV"] =
        [
            new("folder", "A NoNpDrm folder, with sce_sys in it", [], Folder: "sce_sys"),
            new("vpk", "A VPK", [".vpk"]),
        ],
        ["Switch"] =
        [
            new("nsp", "An NSP", [".nsp"]),
            new("nsz", "An NSZ", [".nsz"]),
            new("xci", "An XCI", [".xci"]),
            new("xcz", "An XCZ", [".xcz"]),
        ],
        ["Wii U"] =
        [
            new("wua", "A WUA", [".wua"]),
            new("folder", "A loadiine folder, with meta in it", [], Folder: "meta"),
            new("wud", "A WUD or WUX disc image", [".wud", ".wux"]),
        ],
    };

    // What's never a game, whatever the platform: what comes beside one.
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".nfo", ".diz", ".url", ".html", ".htm", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".pdf", ".md",
        ".log", ".sfv", ".md5", ".sha1", ".json", ".xml", ".dat", ".torrent", ".exe", ".lnk",
    };

    /// <summary>The formats a platform's games are taken in, the most wanted first.</summary>
    public Task<IReadOnlyList<CopyFormat>> ForAsync(KnownSystem platform, CancellationToken ct) => Task.FromResult(For(platform));

    /// <summary>The formats a platform's games are taken in, the most wanted first.</summary>
    public static IReadOnlyList<CopyFormat> For(KnownSystem platform)
    {
        if (Set.TryGetValue(platform.Short, out var set))
            return set;
        var files = PlatformFiles.Of(platform.Short);
        if (files.Extensions.Length == 0)
            return [new CopyFormat("any", "Any game file", [])];
        var formats = new List<CopyFormat>();
        foreach (var extension in files.Extensions)
        {
            if (extension == ".cue")
                formats.Add(new CopyFormat("cue+bin", "A cue sheet with its tracks", [".cue"], With: ".bin"));
            else if (extension == ".gdi")
                formats.Add(new CopyFormat("gdi", "A GDI with its tracks", [".gdi"]));
            else
                formats.Add(new CopyFormat(extension[1..], $"{extension[1..].ToUpperInvariant()} files", [extension]));
        }
        if (files.Disc)
        {
            var kept = Downloads.Filing.IsDolphin(platform.Dats[0])
                ? new CopyFormat("rvz", "RVZ, as Dolphin keeps discs", [".rvz"])
                : new CopyFormat("chd", "CHD", [".chd"]);
            formats.RemoveAll(f => f.Token == kept.Token);
            formats.Add(kept);
        }
        return formats;
    }

    /// <summary>The format some arrived files are a copy in, of those a platform takes; null when they're none of them.</summary>
    public static CopyFormat? Of(IReadOnlyList<CopyFormat> formats, IReadOnlyCollection<string> paths)
    {
        foreach (var format in formats)
        {
            if (format.Token == "any")
                return paths.Any(p => !NotGames.Contains(Path.GetExtension(p))) ? format : null;
            if (format.Holds(paths))
                return format;
        }
        return null;
    }

    /// <summary>Whether a file is only what comes beside a game, such as a text file or a picture.</summary>
    public static bool Beside(string path) => NotGames.Contains(Path.GetExtension(path));
}
