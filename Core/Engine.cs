using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

public sealed record PackInfo(string Name, bool IsActive, int Mods, long ModsBytes, int Plugins, long PluginsBytes,
    int Citizen, long CitizenBytes, bool HasSettings, DateTime? LastUsed)
{
    /// <summary>Files for the GTA V folder, without the sounds.</summary>
    public int Gta { get; init; }
    public long GtaBytes { get; init; }
    public bool GtaOn { get; init; }
    public int Sounds { get; init; }
    public long SoundBytes { get; init; }
    public bool SoundOn { get; init; }
    /// <summary>Mods for GTA V without FiveM.</summary>
    public int Solo { get; init; }
    public long SoloBytes { get; init; }
    public bool SoloOn { get; init; }
    public bool HasReShade { get; init; }
    public bool HasEnb { get; init; }
    /// <summary>Listed before the others.</summary>
    public bool Favorite { get; init; }
}

/// <summary>Folders the user switched off by renaming them, such as modsa and pluginsa.</summary>
public sealed record DisabledSetup(string Suffix, string? Mods, string? Plugins, long Bytes)
{
    public string Label => string.Join(" + ", new[] { Mods, Plugins }.Where(p => p is not null).Select(Path.GetFileName));
}

/// <summary>
/// Library layout: one folder per pack holding mods, plugins, citizen and settings.
/// mods and plugins are moved in and out of FiveM. citizen always keeps a master copy here,
/// because a FiveM update can overwrite the installed one.
/// </summary>
public sealed partial class Engine
{
    sealed class State
    {
        public string? Active { get; set; }
        /// <summary>Modded citizen files left in place because no original was available.</summary>
        public Dictionary<string, string> Leftovers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public GtaState? Gta { get; set; }
    }
    sealed class Meta
    {
        public DateTime? LastUsed { get; set; }
        public bool NoSound { get; set; }
        public bool NoGta { get; set; }
        /// <summary>Not set by versions before 1.3, which treated these files like the rest of the GTA V part.</summary>
        public bool? Solo { get; set; }
        [JsonIgnore] public bool SoloOn => Solo ?? !NoGta;
        /// <summary>Last game whose problems the user has read.</summary>
        public DateTime? Seen { get; set; }
        /// <summary>Last change of what this pack installs. Earlier games say nothing about it.</summary>
        public DateTime? Changed { get; set; }
        public bool Favorite { get; set; }
    }

    static readonly string[] Movable = ["mods", "plugins"];
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string FiveM { get; }
    public string Library { get; }
    readonly string? _settings;
    readonly Func<bool> _running;
    readonly object _gate = new();
    public bool RecoveredAtStart { get; }

    public Engine(string fivemApp, string library, string? settingsFile, Func<bool>? isRunning = null, string? gta = null, Func<bool>? isGtaRunning = null)
    {
        FiveM = Path.GetFullPath(fivemApp);
        Library = Path.GetFullPath(library);
        _settings = settingsFile;
        _running = isRunning ?? (() => IsFiveMRunning(FiveM));
        _gtaRunning = isGtaRunning ?? IsGtaRunning;
        Gta = gta;
        if (!IsFiveM(FiveM))
            throw new PackException(T("This is not a valid FiveM.app folder."));
        if (!string.Equals(Path.GetPathRoot(FiveM), Path.GetPathRoot(Library), StringComparison.OrdinalIgnoreCase))
            throw new PackException(T("The pack library must be on the same drive as FiveM."));
        if ((Library + "\\").StartsWith(FiveM + "\\", StringComparison.OrdinalIgnoreCase))
            throw new PackException(T("The pack library must not be inside the FiveM folder."));
        Directory.CreateDirectory(Library);
        RecoveredAtStart = Transaction.Recover(Library);
        foreach (var d in Directory.GetDirectories(Library, "_extraction-*").Concat(Directory.GetDirectories(Library, "_preparation-*")))
            Files.TryDeleteDirectory(d);
    }

    public static bool IsFiveM(string folder) => File.Exists(Path.Combine(folder, "content_index.xml")) && Directory.Exists(Path.Combine(folder, "citizen"));

    /// <summary>The FiveM.app folder, when the user chose it or the FiveM folder around it.</summary>
    public static string? FindFiveM(string chosen) => new[] { chosen, Path.Combine(chosen, "FiveM.app") }.FirstOrDefault(IsFiveM);

