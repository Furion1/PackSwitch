using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>Folders of one pack that hold the same files in different versions: only the user knows which one to take.</summary>
/// <param name="Parent">Folder that holds them, empty for the top.</param>
/// <param name="HasBase">The pack also has these files outside of the folders, so they are extras on top of it.</param>
/// <param name="Doubles">Files found in several versions.</param>
/// <param name="Alike">False when the folders share only a few files, such as an ENB next to a ReShade.</param>
public sealed record VersionQuestion(string Parent, List<string> Names, bool HasBase, List<string> Doubles, bool Alike);

/// <summary>Files whose place is not certain, asked together because they sit in the same folder for the same reason.</summary>
/// <param name="Kinds">Places where they can work.</param>
/// <param name="Suggested">One of the places, or empty to leave them out.</param>
public sealed record Doubt(string Folder, List<string> Files, string Why, List<string> Kinds, string Suggested);

/// <summary>Decides where each file of a pack goes, and what has to be asked first.</summary>
public sealed partial class ImportPlan
{
    /// <summary>One file. Depth: how many of its folders only group things and say nothing about its place.</summary>
    sealed class Item(string full, string rel)
    {
        public readonly string Full = full, Rel = rel;
        public readonly string[] Parts = rel.Split('\\');
        public string? Kind, Target, Why;
        public int Depth;
        /// <summary>Index of the folder that names the place, such as "mods". -1 without one.</summary>
        public int At = -1;
        public bool Groups(int n) => n < Depth && n != At;
        /// <summary>Set when the place is not certain: where the file would go for each possible answer.</summary>
        public Dictionary<string, string>? Places;
        public string Suggested = "";
        public string Group = "";
        public string Folder(int depth) => string.Join('\\', Parts[..depth]);
    }

