namespace Romdex.Core.Catalogue;

/// <summary>
/// What each platform's games are kept as, built in rather than read from a verifier's DATs: the extensions of its game
/// files, the most wanted first; whether its games are discs, which can be kept as a CHD or, for Dolphin's, an RVZ; and
/// the names of its BIOS and firmware files, which are no game. Romdex needs no verifier to file, take and find them.
/// </summary>
/// <param name="Extensions">Its game files' extensions, lowercased with the dot, the most wanted first; empty for any.</param>
/// <param name="Disc">Its games are discs.</param>
/// <param name="Bios">The names of its BIOS and firmware files, lowercased, as emulators look for them.</param>
public sealed record PlatformFiles(string[] Extensions, bool Disc = false, string[]? Bios = null)
{
    private static readonly PlatformFiles Any = new([]);

    // Extensions of disc images that say nothing of the platform.
    private static readonly string[] Cd = [".cue", ".chd", ".iso", ".ccd", ".img"];

    private static readonly Dictionary<string, PlatformFiles> ByPlatform = new(StringComparer.OrdinalIgnoreCase)
    {
        // Nintendo
        ["NES"] = new([".nes", ".unf", ".unif"]),
        ["FDS"] = new([".fds"], Bios: ["disksys.rom"]),
        ["SNES"] = new([".sfc", ".smc", ".swc", ".fig", ".bs"]),
        ["N64"] = new([".z64", ".n64", ".v64"]),
        ["64DD"] = new([".ndd"], Bios: ["64dd_ipl.bin"]),
        ["GC"] = new([".iso", ".gcm", ".rvz", ".gcz", ".ciso", ".wia"], Disc: true),
        ["Wii"] = new([".iso", ".wbfs", ".rvz", ".wia", ".gcz", ".ciso"], Disc: true),
        ["Wii U"] = new([".wua", ".wud", ".wux", ".rpx"]),
        ["Switch"] = new([".nsp", ".nsz", ".xci", ".xcz"]),
        ["GB"] = new([".gb", ".sgb"], Bios: ["gb_bios.bin", "dmg_boot.bin", "sgb_bios.bin"]),
        ["GBC"] = new([".gbc"], Bios: ["gbc_bios.bin", "cgb_boot.bin"]),
        ["GBA"] = new([".gba"], Bios: ["gba_bios.bin"]),
        ["VB"] = new([".vb", ".vboy"]),
        ["DS"] = new([".nds"], Bios: ["bios7.bin", "bios9.bin", "firmware.bin"]),
        ["DSi"] = new([".nds", ".dsi"], Bios: ["dsi_bios7.bin", "dsi_bios9.bin", "dsi_firmware.bin", "dsi_nand.bin"]),
        ["3DS"] = new([".3ds", ".cci", ".cia", ".cxi", ".3dsx"], Bios: ["aes_keys.txt", "boot9.bin", "boot11.bin"]),

        // Sega
        ["SMS"] = new([".sms"], Bios: ["bios.sms", "bios_e.sms", "bios_u.sms", "bios_j.sms"]),
        ["GG"] = new([".gg"], Bios: ["bios.gg"]),
        ["MD"] = new([".md", ".gen", ".smd", ".bin"]),
        ["32X"] = new([".32x", ".bin"], Bios: ["32x_g_bios.bin", "32x_m_bios.bin", "32x_s_bios.bin"]),
        ["MCD"] = new(Cd, Disc: true, Bios: ["bios_cd_e.bin", "bios_cd_j.bin", "bios_cd_u.bin"]),
        ["SAT"] = new([.. Cd, ".mds"], Disc: true, Bios: ["sega_101.bin", "mpr-17933.bin", "mpr-18811-mx.ic1", "mpr-19367-mx.ic1", "saturn_bios.bin"]),
        ["DC"] = new([".gdi", ".chd", ".cdi", ".cue"], Disc: true, Bios: ["dc_boot.bin", "dc_flash.bin"]),

        // Sony
        ["PS1"] = new([.. Cd, ".pbp"], Disc: true,
            Bios: ["scph1001.bin", "scph5500.bin", "scph5501.bin", "scph5502.bin", "scph7001.bin", "scph7502.bin", "scph101.bin", "psxonpsp660.bin"]),
        ["PS2"] = new([".iso", ".chd", ".cue", ".cso", ".zso"], Disc: true),
        ["PS3"] = new([".iso", ".pkg"]),
        ["PS4"] = new([".pkg"]),
        ["PS5"] = new([".pkg"]),
        ["PSP"] = new([".iso", ".cso", ".chd", ".pbp"], Disc: true),
        ["PSV"] = new([".vpk"]),

        // Microsoft
        ["XBOX"] = new([".iso", ".xiso"], Disc: true),
        ["X360"] = new([".iso", ".xex"], Disc: true),

        // NEC
        ["PCE"] = new([".pce", ".sgx"]),
        ["PCECD"] = new(Cd, Disc: true, Bios: ["syscard3.pce", "syscard2.pce", "syscard1.pce", "gexpress.pce"]),
        ["PC-FX"] = new(Cd, Disc: true, Bios: ["pcfx.rom"]),

        // SNK
        ["NGCD"] = new(Cd, Disc: true, Bios: ["neocd.bin", "neocd_f.rom", "neocd_sf.rom", "neocd_t.rom", "neocd_st.rom", "neocd_z.rom", "neocd_sz.rom", "front-sp1.bin", "top-sp1.bin"]),
        ["NGP"] = new([".ngp"]),
        ["NGPC"] = new([".ngc", ".ngpc"]),

        // Bandai
        ["WS"] = new([".ws"]),
        ["WSC"] = new([".wsc"]),

        // Atari
        ["2600"] = new([".a26", ".bin"]),
        ["7800"] = new([".a78", ".bin"], Bios: ["7800 bios (u).rom", "7800 bios (e).rom"]),
        ["Lynx"] = new([".lnx", ".lyx"], Bios: ["lynxboot.img"]),
        ["Jaguar"] = new([".j64", ".jag"]),

        // Others
        ["CV"] = new([".col", ".cv"], Bios: ["colecovision.rom", "coleco.rom"]),
        ["3DO"] = new([.. Cd], Disc: true, Bios: ["panafz1.bin", "panafz10.bin", "panafz10-norsa.bin", "panafz1j.bin", "goldstar.bin", "sanyotry.bin", "3do_arcade_saot.bin"]),
    };