    // ---- paths and state

    string StateFile => Path.Combine(Library, "_etat.json");
    /// <summary>Same content, for the day the first file is damaged.</summary>
    string StateCopy => Path.Combine(Library, "_etat.copie.json");
    string PackDir(string pack) => Path.Combine(Library, pack);
    string Live(string kind) => Path.Combine(FiveM, kind);
    string LiveCitizen(string rel) => Path.Combine(FiveM, "citizen", rel);
    string Original(string rel) => Path.Combine(Library, "_Originaux", "citizen", rel);
    string SavedSettings(string pack) => Path.Combine(PackDir(pack), "settings", "gta5_settings.xml");
    string ContentDir(string pack, string kind) =>
        Movable.Contains(kind) && pack == LoadState().Active ? Live(kind) : Path.Combine(PackDir(pack), kind);

    State LoadState()
    {
        if (!File.Exists(StateFile)) return new State();
        foreach (var file in new[] { StateFile, StateCopy }.Where(File.Exists))
            try
            {
                if (JsonSerializer.Deserialize<State>(File.ReadAllText(file)) is not { Leftovers: not null } s) continue;
                s.Leftovers = new Dictionary<string, string>(s.Leftovers, StringComparer.OrdinalIgnoreCase);
                return s;
            }
            catch (JsonException) { }
        throw new PackException(T($"The file that remembers the installed pack is damaged. Delete it, then name the current pack again:\n{StateFile}"));
    }

    public string? Active => LoadState().Active;
    public bool IsRunning => _running();
    public ContentIndex LoadIndex() => ContentIndex.Load(FiveM);

    void EnsureClosed()
    {
        if (_running()) throw new PackException(T("FiveM is running. Close it, then try again."));
    }

    void EnsurePack(string name)
    {
        if (!ListNames().Contains(name)) throw new PackException(T($"Pack not found: {name}"));
    }