    List<Item> _items = [];
    ContentIndex _index = null!;
    readonly Dictionary<string, (List<string> Names, List<string> Keep, bool OnTop)> _picks = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _answers = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string, string), bool> _same = [];
    readonly Dictionary<string, bool> _original = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _reasons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>To ask before anything else. Null when there is nothing (more) to choose.</summary>
    public VersionQuestion? Versions { get; private set; }
    /// <summary>To ask once the versions are chosen.</summary>
    public List<Doubt> Doubts { get; } = [];
    /// <summary>Why a file of <see cref="Ignored"/> is left out, when there is something to say.</summary>
    public string? WhyIgnored(string rel) => _reasons.GetValueOrDefault(rel);

    /// <summary>Keeps only these folders. None: the pack without them. All: the first version of each file is used.</summary>
    public void Pick(VersionQuestion q, params string[] keep)
    {
        _picks[q.Parent] = (q.Names, [.. keep], q.HasBase && keep.Length == 1);
        Resolve();
    }

    /// <summary>Places the files of a doubt. Empty: leaves them out.</summary>
    public void Answer(IEnumerable<(Doubt Doubt, string Kind)> answers)
    {
        foreach (var (d, kind) in answers.ToList())
            foreach (var f in d.Files) _answers[f] = kind;
        Resolve();
    }

    /// <summary>Bytes of one of the proposed folders.</summary>
    public long SizeOf(VersionQuestion q, string name)
    {
        var under = (q.Parent.Length == 0 ? name : q.Parent + "\\" + name) + "\\";
        return _items.Where(i => i.Rel.StartsWith(under, StringComparison.OrdinalIgnoreCase)).Sum(i => new FileInfo(i.Full).Length);
    }

    void Classify(List<(string Full, string Rel)> files, ContentIndex index)
    {
        _index = index;
        // Loose ReShade/ENB files: their folder is treated as the plugins folder.
        var roots = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> Root(string r) => roots.TryGetValue(r, out var h) ? h : roots[r] = new(StringComparer.OrdinalIgnoreCase);
        // "Shaders" next to "Textures", without the reshade-shaders folder that should hold them.
        var shaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, rel) in files)
        {
            if (IsPluginMarker(rel)) Root(Path.GetDirectoryName(rel) ?? "").Add(Path.GetFileName(rel));
            var parts = rel.Split('\\');
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].ToLowerInvariant() is "enbseries" or "reshade-shaders") Root(string.Join('\\', parts[..i]));
                if (parts[i].Equals("shaders", StringComparison.OrdinalIgnoreCase) && IsShader(rel)) shaders.Add(string.Join('\\', parts[..i]));
            }
        }
        // The outermost folder wins, except when an inner one has the same files: that one is another version of it.
        bool Version(string r) => roots.Any(o => o.Key != r && o.Value.Overlaps(roots[r]));
        var ordered = roots.Keys.Where(Version).OrderByDescending(r => r.Length).Concat(roots.Keys.Where(r => !Version(r)).OrderBy(r => r.Length)).ToList();

        _items = files.OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).Select(f => new Item(f.Full, f.Rel)).ToList();
        foreach (var i in _items)
        {
            (i.Kind, i.Target, i.Depth, i.At) = Locate(i.Full, i.Rel, ordered);
            if (Files.IsProgram(i.Rel)) (i.Kind, i.Target, i.Why) = (null, null, ProgramWhy);
            else if (Path.GetExtension(i.Rel).Equals(".url", StringComparison.OrdinalIgnoreCase)) (i.Kind, i.Target) = (null, null);
            else if (i.Kind == "citizen" && !ContentIndex.IsVisual(i.Target!)) (i.Kind, i.Target, i.Why) = (null, null, T("Files of the game or of FiveM itself are never replaced:"));
            else if (i.Kind == "citizen" && ContentIndex.IsNeverRead(i.Target!)) (i.Kind, i.Target, i.Why) = (null, null, T("FiveM never reads these files, whatever the pack:"));
            else if (IsForbidden(i.Full)) (i.Kind, i.Target, i.Why) = (null, null, ForbiddenWhy);
            else Examine(i, shaders);
        }
        Resolve();
    }

    static string ProgramWhy => T("Programs are never installed:");
    static string ForbiddenWhy => T("FiveM refuses these plugins, and OpenIV.asi even keeps it from starting:");

    /// <summary>asi-five/src/Component.cpp: refused under these names, also when the file was renamed.</summary>
    static bool IsForbidden(string file)
    {
        static bool Listed(string? n) => n?.ToLowerInvariant() is "openiv.asi" or "scripthookvdotnet.asi" or "fspeedometerv.asi";
        return Path.GetExtension(file).Equals(".asi", StringComparison.OrdinalIgnoreCase)
            && (Listed(Path.GetFileName(file)) || Listed(System.Diagnostics.FileVersionInfo.GetVersionInfo(file).OriginalFilename));
    }

    // A subfolder of this name was probably left out on purpose.
    [GeneratedRegex(@"\b(option\w*|disabled?|d[ée]sactiv\w*|off|backup|old|ancien\w*|sauvegarde\w*|unused)\b", RegexOptions.IgnoreCase)] private static partial Regex SetAside();

    static bool IsShader(string rel) => Path.GetExtension(rel).ToLowerInvariant() is ".fx" or ".fxh";

    static bool IsJunk(string rel) => Path.GetFileName(rel).ToLowerInvariant() is "desktop.ini" or "thumbs.db" or ".ds_store" || rel.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase);

    // The visual files modders change most, and where FiveM reads them. Its own list has only a few of them.
    [GeneratedRegex(@"^(w_\w+|timecycle_mods_\w+)\.xml$", RegexOptions.IgnoreCase)] private static partial Regex Timecycle();

    string? CitizenPlace(string name) =>
        name.Equals("visualsettings.dat", StringComparison.OrdinalIgnoreCase) ? @"common\data\visualsettings.dat"
        : Timecycle().IsMatch(name) ? @"common\data\timecycle\" + name
        : _index.PlaceOf(name);

    /// <summary>Finds the files whose place is not certain, and says why others are left out.</summary>
    void Examine(Item i, HashSet<string> shaders)
    {
        var name = i.Parts[^1];
        var ext = Path.GetExtension(name).ToLowerInvariant();
        void Ask(string why, string suggested, params (string Kind, string Target)[] places)
        {
            (i.Why, i.Suggested, i.Group) = (why, suggested, Path.GetDirectoryName(i.Rel) ?? "");
            i.Places = places.ToDictionary(p => p.Kind, p => p.Target);
        }

        // In a subfolder of mods or plugins. The place is already the folder itself, where FiveM looks.
        if (i.Kind is "mods" or "plugins" && i.At >= 0 && i.Depth > i.At + 1 && !(ext == ".rpf" && _sounds.Contains(name)))
        {
            Ask(T("FiveM only reads files placed directly in mods or plugins, not in their subfolders."), SetAside().IsMatch(i.Rel[..^name.Length]) ? "" : i.Kind, (i.Kind, name));
            return;
        }
        if (i.Kind == "mods")
        {
            if (ext is ".asi" or ".dll" or ".addon" or ".addon64") Ask(T("FiveM reads this kind of file from plugins."), "plugins", ("plugins", name), ("mods", i.Target!));
            else if (ext == ".rpf" && _sounds.Contains(name) && Gta.Inspect(i.Full) is RpfKind.Game or RpfKind.Audio)
                Ask(T("This is one of the game's sounds: FiveM does not read it from mods."), "gta", ("mods", i.Target!), ("gta", Gta.SoundPath(name)));
            // Loose, so the author did not say either that it belongs in mods.
            else if (ext == ".rpf" && !i.Parts[..^1].Contains("mods", StringComparer.OrdinalIgnoreCase) && Gta.Inspect(i.Full) == RpfKind.Game)
                Ask(T("Copy of one of the game's own archives. FiveM usually cannot read it."), "", ("mods", i.Target!));
            return;
        }
        if (i.Kind == "plugins" && ext == ".rpf") { Ask(T("FiveM reads this kind of file from mods."), "mods", ("mods", name), ("plugins", i.Target!)); return; }
        if (i.Kind is not null || IsJunk(i.Rel)) return;

        for (var n = 0; n < i.Parts.Length - 1; n++)
            if (i.Parts[n].ToLowerInvariant() is "shaders" or "textures" && shaders.Contains(i.Folder(n)))
            {
                Ask(T("Looks like a part of ReShade, an ENB or a plugin."), "plugins", ("plugins", "reshade-shaders\\" + string.Join('\\', i.Parts[n..])));
                (i.Group, i.Depth) = (i.Folder(n), n);
                return;
            }
        if (IsDocument(i.Rel)) return;

        var game = i.Parts[..^1].Any(Gta.IsFolderName);
        if (IsArchive(name)) i.Why = T("Could not be opened (password or damaged file):");
        else if (ext == ".oiv") i.Why = T("OpenIV packages only change GTA V without FiveM:");
        else if (Gta.IsGameFile(name)) i.Why = T("Files of the game or of FiveM itself are never replaced:");
        else if (ext == ".rpf")
        {
            // Only reached inside a folder called GTA. The game's own layout means the game's own archives.
            if (i.Parts.Length > 1 && Gta.IsFolderName(i.Parts[^2]) && Gta.Inspect(i.Full) != RpfKind.Game) Ask(T("Probably a FiveM mod, but it was in a folder for GTA V."), "mods", ("mods", name));
            else i.Why = T("Files of the game or of FiveM itself are never replaced:");
        }
        else if (CitizenPlace(name) is { } place) Ask(T("FiveM can use this visual file from citizen."), "citizen", ("citizen", place));
        else if (IsShader(name)) Ask(T("Looks like a part of ReShade, an ENB or a plugin."), "plugins", ("plugins", @"reshade-shaders\Shaders\" + name));
        // Its folder stays: two presets may have the same name, and ReShade.ini may name the folder.
        else if (ext == ".ini" && IsPreset(i.Full)) Ask(T("Looks like a part of ReShade, an ENB or a plugin."), "plugins", ("plugins", string.Join('\\', i.Parts[^Math.Min(2, i.Parts.Length)..])));
        else if (ext is ".dll" or ".ini" or ".cfg")
            Ask(T("Looks like a part of ReShade, an ENB or a plugin."), "plugins", Gta.Accepts(name) ? [("plugins", name), ("gta", name)] : [("plugins", name)]);
        else if (!game && ext is ".ytd" or ".ydr" or ".ydd" or ".yft" or ".ybn" or ".ypt" or ".ymap" or ".ytyp" or ".ymt" or ".awc" or ".meta" or ".dat") i.Why = T("Loose game files only work inside an .rpf:");
    }

    /// <summary>Applies what was chosen so far, then looks for what is still to be asked.</summary>
    void Resolve()
    {
        Found.Clear(); Ignored.Clear(); Conflicts.Clear(); Doubts.Clear(); _reasons.Clear();
        (UnchangedCitizen, Cover) = (0, null);
        var active = new List<(Item Item, bool OnTop)>();
        foreach (var i in _items)
        {
            bool dropped = false, top = false;
            for (var n = 0; n < i.Parts.Length - 1 && !dropped; n++)
                if (_picks.TryGetValue(i.Folder(n), out var p) && p.Names.Contains(i.Parts[n], StringComparer.OrdinalIgnoreCase))
                {
                    dropped = !p.Keep.Contains(i.Parts[n], StringComparer.OrdinalIgnoreCase);
                    top |= p.OnTop;
                }
            if (!dropped) active.Add((i, top));
        }

        var seen = new Dictionary<string, (Item Item, bool OnTop)>(StringComparer.OrdinalIgnoreCase);
        var pairs = new List<(Item, Item)>();
        foreach (var (i, top) in active.OrderBy(a => !a.OnTop))
        {
            var (kind, target) = (i.Kind, i.Target);
            if (i.Places is { } places && _answers.TryGetValue(i.Rel, out var answer)) (kind, target) = places.TryGetValue(answer, out var t) ? (answer, t) : (null, null);
            if (kind is null)
            {
                Ignored.Add(i.Rel);
                if (i.Why is not null && i.Places is null) _reasons[i.Rel] = i.Why;
                if (Path.GetExtension(i.Rel).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png"
                    && (Cover is null || new FileInfo(i.Full).Length > new FileInfo(Cover).Length)) Cover = i.Full;
                continue;
            }
            if (kind == "citizen" && Original(target!, i.Full)) { UnchangedCitizen++; continue; }
            target = FiveMCase(kind, target!);
            if (seen.TryGetValue(kind + "\\" + target, out var other))
            {
                if (Same(i.Full, other.Item.Full)) continue;
                if (other.OnTop && !top) continue;
                Conflicts.Add(i.Rel);
                pairs.Add((other.Item, i));
                continue;
            }
            seen[kind + "\\" + target] = (i, top);
            Found.Add(new ImportFile(i.Full, kind, target!));
        }

        AddEnbSettings();
        CheckPreset();
        var alive = active.Select(a => a.Item).ToList();
        Versions = FindVersions(alive, pairs);
        foreach (var g in alive.Where(i => i.Places is not null).GroupBy(i => (i.Group.ToLowerInvariant(), i.Why, i.Suggested, string.Join('|', i.Places!.Keys))))
        {
            var first = g.First();
            Doubts.Add(new Doubt(first.Group, g.Select(i => i.Rel).ToList(), first.Why!, [.. first.Places!.Keys], first.Suggested));
        }
    }

    /// <summary>FiveM looks for ".rpf" and ".asi" in small letters only.</summary>
    static string FiveMCase(string kind, string rel) => (kind, Path.GetExtension(rel).ToLowerInvariant()) is ("mods", ".rpf") or ("plugins", ".asi") ? rel[..^4] + rel[^4..].ToLowerInvariant() : rel;

    static bool IsEnbSetting(string rel) => rel.Equals("enbseries.ini", StringComparison.OrdinalIgnoreCase) || rel.Equals("enblocal.ini", StringComparison.OrdinalIgnoreCase)
        || rel.StartsWith("enbseries\\", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("shaderinput\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>ENB settings of the plugins folder that also go to GTA V.</summary>
    public int EnbCopied { get; private set; }

    /// <summary>
    /// FiveM starts in the GTA V folder (client/launcher/Main.cpp), and an ENB reads its settings from the
    /// folder it starts in. A pack that only has them next to the ENB in plugins gets them in both.
    /// </summary>
    void AddEnbSettings()
    {
        EnbCopied = 0;
        if (Found.Any(f => f.Kind == "gta" && IsEnbSetting(f.Rel))) return;
        var settings = Found.Where(f => f.Kind == "plugins" && IsEnbSetting(f.Rel)).ToList();
        // Without its library there is no ENB in FiveM to read them.
        if (!Found.Any(f => f.Kind == "plugins" && f.Rel.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase))) return;
        Found.AddRange(settings.Select(f => f with { Kind = "gta" }));
        EnbCopied = settings.Count;
    }

    /// <summary>Mods that FiveM skips without a word, see <see cref="Gta.Inspect"/>.</summary>
    public IEnumerable<string> Unreadable => Found.Where(f => f.Kind == "mods" && Gta.IsUnreadable(f.Source)).Select(f => f.Rel);
    /// <summary>Sounds that keep FiveM from joining a server in pure mode.</summary>
    public IEnumerable<string> PureSounds => Found.Where(f => f.Kind == "gta" && Gta.IsSound(f.Rel) && !Gta.IsToleratedSound(Path.GetFileName(f.Rel))).Select(f => Path.GetFileName(f.Rel));

    bool Same(string a, string b) => _same.TryGetValue((a, b), out var s) ? s : _same[(a, b)] = Files.Same(a, b);
    bool Original(string target, string file) => _original.TryGetValue(file, out var o) ? o : _original[file] = _index.IsOriginal(target, file);

    // "Low" and "Ultra", "Option 1" and "Option 2": such neighbours are versions even when their files have other names.
    [GeneratedRegex(@"\b(low|medium|high|ultra|extreme|lite|potato|option|version|variante?|choix|choice|[1248]k)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionName();

    VersionQuestion? FindVersions(List<Item> items, List<(Item, Item)> pairs)
    {
        var asked = new Dictionary<string, (HashSet<string> Names, bool Base, List<string> Doubles)>(StringComparer.OrdinalIgnoreCase);
        (HashSet<string> Names, bool Base, List<string> Doubles) At(string p) => asked.TryGetValue(p, out var q) ? q : asked[p] = (new(StringComparer.OrdinalIgnoreCase), false, []);
        foreach (var (a, b) in pairs)
        {
            var n = 0;
            while (n < a.Parts.Length - 1 && n < b.Parts.Length - 1 && a.Parts[n].Equals(b.Parts[n], StringComparison.OrdinalIgnoreCase)) n++;
            var (aFolder, bFolder) = (a.Groups(n), b.Groups(n));
            // Two folders that both name a place, such as "mods" and "FiveM mods": nothing sensible to ask.
            if ((!aFolder && !bFolder) || _picks.ContainsKey(a.Folder(n))) continue;
            var q = At(a.Folder(n));
            if (aFolder) q.Names.Add(a.Parts[n]);
            if (bFolder) q.Names.Add(b.Parts[n]);
            if (!q.Doubles.Contains(b.Parts[^1], StringComparer.OrdinalIgnoreCase)) q.Doubles.Add(b.Parts[^1]);
            asked[a.Folder(n)] = (q.Names, q.Base || !aFolder || !bFolder, q.Doubles);
        }
        foreach (var level in items.Where(i => i.Kind is not null || i.Places is not null).SelectMany(i => Enumerable.Range(0, i.Depth).Where(i.Groups).Select(n => (Parent: i.Folder(n), Name: i.Parts[n])))
            .Where(x => VersionName().IsMatch(x.Name) && !_picks.ContainsKey(x.Parent)).GroupBy(x => x.Parent, StringComparer.OrdinalIgnoreCase))
        {
            var names = level.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count > 1) At(level.Key).Names.UnionWith(names);
        }
        if (asked.Count == 0) return null;
        var (parent, found) = asked.OrderBy(q => q.Key.Length).First();

        HashSet<string> Targets(string name)
        {
            var under = (parent.Length == 0 ? name : parent + "\\" + name) + "\\";
            return items.Where(i => i.Kind is not null && i.Rel.StartsWith(under, StringComparison.OrdinalIgnoreCase)).Select(i => i.Kind + "\\" + i.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var sets = found.Names.Select(Targets).ToList();
        var alike = found.Base || found.Names.Count(n => VersionName().IsMatch(n)) > 1
            || sets.Any(a => sets.Any(b => a != b && a.Intersect(b, StringComparer.OrdinalIgnoreCase).Count() * 2 >= Math.Min(a.Count, b.Count)));
        return new VersionQuestion(parent, [.. found.Names.Order(StringComparer.OrdinalIgnoreCase)], found.Base, found.Doubles, alike);
    }

    /// <summary>
    /// The author's folder names decide first. Without them, an archive named like one of the game's
    /// sounds goes to GTA V, unless its content shows that it is a FiveM mod.
    /// </summary>
    (string? Kind, string? Rel, int Depth, int At) Locate(string full, string rel, List<string> pluginRoots)
    {
        var parts = rel.Split('\\');
        var loose = parts.Length - 1;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var p = parts[i].ToLowerInvariant();
            if (Gta.IsFolderName(p) && InGta(parts, i, pluginRoots) is { } gta)
            {
                // Folders between "GTA V" and an ENB may be versions of it.
                if (gta.Length > 0) return ("gta", gta, parts.Length - gta.Split('\\').Length is var d && d > i + 1 ? d : i, i);
                return Sound(full, parts[^1]) ? ("gta", Gta.SoundPath(parts[^1]), loose, i) : (null, null, loose, i);
            }
            // FiveM reads these two kinds of files only from the folder itself.
            if (i + 1 < loose && (p, Path.GetExtension(rel).ToLowerInvariant()) is ("mods", ".rpf") or ("plugins", ".asi")) return (p, parts[^1], loose, i);
            if (p is "mods" or "plugins" or "citizen") return (p, string.Join('\\', parts[(i + 1)..]), i, i);
            if (PlatformDir().IsMatch(p) || (p == "common" && parts[i + 1].Equals("data", StringComparison.OrdinalIgnoreCase)))
                return ("citizen", string.Join('\\', parts[i..]), i, i);
        }
        if (Path.GetExtension(rel).Equals(".rpf", StringComparison.OrdinalIgnoreCase))
            return Sound(full, parts[^1]) ? ("gta", Gta.SoundPath(parts[^1]), loose, -1) : ("mods", parts[^1], loose, -1);
        foreach (var root in pluginRoots)
        {
            if (root.Length > 0 && !rel.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            var sub = root.Length == 0 ? rel : rel[(root.Length + 1)..];
            return !sub.Contains('\\') && IsDocument(sub) ? (null, null, loose, -1) : ("plugins", sub, root.Length == 0 ? 0 : root.Split('\\').Length, -1);
        }
        return (null, null, loose, -1);
    }

    bool Sound(string file, string name) => _sounds.Contains(name) && Gta.Inspect(file) is not (RpfKind.Mod or RpfKind.Bare);
}
