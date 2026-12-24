using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PackSwitch.Core;

/// <summary>Fine: FiveM loads it. Blocked: only after a line in CitizenFX.ini. Refused: never, whatever is written.</summary>
public enum ReShadeState { Fine, Blocked, Refused }

/// <summary>
/// FiveM checks ReShade before loading it. These are the rules of its own source code:
/// components/rage-graphics-five/src/ReShadeFixups.cpp, IsValidGraphicsLibrary.
/// </summary>
public static class ReShade
{
    const string Section = "Addons", Key = "ReShade5";
    /// <summary>The only names FiveM loads as graphics mods.</summary>
    internal static readonly string[] Names = ["d3d8.dll", "d3d9.dll", "d3d10.dll", "d3d10_1.dll", "d3d11.dll", "dxgi.dll"];

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "GetPrivateProfileStringW")]
    static extern int Read(string section, string key, string missing, StringBuilder value, int size, string file);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "WritePrivateProfileStringW", SetLastError = true)]
    static extern bool Write(string section, string key, string value, string file);

    /// <summary>What FiveM expects on this PC. The number comes from the computer's name, so one line serves every pack.</summary>
    public static string Accepted(string? computer = null)
    {
        computer ??= Environment.GetEnvironmentVariable("COMPUTERNAME") ?? "a";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        uint h = 0;
        foreach (var b in Encoding.GetEncoding(0).GetBytes(computer))
        {
            h += (uint)(sbyte)(b is >= (byte)'A' and <= (byte)'Z' ? b + 32 : b);
            h += h << 10;
            h ^= h >> 6;
        }
        h += h << 3;
        h ^= h >> 11;
        h += h << 15;
        return $"ID:{h:x8} acknowledged that ReShade 5.x has a bug that will lead to game crashes";
    }

    /// <param name="product">Null when the file says nothing about itself: FiveM then loads it.</param>
    public static ReShadeState Judge(string? product, Version version, string? copyright, bool accepted) => product switch
    {
        null => ReShadeState.Fine,
        "ReShade" => version < new Version(3, 1) || version is { Major: 5, Minor: 9, Build: 0 } ? ReShadeState.Refused
            : version.Major >= 5 && !accepted ? ReShadeState.Blocked
            : ReShadeState.Fine,
        "ENBSeries" => version < new Version(0, 3, 8, 7) || copyright?.Contains("2019, Boris", StringComparison.Ordinal) == true ? ReShadeState.Refused : ReShadeState.Fine,
        _ => ReShadeState.Refused,
    };

    public static bool IsAccepted(string ini)
    {
        var value = new StringBuilder(256);
        Read(Section, Key, "", value, value.Capacity, ini);
        return value.ToString() == Accepted();
    }

    public static ReShadeState Of(string plugins, string ini)
    {
        var accepted = IsAccepted(ini);
        return Names.Select(n => Path.Combine(plugins, n)).Where(File.Exists).Select(f => OfFile(f, accepted).State).DefaultIfEmpty().Max();
    }

    public static (bool IsReShade, ReShadeState State) OfFile(string dll, bool accepted)
    {
        var v = FileVersionInfo.GetVersionInfo(dll);
        var described = v.ProductName is not null || v.FileVersion is not null || v.ProductVersion is not null;
        return (v.ProductName == "ReShade", Judge(described ? v.ProductName ?? "" : null, new Version(v.ProductMajorPart, v.ProductMinorPart, v.ProductBuildPart, v.ProductPrivatePart), v.LegalCopyright, accepted));
    }

    /// <summary>Tells whether a plugins folder brings ReShade, even when FiveM would refuse it.</summary>
    internal static bool IsIn(string plugins)
    {
        if (!Directory.Exists(plugins)) return false;
        if (File.Exists(Path.Combine(plugins, "ReShade.ini"))) return true;
        try { return Names.Select(n => Path.Combine(plugins, n)).Any(f => File.Exists(f) && FileVersionInfo.GetVersionInfo(f).ProductName == "ReShade"); }
        catch (IOException) { return false; }
    }

    /// <summary>Adds the line and leaves the rest of the file as it is. It is written on a copy that then takes the file's place.</summary>
    public static void Accept(string ini)
    {
        var copy = ini + ".packswitch";
        try
        {
            File.Copy(ini, copy, true);
            if (!Write(Section, Key, Accepted(), copy) || !IsAccepted(copy)) throw new IOException(T("CitizenFX.ini could not be changed."));
            File.Move(copy, ini, true);
        }
        finally { File.Delete(copy); }
    }
}

public sealed partial class Engine
{
    string Ini => Path.Combine(FiveM, "CitizenFX.ini");

    /// <summary>Whether FiveM will load the ReShade installed right now. Without CitizenFX.ini, FiveM never ran and nothing can be told.</summary>
    public ReShadeState InstalledReShade => File.Exists(Ini) ? ReShade.Of(Live("plugins"), Ini) : ReShadeState.Fine;

    public void AcceptReShade()
    {
        lock (_gate) { EnsureClosed(); ReShade.Accept(Ini); }
    }
}