    public string CheckNewName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 60) throw new PackException(T("The name is empty or too long (60 characters max)."));
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new PackException(T("These characters are not allowed in a name: \\ / : * ? \" < > |"));
        if (name[0] is '_' or '.' || name[^1] == '.' || Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase))
            throw new PackException(T("This name cannot be used."));
        if (Files.Exists(PackDir(name))) throw new PackException(T($"A pack named “{name}” already exists."));
        return name;
    }

    IEnumerable<string> ListNames() => Directory.GetDirectories(Library).Select(d => Path.GetFileName(d)!)
        .Where(n => n[0] is not ('_' or '.'))
        .Where(n => n == Active || File.Exists(Path.Combine(PackDir(n), "pack.json"))
            || new[] { "mods", "plugins", "citizen", "gta" }.Any(k => Directory.Exists(Path.Combine(PackDir(n), k))));

    public List<PackInfo> ListPacks()
    {
        lock (_gate)
        {
            var active = Active;
            return ListNames().Select(n =>
            {
                var m = Files.Measure(ContentDir(n, "mods"));
                var p = Files.Measure(ContentDir(n, "plugins"));
                var c = Files.Measure(ContentDir(n, "citizen"));
                var root = Path.Combine(PackDir(n), "gta");
                var gta = Files.All(root).ToLookup(f => Path.GetRelativePath(root, f) is var r && Core.Gta.IsSound(r) ? "sound" : Core.Gta.IsSolo(r) ? "solo" : "gta", f => new FileInfo(f).Length);
                var meta = LoadMeta(n);
                return new PackInfo(n, n == active, m.Count, m.Bytes, p.Count, p.Bytes, c.Count, c.Bytes, File.Exists(SavedSettings(n)), meta.LastUsed)
                {
                    Sounds = gta["sound"].Count(), SoundBytes = gta["sound"].Sum(), SoundOn = !meta.NoSound,
                    Solo = gta["solo"].Count(), SoloBytes = gta["solo"].Sum(), SoloOn = meta.SoloOn,
                    Gta = gta["gta"].Count(), GtaBytes = gta["gta"].Sum(), GtaOn = !meta.NoGta,
                    HasReShade = ReShade.IsIn(ContentDir(n, "plugins")), HasEnb = Core.Gta.HasEnb(ContentDir(n, "plugins")) || Core.Gta.HasEnb(root), Favorite = meta.Favorite,
                };
            }).OrderByDescending(p => p.IsActive).ThenByDescending(p => p.Favorite).ThenByDescending(p => p.LastUsed).ThenBy(p => p.Name).ToList();
        }
    }

    Meta LoadMeta(string pack)
    {
        var f = Path.Combine(PackDir(pack), "pack.json");
        try { return File.Exists(f) ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(f)) ?? new Meta() : new Meta(); }
        catch (JsonException) { return new Meta(); }
    }

    void SaveMeta(Transaction tx, string pack, Meta meta) => tx.WriteText(Path.Combine(PackDir(pack), "pack.json"), JsonSerializer.Serialize(meta, Json));
    void SaveState(Transaction tx, State state)
    {
        foreach (var file in new[] { StateFile, StateCopy }) tx.WriteText(file, JsonSerializer.Serialize(state, Json));
    }

    // ---- citizen

    /// <summary>Installed citizen files that differ from FiveM's own list.</summary>
    public List<string> CustomCitizen(ContentIndex index)
    {
        var root = Live("citizen");
        return Files.All(root).Select(f => (Full: f, Rel: Path.GetRelativePath(root, f)))
            .Where(f => ContentIndex.IsVisual(f.Rel) && !index.IsOriginal(f.Rel, f.Full))
            .Select(f => f.Rel).ToList();
    }

    /// <summary>A modded file an earlier pack had to leave in place. Not when the user changed it since.</summary>
    bool IsLeftover(State s, string rel) => s.Leftovers.TryGetValue(rel, out var h) && h == Files.Sha256(LiveCitizen(rel));

    bool HasUnsaved(State s, ContentIndex index) =>
        Movable.Any(k => Files.HasFiles(Live(k)))
        || CustomCitizen(index).Any(r => !IsLeftover(s, r));

    /// <summary>True when FiveM holds mods that belong to no pack.</summary>
    public bool HasUnsavedSetup()
    {
        lock (_gate) { var s = LoadState(); return s.Active is null && HasUnsaved(s, LoadIndex()); }
    }

    void InstallCitizenFile(Transaction tx, ContentIndex index, string master, string rel)
    {
        var live = LiveCitizen(rel);
        if (File.Exists(live))
        {
            if (index.IsOriginal(rel, live))
            {
                if (File.Exists(Original(rel))) tx.Discard(Original(rel));
                tx.Move(live, Original(rel));
            }
            else tx.Discard(live);
        }
        tx.Copy(master, live);
    }

    /// <summary>Citizen files of the active pack that a FiveM update replaced or removed.</summary>
    List<string> Overwritten(string active, ContentIndex index)
    {
        var root = Path.Combine(PackDir(active), "citizen");
        return Files.All(root).Select(f => Path.GetRelativePath(root, f))
            .Where(r => ContentIndex.IsVisual(r) && (!File.Exists(LiveCitizen(r)) || index.IsOriginal(r, LiveCitizen(r)))).ToList();
    }

    public int OverwrittenCount()
    {
        lock (_gate) return Active is { } a ? Overwritten(a, LoadIndex()).Count : 0;
    }

    public void Reapply()
    {
        lock (_gate)
        {
            EnsureClosed();
            if (Active is not { } active) return;
            var index = LoadIndex();
            using var tx = new Transaction(Library);
            foreach (var rel in Overwritten(active, index))
                InstallCitizenFile(tx, index, Path.Combine(PackDir(active), "citizen", rel), rel);
            tx.Commit();
        }
    }

    // ---- switching

    /// <summary>Stores the active pack, then installs another one, or none. Returns warnings.</summary>
    public List<string> Activate(string? name)
    {
        lock (_gate)
        {
            EnsureClosed();
            if (name is not null) EnsurePack(name);
            var state = LoadState();
            var warnings = new List<string>();
            if (state.Active == name && name is not null) return warnings;
            var index = LoadIndex();
            if (state.Active is null && HasUnsaved(state, index)) throw new UnsavedSetupException();
            if (state.Active is null && name is null) return warnings;

            using var tx = new Transaction(Library);
            if (state.Active is { } old)
            {
                Store(tx, index, state, warnings);
                RemoveGta(tx, state, old, warnings);
            }
            if (name is not null)
            {
                Install(tx, index, name);
                InstallGta(tx, state, name, LoadMeta(name), warnings);
            }
            foreach (var k in Movable) if (!Directory.Exists(Live(k))) tx.MakeDirectory(Live(k));
            state.Active = name;
            if (name is not null)
            {
                foreach (var r in state.Leftovers.Keys.Where(r => File.Exists(Path.Combine(PackDir(name), "citizen", r))).ToList())
                {
                    warnings.RemoveAll(w => w == LeftoverWarning(r));
                    state.Leftovers.Remove(r);
                }
                var meta = LoadMeta(name);
                meta.LastUsed = DateTime.Now;
                SaveMeta(tx, name, meta);
            }
            SaveState(tx, state);
            tx.Commit();
            return warnings;
        }
    }

    static string LeftoverWarning(string rel) => T($"citizen\\{rel}: no original available, the modded version stays in place.");

    void Store(Transaction tx, ContentIndex index, State state, List<string> warnings)
    {
        var pack = state.Active!;
        foreach (var kind in Movable)
        {
            if (!Files.HasFiles(Live(kind))) continue;
            var target = Path.Combine(PackDir(pack), kind);
            if (Files.HasFiles(target))
                throw new PackException(T($"“{pack}” is active, but its storage folder already contains files: {target}. Move them, then try again."));
            if (Directory.Exists(target)) tx.Discard(target);
            tx.Move(Live(kind), target);
        }

        foreach (var rel in CustomCitizen(index))
        {
            var live = LiveCitizen(rel);
            var master = Path.Combine(PackDir(pack), "citizen", rel);
            // A leftover from an earlier pack does not belong to this one.
            var foreign = !File.Exists(master) && IsLeftover(state, rel);
            if (!foreign)
            {
                if (File.Exists(master) && !Files.Same(live, master)) tx.Discard(master);
                if (!File.Exists(master)) tx.Copy(live, master);
            }
            var original = Original(rel);
            if (File.Exists(original) && index.IsOriginal(rel, original))
            {
                tx.Discard(live);
                tx.Move(original, live);
                state.Leftovers.Remove(rel);
            }
            else if (index.Contains(rel))
            {
                // FiveM needs this file: a modded one is better than none.
                state.Leftovers[rel] = Files.Sha256(live);
                warnings.Add(LeftoverWarning(rel));
            }
            else tx.Discard(live);
        }

        if (_settings is not null && File.Exists(_settings))
        {
            if (File.Exists(SavedSettings(pack))) tx.Discard(SavedSettings(pack));
            tx.Copy(_settings, SavedSettings(pack));
        }
    }

    void Install(Transaction tx, ContentIndex index, string pack)
    {
        foreach (var kind in Movable)
        {
            var source = Path.Combine(PackDir(pack), kind);
            if (!Files.HasFiles(source)) continue;
            if (Directory.Exists(Live(kind))) tx.Discard(Live(kind));
            tx.Move(source, Live(kind));
        }
        var root = Path.Combine(PackDir(pack), "citizen");
        foreach (var f in Files.All(root).ToList())
            if (Path.GetRelativePath(root, f) is var rel && ContentIndex.IsVisual(rel)) InstallCitizenFile(tx, index, f, rel);
        if (_settings is not null && File.Exists(SavedSettings(pack)))
        {
            if (File.Exists(_settings))
            {
                // Settings can sit on another drive, where a move into the library is not possible.
                var folder = Path.GetDirectoryName(_settings)!;
                if (!string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(Library), StringComparison.OrdinalIgnoreCase)) tx.UseArea(folder, Path.Combine(folder, "PackSwitch-tmp"));
                tx.Discard(_settings);
            }
            tx.Copy(SavedSettings(pack), _settings);
        }
    }

    /// <summary>Names what is installed now. Nothing leaves FiveM.</summary>
    public void SaveCurrentAs(string name)
    {
        lock (_gate)
        {
            EnsureClosed();
            name = CheckNewName(name);
            var state = LoadState();
            if (state.Active is not null) throw new PackException(T($"The current setup is already the pack “{state.Active}”."));
            var index = LoadIndex();
            using var tx = new Transaction(Library);
            tx.MakeDirectory(PackDir(name));
            foreach (var rel in CustomCitizen(index))
                if (!IsLeftover(state, rel)) tx.Copy(LiveCitizen(rel), Path.Combine(PackDir(name), "citizen", rel));
            if (_settings is not null && File.Exists(_settings)) tx.Copy(_settings, SavedSettings(name));
            tx.WriteText(Path.Combine(PackDir(name), "pack.json"), JsonSerializer.Serialize(new Meta { LastUsed = DateTime.Now }, Json));
            state.Active = name;
            SaveState(tx, state);
            tx.Commit();
        }
    }

    // ---- folders switched off by hand

    public List<DisabledSetup> FindDisabled()
    {
        var found = new Dictionary<string, (string? Mods, string? Plugins)>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Directory.GetDirectories(FiveM))
        {
            var m = Regex.Match(Path.GetFileName(d), "^(mods|plugins)(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success || !Files.HasFiles(d)) continue;
            found.TryGetValue(m.Groups[2].Value, out var e);
            found[m.Groups[2].Value] = m.Groups[1].Value.Equals("mods", StringComparison.OrdinalIgnoreCase) ? (d, e.Plugins) : (e.Mods, d);
        }
        return found.Select(f => new DisabledSetup(f.Key, f.Value.Mods, f.Value.Plugins,
            new[] { f.Value.Mods, f.Value.Plugins }.Where(p => p is not null).Sum(p => Files.Measure(p!).Bytes))).ToList();
    }

    public void AdoptDisabled(DisabledSetup setup, string name)
    {
        lock (_gate)
        {
            EnsureClosed();
            name = CheckNewName(name);
            using var tx = new Transaction(Library);
            tx.MakeDirectory(PackDir(name));
            if (setup.Mods is not null) tx.Move(setup.Mods, Path.Combine(PackDir(name), "mods"));
            if (setup.Plugins is not null) tx.Move(setup.Plugins, Path.Combine(PackDir(name), "plugins"));
            tx.WriteText(Path.Combine(PackDir(name), "pack.json"), JsonSerializer.Serialize(new Meta(), Json));
            tx.Commit();
        }
    }

    // ---- library management

    void EnsureSpace(long bytes) => EnsureSpace(Library, bytes);

    /// <summary>Always left free on a drive.</summary>
    internal const long Spare = 1L << 30;

    internal static void EnsureSpace(string folder, long bytes)
    {
        var free = Files.Free(folder);
        if (free < bytes + Spare)
            throw new PackException(T($"Not enough space on {Path.GetPathRoot(folder)}: {Files.FormatSize(bytes)} + 1 GB spare is needed, {Files.FormatSize(free)} is left."));
    }

    /// <summary>Fills a hidden folder, then renames it, so a half-copied pack never shows up.</summary>
    void Build(string name, Action<string> fill, Meta meta)
    {
        var staging = Path.Combine(Library, "_preparation-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(staging);
        try
        {
            fill(staging);
            File.WriteAllText(Path.Combine(staging, "pack.json"), JsonSerializer.Serialize(meta, Json));
            Directory.Move(staging, PackDir(name));
        }
        catch { if (Directory.Exists(staging)) Files.DeleteDirectory(staging); throw; }
    }

    static void CopyInto(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, true);
    }

    /// <summary>Everything that makes up a pack: path inside the pack, and where the file is right now.</summary>
    Dictionary<string, string> FilesOf(string name, bool settings)
    {
        var jobs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in new[] { "mods", "plugins", "citizen", "gta" })
        {
            var dir = ContentDir(name, kind);
            foreach (var f in Files.All(dir)) jobs[Path.Combine(kind, Path.GetRelativePath(dir, f))] = f;
        }
        if (settings && File.Exists(SavedSettings(name))) jobs["settings\\gta5_settings.xml"] = SavedSettings(name);
        if (CoverOf(name) is { } cover) jobs["cover.jpg"] = cover;
        if (name == Active)
        {
            var state = LoadState();
            foreach (var r in CustomCitizen(LoadIndex())) if (!IsLeftover(state, r)) jobs["citizen\\" + r] = LiveCitizen(r);
            if (settings && _settings is not null && File.Exists(_settings)) jobs["settings\\gta5_settings.xml"] = _settings;
            // ENB settings tuned since the pack was installed.
            if (state.Gta is { } g)
                foreach (var unit in g.Units.Where(u => !Core.Gta.IsSound(u)))
                {
                    var live = Path.Combine(g.Root, unit);
                    foreach (var f in File.Exists(live) ? [live] : Files.All(live)) jobs[Path.Combine("gta", Path.GetRelativePath(g.Root, f))] = f;
                }
        }
        return jobs;
    }

    public void Duplicate(string name, string newName, IProgress<double>? progress = null)
    {
        lock (_gate)
        {
            EnsurePack(name);
            newName = CheckNewName(newName);
            var jobs = FilesOf(name, true);
            var source = LoadMeta(name);
            var total = jobs.Values.Sum(f => new FileInfo(f).Length);
            EnsureSpace(total);
            Build(newName, staging =>
            {
                long done = 0;
                foreach (var (rel, src) in jobs)
                {
                    CopyInto(src, Path.Combine(staging, rel));
                    done += new FileInfo(src).Length;
                    progress?.Report(total == 0 ? 1 : done / (double)total);
                }
            }, new Meta { NoSound = source.NoSound, NoGta = source.NoGta, Solo = source.SoloOn });
        }
    }

    public void Import(ImportPlan plan, string name, IProgress<double>? progress = null, bool sound = true, bool gta = true, bool solo = false)
    {
        lock (_gate)
        {
            if (plan.Found.Count == 0) throw new PackException(T("No pack files found."));
            name = CheckNewName(name);
            var total = plan.Bytes;
            EnsureSpace(total);
            Build(name, staging =>
            {
                long done = 0;
                // ENB settings can go to two places.
                var uses = plan.Found.GroupBy(f => f.Source).ToDictionary(g => g.Key, g => g.Count());
                foreach (var f in plan.Found)
                {
                    var size = new FileInfo(f.Source).Length;
                    var dst = Path.Combine(staging, f.Kind, f.Rel);
                    if (--uses[f.Source] == 0 && plan.Owns(f.Source))
                    {
                        // Just extracted next to the library: moving it avoids a second copy.
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Move(f.Source, dst);
                    }
                    else CopyInto(f.Source, dst);
                    done += size;
                    progress?.Report(total == 0 ? 1 : done / (double)total);
                }
            }, new Meta { NoSound = !sound, NoGta = !gta, Solo = solo });
        }
    }

    /// <summary>
    /// What a pack takes from an import, and the settings it has afterwards. The user's choice is about the new
    /// files: sounds or single-player mods the pack already has are never turned off, nor its sounds turned on.
    /// </summary>
    /// <param name="sound">Whether the new sounds are wanted. Null when nobody was asked.</param>
    /// <param name="solo">The same for single-player mods, which are only wanted when the user ticks them.</param>
    List<ImportFile> Taken(ImportPlan plan, string pack, Meta meta, bool? sound, bool? solo, List<string> warnings)
    {
        var dir = Path.Combine(PackDir(pack), "gta");
        var own = Files.All(dir).Select(f => Path.GetRelativePath(dir, f)).ToList();
        var files = plan.Found.ToList();
        void Part(Func<string, bool> which, bool? choice, bool on, Action<bool> turn, Action? stayOff)
        {
            if (choice is not { } wanted || !files.Any(f => f.Kind == "gta" && which(f.Rel))) return;
            if (!own.Any(which)) turn(wanted);
            else if (on && !wanted) files.RemoveAll(f => f.Kind == "gta" && which(f.Rel));
            else if (!on && wanted) { if (stayOff is null) turn(true); else stayOff(); }
        }
        Part(Core.Gta.IsSound, sound, !meta.NoSound, x => meta.NoSound = !x, () => warnings.Add(T("The sounds of this pack are turned off, so the new ones are too.")));
        Part(Core.Gta.IsSolo, solo, meta.SoloOn, x => meta.Solo = x, null);
        return files;
    }

    /// <summary>Files of the pack that adding this content would replace, compared with what is installed right now.</summary>
    public List<string> Replaced(ImportPlan plan, string pack, bool? sound = null, bool? solo = null)
    {
        lock (_gate)
        {
            var now = FilesOf(pack, false);
            return Taken(plan, pack, LoadMeta(pack), sound, solo, []).Select(f => (f.Source, Key: f.Kind + "\\" + f.Rel))
                .Where(f => now.TryGetValue(f.Key, out var d) && !Files.Same(d, f.Source)).Select(f => f.Key).ToList();
        }
    }

    /// <summary>With keep, files the pack already has stay as they are. Returns warnings.</summary>
    public List<string> AddTo(ImportPlan plan, string pack, bool keep = false, bool? sound = null, bool? solo = null)
    {
        lock (_gate)
        {
            EnsurePack(pack);
            var warnings = new List<string>();
            var meta = LoadMeta(pack);
            var before = (meta.NoSound, meta.SoloOn);
            var files = Taken(plan, pack, meta, sound, solo, warnings);
            if (files.Count == 0) throw new PackException(T("No pack files found."));
            var active = pack == Active;
            if (active) EnsureClosed();
            EnsureSpace(plan.Bytes);
            var index = LoadIndex();
            var state = LoadState();
            var gta = active && (files.Any(f => f.Kind == "gta") || before != (meta.NoSound, meta.SoloOn));
            // Seen before anything moves: some of these files are only in FiveM or GTA V so far.
            var had = keep ? FilesOf(pack, false).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
            using var tx = new Transaction(Library);
            if (gta) RemoveGta(tx, state, pack, warnings);
            foreach (var f in files.Where(f => !had.Contains(f.Kind + "\\" + f.Rel)))
            {
                var dst = Path.Combine(ContentDir(pack, f.Kind), f.Rel);
                if (!File.Exists(dst) || !Files.Same(dst, f.Source))
                {
                    if (File.Exists(dst)) tx.Discard(dst);
                    tx.Copy(f.Source, dst);
                }
                if (active && f.Kind == "citizen" && !(File.Exists(LiveCitizen(f.Rel)) && Files.Same(LiveCitizen(f.Rel), dst))) InstallCitizenFile(tx, index, dst, f.Rel);
            }
            if (gta)
            {
                InstallGta(tx, state, pack, meta, warnings);
                SaveState(tx, state);
            }
            meta.Changed = DateTime.Now;
            SaveMeta(tx, pack, meta);
            tx.Commit();
            return warnings;
        }
    }

    public void Rename(string name, string newName)
    {
        lock (_gate)
        {
            EnsurePack(name);
            newName = CheckNewName(newName);
            var state = LoadState();
            using var tx = new Transaction(Library);
            tx.Move(PackDir(name), PackDir(newName));
            if (state.Active == name)
            {
                state.Active = newName;
                SaveState(tx, state);
            }
            tx.Commit();
        }
    }

    /// <summary>Folder of the library that receives deleted packs.</summary>
    public const string TrashName = "_Trash";

    /// <summary>Moves the pack to the trash folder in the library. Nothing is erased.</summary>
    public void Remove(string name)
    {
        lock (_gate)
        {
            EnsurePack(name);
            if (name == Active) throw new PackException(T("This pack is active. Switch to another one before deleting it."));
            using var tx = new Transaction(Library);
            tx.Move(PackDir(name), Path.Combine(Library, TrashName, $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}"));
            tx.Commit();
        }
    }

    public void SetFavorite(string name, bool on)
    {
        lock (_gate)
        {
            EnsurePack(name);
            var meta = LoadMeta(name);
            meta.Favorite = on;
            using var tx = new Transaction(Library);
            SaveMeta(tx, name, meta);
            tx.Commit();
        }
    }

    public string FolderOf(string name) => PackDir(name);

    // ---- cover image, kept in the library even while the pack is active

    public string? CoverOf(string name)
    {
        var f = Path.Combine(PackDir(name), "cover.jpg");
        return File.Exists(f) ? f : null;
    }

    /// <summary>Sets the cover from JPEG data, or removes it when null.</summary>
    public void SetCover(string name, byte[]? jpeg)
    {
        lock (_gate)
        {
            EnsurePack(name);
            var cover = Path.Combine(PackDir(name), "cover.jpg");
            if (jpeg is null) { if (File.Exists(cover)) Files.DeleteFile(cover); return; }
            var temp = cover + ".tmp";
            File.WriteAllBytes(temp, jpeg);
            File.Move(temp, cover, true);
        }
    }

    public long FreeBytes => Files.Free(Library);

    /// <summary>FiveM.exe sits next to FiveM.app.</summary>
    public string? Launcher
    {
        get { var f = Path.Combine(Path.GetDirectoryName(FiveM)!, "FiveM.exe"); return File.Exists(f) ? f : null; }
    }

    // ---- running check

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref uint size);

    static string? ProcessPath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024); uint size = 1024;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public static bool IsFiveMRunning(string fivemApp)
    {
        var home = Path.GetDirectoryName(fivemApp) + "\\";
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (!p.ProcessName.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase)) continue;
                var path = ProcessPath(p.Id);
                if (path is null || path.StartsWith(home, StringComparison.OrdinalIgnoreCase)) return true;
            }
        return false;
    }
}
