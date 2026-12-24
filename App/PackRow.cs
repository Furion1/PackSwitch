using System.Windows.Media;
using PackSwitch.Core;

namespace PackSwitch;

/// <summary>Last tile of the grid: always shows where packs can be dropped.</summary>
public sealed class ImportTile { }

public sealed class PackRow(PackInfo p, ImageSource? image)
{
    public string Name => p.Name;
    public bool IsActive => p.IsActive;
    public ImageSource? Image => image;
    public ImageSource? Gray { get; } = Cover.Gray(image);
    public bool HasImage => image is not null;
    public bool NoImage => image is null;
    public Color TintColor { get; } = Sphere.Tint(p.Name);
    public Brush Tint { get; } = Shade.Of(Sphere.Tint(p.Name), 1);
    /// <summary>A little of that color behind the sphere, on a card without a picture.</summary>
    public Brush Glow { get; } = Halo(Sphere.Tint(p.Name));
    public bool Favorite => p.Favorite;
    /// <summary>What the pack brings, in words players know.</summary>
    public IEnumerable<string> Parts
    {
        get
        {
            if (p.Mods > 0) yield return Many(p.Mods, "mod");
            if (p.HasReShade) yield return "ReShade";
            // Its settings are left out: the button that brings them back is shown instead.
            if (p.HasEnb && !GtaOff) yield return "ENB";
        }
    }
    public DateTime? LastUsed => p.LastUsed;
    public long Bytes => p.ModsBytes + p.PluginsBytes + p.CitizenBytes + p.GtaBytes + p.SoundBytes + p.SoloBytes;
    public bool HasSound => p.Sounds > 0;
    public bool HasGta => p.Gta > 0;
    public bool HasSolo => p.Solo > 0;
    public bool SoloOn => p.SoloOn;
    public bool SoundOn => p.SoundOn;
    public bool GtaOn => p.GtaOn;
    /// <summary>The card only shows the GTA part when it is off: that is unusual and changes how the pack looks.</summary>
    public bool GtaOff => p.Gta > 0 && !p.GtaOn;
    public long GtaBytes => p.GtaBytes;
    public long SoundBytes => p.SoundBytes;
    public string SoundLabel => Many(p.Sounds, "game sound");
    public string GtaLabel => T($"{Many(p.Gta, "file")} for the GTA V folder, such as the ENB");
    public string SoundTip => SoundLabel + $" ({Files.FormatSize(p.SoundBytes)}). " + State(p.SoundOn);
    public string GtaTip => GtaLabel + $" ({Files.FormatSize(p.GtaBytes)}). " + State(p.GtaOn);
    static string State(bool on) => on
        ? T("Installed with this pack. Click to play without them.")
        : T("Left out. Click to install them with this pack.");
    public string Size => Bytes == 0 ? T("Empty") : Files.FormatSize(Bytes);
    public string ActionName => T($"Activate {p.Name}");
    public string MoreName => T($"Options for {p.Name}");
    public string Used => p.LastUsed is { } d ? When(d) : T("never used");

    static RadialGradientBrush Halo(Color c)
    {
        var b = new RadialGradientBrush(Color.FromArgb(0x34, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)) { Center = new(0.2, 0.2), GradientOrigin = new(0.2, 0.2), RadiusX = 0.85, RadiusY = 0.8 };
        b.Freeze();
        return b;
    }

    static string When(DateTime d) => (DateTime.Today - d.Date).Days switch
    {
        <= 0 => T("today"),
        1 => T("yesterday"),
        < 7 and var n => T($"{n} days ago"),
        _ => d.Year == DateTime.Today.Year ? d.ToString(T("MMM d"), Culture) : d.ToString(T("MMM d, yyyy"), Culture),
    };

    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (p.Mods > 0) parts.Add($"{Many(p.Mods, "mod")} ({Files.FormatSize(p.ModsBytes)})");
            if (p.Plugins > 0) parts.Add($"plugins ({Files.FormatSize(p.PluginsBytes)})");
            if (p.Citizen > 0) parts.Add($"citizen ({Many(p.Citizen, "file")})");
            if (p.Gta > 0) parts.Add($"GTA V ({Files.FormatSize(p.GtaBytes)}{(p.GtaOn ? "" : T(", off"))})");
            if (p.Solo > 0) parts.Add(T($"single player ({Files.FormatSize(p.SoloBytes)})") + (p.SoloOn ? "" : T(", off")));
            if (p.Sounds > 0) parts.Add($"{Many(p.Sounds, "sound")} ({Files.FormatSize(p.SoundBytes)}{(p.SoundOn ? "" : T(", off"))})");
            if (p.HasSettings) parts.Add(T("graphics settings"));
            return parts.Count == 0 ? T("Empty") : string.Join(", ", parts);
        }
    }
}
