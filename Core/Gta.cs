using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>
/// Game: encrypted like the game's own. Audio: open archive of sounds. Mod: FiveM reads it from mods.
/// Bare: open archive without the sheet FiveM asks for, such as an add-on for GTA V alone.
/// </summary>
public enum RpfKind { Unknown, Game, Audio, Mod, Bare }

/// <summary>What packs may change in the GTA V folder, and how files meant for it are recognised.</summary>
public static partial class Gta
{
    /// <summary>Folder kept inside GTA V, so that setting a file aside never crosses drives.</summary>
    public const string Home = "_PackSwitch";
    const string Sfx = @"x64\audio\sfx";

    /// <summary>Folders owned by ENB or ReShade. They are swapped as a whole, never merged.</summary>
    internal static bool HasEnb(string folder) => File.Exists(Path.Combine(folder, "enbseries.ini")) || File.Exists(Path.Combine(folder, "enblocal.ini")) || Directory.Exists(Path.Combine(folder, "enbseries"));

    public static readonly string[] Folders = ["enbseries", "shaderinput", "enbcache", "reshade-shaders"];

    /// <summary>Everything an ENB or ReShade leaves in the GTA V folder. Two of them must never be mixed.</summary>
    public static readonly string[] Injected =
        [.. Folders, "d3d11.dll", "dxgi.dll", "d3dcompiler_46e.dll", "enbfeeder.asi", "enbfeeder.ini", "enblocal.ini", "enbseries.ini", "ReShade.ini"];