    /// <summary>What a platform's games are kept as, by its short name; any file, not discs, for one not listed.</summary>
    public static PlatformFiles Of(string platform) => ByPlatform.GetValueOrDefault(platform) ?? Any;

    // Extensions that are often something else besides, such as a Markdown file: they say nothing of a platform.
    private static readonly HashSet<string> Also = new(StringComparer.OrdinalIgnoreCase) { ".md" };

    // Each extension that's only ever one platform's, such as .gba: what says a file's platform where nothing else does.
    private static readonly Dictionary<string, string> OnlyOne = ByPlatform
        .SelectMany(p => p.Value.Extensions.Where(e => !Also.Contains(e)).Select(e => (Extension: e, Platform: p.Key)))
        .GroupBy(p => p.Extension, StringComparer.OrdinalIgnoreCase)
        .Where(g => g.Select(p => p.Platform).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        .ToDictionary(g => g.Key, g => g.First().Platform, StringComparer.OrdinalIgnoreCase);

    /// <summary>The platform a file's extension says, where only one platform's games have it; null otherwise.</summary>
    public static string? PlatformOf(string path) => OnlyOne.GetValueOrDefault(Path.GetExtension(path));

    private static readonly HashSet<string> BiosNames = ByPlatform.Values.SelectMany(p => p.Bios ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a file is named as a platform's BIOS or firmware is, such as <c>scph5501.bin</c>: no game.</summary>
    public static bool IsBios(string path) => BiosNames.Contains(Path.GetFileName(path));
}
