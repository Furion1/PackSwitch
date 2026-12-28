using System.Text;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>
/// ReShade.ini names the preset that says which effects are on. When that file is not there, ReShade starts with
/// an empty one: every effect is off, and nothing says why (source/runtime.cpp, resolve_preset_path).
/// </summary>
public sealed partial class ImportPlan
{
    string _library = "";
    string? _presetFolder;
    ImportFile? _reshadeIni;
    readonly Dictionary<string, bool> _isPreset = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Name of the preset ReShade.ini asks for, when the pack does not have it.</summary>
    public string? MissingPreset { get; private set; }
    /// <summary>Presets of the pack that can take its place, as paths inside plugins.</summary>
    public List<string> Presets { get; } = [];
    /// <summary>The one that takes its place. Chosen without asking when there is only one.</summary>
    public string? PresetUsed { get; private set; }

    // StartupPresetPath comes first in recent versions of ReShade, older ones only know the other.
    [GeneratedRegex(@"^((Startup)?PresetPath[ \t]*=[ \t]*)([^\r\n]*?)[ \t]*(?=\r?$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex PresetLine();

    /// <summary>Leads ReShade.ini to the preset wherever it is in the pack, or finds out that it is missing.</summary>
    void CheckPreset()
    {
        (_reshadeIni, MissingPreset, PresetUsed) = (null, null, null);
        Presets.Clear();
        if (Found.Find(f => f.Kind == "plugins" && f.Rel.Equals("ReShade.ini", StringComparison.OrdinalIgnoreCase)) is not { } ini) return;
        var asked = PresetLine().Matches(Encoding.Latin1.GetString(File.ReadAllBytes(ini.Source))).OrderByDescending(m => m.Groups[2].Success)
            .Select(m => Asked(m.Groups[3].Value)).Where(a => a.Rel.Length > 0).ToList();
        if (asked.Count == 0) return;

        _reshadeIni = ini;
        var plugins = Found.Where(f => f.Kind == "plugins").ToList();
        string? At(string rel) => plugins.Find(f => f.Rel.Equals(rel, StringComparison.OrdinalIgnoreCase))?.Rel;
        if (asked.All(a => a.Relative && At(a.Rel) is not null)) return;

        var presets = plugins.Where(f => IsPreset(f.Source)).Select(f => f.Rel).Order(StringComparer.OrdinalIgnoreCase).ToList();
        string? Named(string rel) => presets.Where(p => Path.GetFileName(p).Equals(Path.GetFileName(rel), StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null;
        if (asked.Select(a => At(a.Rel)).Concat(asked.Select(a => Named(a.Rel))).FirstOrDefault(p => p is not null) is { } found) { Lead(found); return; }

        var name = Path.GetFileName(asked[0].Rel);
        // The name ReShade gives by itself: a pack without any preset never had one.
        if (presets.Count == 0 && name.Equals("ReShadePreset.ini", StringComparison.OrdinalIgnoreCase)) return;
        MissingPreset = name;
        Presets.AddRange(presets);
        if (presets.Count == 1) UsePreset(presets[0]);
    }

    /// <summary>Starts ReShade with this one of <see cref="Presets"/>.</summary>
    public void UsePreset(string preset)
    {
        if (!Presets.Contains(preset)) return;
        PresetUsed = preset;
        Lead(preset);
    }

    /// <summary>Path inside plugins of a preset written in ReShade.ini. A full path comes from the author's PC and never works on another one.</summary>
    static (string Rel, bool Relative) Asked(string written)
    {
        var path = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(written)).Replace(",,", ",").Trim('"').Replace('/', '\\');
        if (path.Contains('\0') || Path.GetExtension(path).ToLowerInvariant() is not (".ini" or ".txt")) return ("", false);
        if (Path.IsPathRooted(path))
        {
            const string folder = "\\plugins\\";
            var at = path.LastIndexOf(folder, StringComparison.OrdinalIgnoreCase);
            return (at < 0 ? Path.GetFileName(path) : path[(at + folder.Length)..], false);
        }
        const string root = @"C:\plugins";
        var rel = Path.GetRelativePath(root, Path.GetFullPath(path, root));
        return rel.StartsWith("..", StringComparison.Ordinal) ? (Path.GetFileName(path), false) : (rel, true);
    }

    /// <summary>Installs a copy of ReShade.ini that leads to this preset. The rest of the file stays byte for byte.</summary>
    void Lead(string preset)
    {
        if (_reshadeIni is not { } ini) return;
        var line = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(".\\" + preset.Replace(",", ",,")));
        var text = PresetLine().Replace(Encoding.Latin1.GetString(File.ReadAllBytes(ini.Source)), m => m.Groups[3].Length == 0 ? m.Value : m.Groups[1].Value + line);
        if (_presetFolder is null) _temp.Add(_presetFolder = Path.Combine(_library, "_extraction-" + Guid.NewGuid().ToString("N")[..8]));
        Directory.CreateDirectory(_presetFolder);
        var copy = Path.Combine(_presetFolder, "ReShade.ini");
        File.WriteAllBytes(copy, Encoding.Latin1.GetBytes(text));
        Found[Found.FindIndex(f => f.Kind == ini.Kind && f.Rel == ini.Rel)] = ini with { Source = copy };
    }

    /// <summary>A preset lists the effects that are on before its first section. QuantV's own file does too, but it belongs to the add-on.</summary>
    bool IsPreset(string file)
    {
        if (_isPreset.TryGetValue(file, out var known)) return known;
        return _isPreset[file] = Path.GetExtension(file).ToLowerInvariant() is ".ini" or ".txt" && !file.EndsWith(".preset.ini", StringComparison.OrdinalIgnoreCase)
            && new FileInfo(file).Length < 4 << 20
            && File.ReadLines(file, Encoding.Latin1).TakeWhile(l => !l.StartsWith('[')).Any(l => l.StartsWith("Techniques=", StringComparison.Ordinal) && l.Trim().Length > "Techniques=".Length);
    }
}