    static readonly HashSet<string> GameDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "bink2w64.dll", "d3dcompiler_46.dll", "d3dcompiler_47.dll", "d3dcsx_46.dll", "fvad.dll", "GFSDK_ShadowLib.win64.dll", "GFSDK_TXAA.win64.dll",
        "GFSDK_TXAA_AlphaResolve.win64.dll", "GPUPerfAPIDX11-x64.dll", "libcurl.dll", "libtox.dll", "NvPmApi.Core.win64.dll", "opus.dll", "opusenc.dll",
        "XCurl.dll", "zlib1.dll", "steam_api64.dll", "EOSSDK-Win64-Shipping.dll",
    };

    /// <summary>Sound archives every GTA V has, for when its folder is not known.</summary>
    static readonly string[] BaseSounds = ("ANIMALS ANIMALS_FAR ANIMALS_NEAR CUTSCENE_MASTERED_ONLY DLC_GTAO INTERACTIVE_MUSIC ONESHOT_AMBIENCE PAIN POLICE_SCANNER PROLOGUE "
        + "RADIO_01_CLASS_ROCK RADIO_02_POP RADIO_03_HIPHOP_NEW RADIO_04_PUNK RADIO_05_TALK_01 RADIO_06_COUNTRY RADIO_07_DANCE_01 RADIO_08_MEXICAN RADIO_09_HIPHOP_OLD "
        + "RADIO_11_TALK_02 RADIO_12_REGGAE RADIO_13_JAZZ RADIO_14_DANCE_02 RADIO_15_MOTOWN RADIO_16_SILVERLAKE RADIO_17_FUNK RADIO_18_90S_ROCK RADIO_ADVERTS RADIO_NEWS "
        + "RESIDENT SCRIPT SS_AC SS_DE SS_FF SS_GM SS_NP SS_QR SS_ST SS_UZ STREAMED_AMBIENCE STREAMED_VEHICLES STREAMED_VEHICLES_GRANULAR STREAMED_VEHICLES_GRANULAR_NPC "
        + "STREAMED_VEHICLES_LOW_LATENCY STREAMS S_FULL_AMB_F S_FULL_AMB_M S_FULL_GAN S_FULL_SER S_MINI_AMB S_MINI_GAN S_MINI_SER S_MISC WEAPONS_PLAYER").Split(' ');

    public static bool IsGame(string? dir) => dir is not null && File.Exists(Path.Combine(dir, "GTA5.exe"));

    /// <summary>The GTA V folder FiveM itself uses, whatever the shop it came from.</summary>
    public static string? Find(string fivemApp)
    {
        var ini = Path.Combine(fivemApp, "CitizenFX.ini");
        if (!File.Exists(ini)) return null;
        var line = File.ReadLines(ini).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("IVPath=", StringComparison.OrdinalIgnoreCase));
        var dir = line?["IVPath=".Length..].Trim();
        return IsGame(dir) ? Path.GetFullPath(dir!) : null;
    }

    public static HashSet<string> Sounds(string? gta)
    {
        var names = new HashSet<string>(BaseSounds.Select(n => n + ".rpf"), StringComparer.OrdinalIgnoreCase);
        var dir = gta is null ? null : Path.Combine(gta, Sfx);
        if (Directory.Exists(dir)) names.UnionWith(Directory.EnumerateFiles(dir, "*.rpf").Select(f => Path.GetFileName(f)));
        return names;
    }

    public static string SoundPath(string file) => Path.Combine(Sfx, file);
    public static bool IsSound(string rel) => rel.StartsWith(Sfx + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sounds that servers in pure mode 1 let through (glue/src/PurePackfile.cpp). With any other changed one
    /// installed, FiveM stops with an error when it joins such a server.
    /// </summary>
    public static bool IsToleratedSound(string file) =>
        file.Equals("RESIDENT.rpf", StringComparison.OrdinalIgnoreCase) || file.Equals("WEAPONS_PLAYER.rpf", StringComparison.OrdinalIgnoreCase)
        || file.StartsWith("STREAMED_VEHICLES", StringComparison.OrdinalIgnoreCase) || file.StartsWith("RADIO", StringComparison.OrdinalIgnoreCase);

    /// <summary>GTA V's own mods folder, which only OpenIV reads in single player. FiveM never looks there.</summary>
    public static bool IsSolo(string rel) => rel.StartsWith("mods\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>One of the libraries that come with the game.</summary>
    public static bool IsGameFile(string name) => GameDlls.Contains(name);

    /// <summary>The whole folder for ENB folders, otherwise the file itself.</summary>
    public static string UnitOf(string rel)
    {
        var top = rel.Split('\\')[0];
        return Folders.FirstOrDefault(f => f.Equals(top, StringComparison.OrdinalIgnoreCase)) ?? rel;
    }

    // Folder names such as "GTA5", "GTA V", "Grand Theft Auto V", "Dossier GTA V" or "A mettre dans GTA V", but not "Pack GTA RP".
    [GeneratedRegex(@"^\W*(?:\d+\W+)?(?:(?:dossier|fichiers?|racine|root|mettre|dans|a|à|le|la|du|de|pour|files?|folder|put|in|into|to|for)\W+)*(?:grand\W?theft\W?auto|gta)\W*(?:v|5)?(?:\W+(?:folder|dossier|root|racine|files?|fichiers?|directory|legacy|enb))*\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex FolderName();
    public static bool IsFolderName(string name) => FolderName().IsMatch(name);

    [GeneratedRegex(@"^(update|x64|common|common\.rpf|x64[a-z]\.rpf)$", RegexOptions.IgnoreCase)]
    private static partial Regex GameTop();
    /// <summary>GTA V's own mods folder copies the game's layout. FiveM's holds loose archives.</summary>
    public static bool IsGameLayout(string firstPart) => GameTop().IsMatch(firstPart);

    /// <summary>
    /// True for files a pack may place in the GTA V folder. The game's own programs, libraries and
    /// main archives are never replaced: an outdated copy would keep the game and FiveM from starting.
    /// </summary>
    public static bool Accepts(string rel)
    {
        var parts = rel.Split('\\');
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        if (Files.IsProgram(rel) || ext == ".url") return false;
        if (parts.Length == 1) return ext is ".dll" or ".asi" or ".ini" or ".addon" or ".addon64" && !GameDlls.Contains(rel);
        if (Folders.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return true;
        if (parts[0].Equals("mods", StringComparison.OrdinalIgnoreCase)) return IsGameLayout(parts[1]);
        return IsSound(rel) && parts.Length == 4 && ext == ".rpf";
    }

    /// <summary>FiveM skips this archive when it lies in mods. False for a file that is no archive at all.</summary>
    public static bool IsUnreadable(string file) => Path.GetExtension(file).Equals(".rpf", StringComparison.OrdinalIgnoreCase) && Inspect(file) is RpfKind.Game or RpfKind.Audio or RpfKind.Bare;

    /// <summary>
    /// Looks inside an archive. Rockstar encrypts the game's own archives, while FiveM only loads
    /// open ones or its own format, so the header tells them apart whatever the file is called.
    /// </summary>
    public static RpfKind Inspect(string file)
    {
        using var s = File.OpenRead(file);
        Span<byte> head = stackalloc byte[16];
        if (s.ReadAtLeast(head, 16, false) < 16 || BinaryPrimitives.ReadUInt32LittleEndian(head) != 0x52504637) return RpfKind.Unknown;
        var entries = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(head[8..]);
        switch (BinaryPrimitives.ReadUInt32LittleEndian(head[12..]))
        {
            case 0x0FFFFFF9 or 0x0FEFFFFF: return RpfKind.Game;
            // Signed for FiveM by its author.
            case 0x50584643: return RpfKind.Mod;
            case 0 or 0x4E45504F: break;
            default: return RpfKind.Unknown;
        }
        if (length > 16 << 20 || 16 + entries * 16L + length > s.Length) return RpfKind.Unknown;
        s.Position = 16 + entries * 16L;
        var names = new byte[length];
        s.ReadExactly(names);
        var list = Encoding.Latin1.GetString(names).Split('\0');
        bool Has(string file) => list.Any(n => n.Equals(file, StringComparison.OrdinalIgnoreCase));
        // FiveM's own rule (citizen-mod-loader-five/src/ModPackage.cpp and VFSRagePackfile7.cpp): an archive
        // in mods needs an assembly.xml and the "OPEN" mark. It skips any other without a word.
        if (Has("assembly.xml") && BinaryPrimitives.ReadUInt32LittleEndian(head[12..]) != 0) return RpfKind.Mod;
        if (Has("assembly.xml") || Has("content.xml") || Has("setup2.xml")) return RpfKind.Bare;
        return list.Any(n => n.EndsWith(".awc", StringComparison.OrdinalIgnoreCase)) ? RpfKind.Audio : RpfKind.Bare;
    }
}
