using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PackSwitch.Core;

// What FiveM's real logs say about a pack, read-only.
if (args is ["health", var withLogs])
{
    foreach (var l in Directory.GetFiles(Path.Combine(withLogs, "logs"), "CitizenFX_log_*.log").Order()) Console.WriteLine($"{Path.GetFileName(l)} -> {FiveMLog.Started(l)?.ToLocalTime()}");
    var sw0 = Stopwatch.StartNew(); var read = FiveMLog.Read(withLogs, DateTime.MinValue, true); Console.WriteLine($"{read.State}, {read.Played}, loaded: {string.Join(", ", read.Loaded)} ({sw0.ElapsedMilliseconds} ms)");
    foreach (var x in read.Issues) Console.WriteLine($"- {x.File}: {x.Why}");
    return 0;
}
// Installs one pack on a copy, to prepare a test of the real uninstaller.
if (args is ["activate", var fivemCopy, var libraryCopy, var gtaCopy, var packName])
{
    if (!fivemCopy.Contains("scratchpad")) throw new Exception("copies only");
    new Engine(fivemCopy, libraryCopy, null, () => false, gtaCopy, () => false).Activate(packName);
    return 0;
}
if (args is ["scan", var real])
{
    var ix = ContentIndex.Load(real);
    var lib = Path.Combine(Path.GetTempPath(), "x");
    var root = Path.Combine(real, "citizen");
    var all = Files.All(root).Select(f => (f, r: Path.GetRelativePath(root, f))).Where(x => ContentIndex.IsVisual(x.r)).ToList();
    var custom = all.Where(x => !ix.IsOriginal(x.r, x.f)).ToList();
    Console.WriteLine($"visual files: {all.Count}, custom: {custom.Count}, running: {Engine.IsFiveMRunning(real)}");
    foreach (var c in custom) Console.WriteLine("  " + c.r);
    return 0;
}

// Shows how a real pack would be sorted, without installing anything.
if (args is ["plan", var fivem, var gtaDir, var pack])
{
    using var p = ImportPlan.Create([pack], ContentIndex.Load(fivem), Path.GetTempPath(), gtaDir);
    foreach (var g in p.Found.GroupBy(f => f.Kind == "gta" && Gta.IsSound(f.Rel) ? "sound" : f.Kind)) Console.WriteLine($"{g.Key}: {g.Count()}  e.g. {string.Join(" | ", g.Select(f => f.Rel).OrderBy(r => r.Length).Take(6))}");
    if (p.Versions is { } v) Console.WriteLine($"asks version in '{v.Parent}': {string.Join(" / ", v.Names)}");
    Console.WriteLine($"unreadable: {string.Join(", ", p.Unreadable)}; refused by pure servers: {string.Join(", ", p.PureSounds)}; ENB copied: {p.EnbCopied}");
    foreach (var d in p.Doubts) Console.WriteLine($"asks {d.Folder} ({d.Files.Count}): {d.Why} -> {d.Suggested}");
    Console.WriteLine($"ignored: {p.Ignored.Count} {string.Join(" | ", p.Ignored.Take(5))}; conflicts: {p.Conflicts.Count}; open sounds: {p.OpenSounds.Count()}; detected GTA: {Gta.Find(fivem)}");
    return 0;
}

// Shares a real pack, then reads the file back as another PC would.
if (args is ["share", var app, var library, var shared, var target])
{
    var w = Stopwatch.StartNew();
    new Engine(app, library, null, () => false).Share(shared, target);
    Console.WriteLine($"shared in {w.Elapsed.TotalSeconds:0.0} s, {Files.FormatSize(new FileInfo(target).Length)}"); w.Restart();
    using var p = ImportPlan.Create([target], ContentIndex.Load(app), library);
    Console.WriteLine($"read back in {w.Elapsed.TotalSeconds:0.0} s: {p.SuggestedName}, mods {p.Count("mods")}, plugins {p.Count("plugins")}, ignored {p.Ignored.Count}");
    var root = Path.Combine(library, shared); var user = Environment.UserName; int same = 0; var changed = new List<string>(); var named = new List<string>();
    foreach (var f in p.Found)
    {
        if (Files.Same(f.Source, Path.Combine(root, f.Kind, f.Rel))) same++; else changed.Add(f.Rel);
        if (new FileInfo(f.Source).Length < 8 << 20 && Encoding.Latin1.GetString(File.ReadAllBytes(f.Source)).Contains(user, StringComparison.OrdinalIgnoreCase)) named.Add(f.Rel);
    }
    var missing = new[] { "mods", "plugins" }.SelectMany(k => Files.All(Path.Combine(root, k)).Select(f => Path.GetRelativePath(root, f))).Except(p.Found.Select(f => f.Kind + "\\" + f.Rel), StringComparer.OrdinalIgnoreCase).ToList();
    Console.WriteLine($"identical {same}; cleaned: {string.Join(" | ", changed)}; left out: {string.Join(" | ", missing.Take(8))} ({missing.Count}); still naming the user: {string.Join(" | ", named)}");
    return 0;
}

// Compares with a real FiveM folder, read only.
if (args is ["reshade", var installed, var dlls])
{
    var ini = Path.Combine(installed, "CitizenFX.ini");
    Console.WriteLine($"line on this PC is the one we would write: {ReShade.IsAccepted(ini)}; real ReShade with it: {ReShade.Of(dlls, ini)}; without it: {ReShade.Of(dlls, ini + ".none")}");
    return 0;
}

var tests = new (string, Action)[]
{
    ("switch back and forth restores both setups", T.RoundTrip),
    ("unsaved setup blocks a switch", T.Unsaved),
    ("clean FiveM after deactivating", T.Deactivate),
    ("edits made while active are kept", T.EditsKept),
    ("FiveM update: detected, reapplied, new originals kept", T.UpdateReapply),
    ("no original: modded file stays, warning, not re-captured", T.Leftover),
    ("running FiveM blocks everything", T.Running),
    ("locked file rolls back", T.Locked),
    ("failure at every step rolls back", () => T.Faults(false)),
    ("crash at every step recovers at next start", () => T.Faults(true)),
    ("crash during recovery recovers too", T.DoubleCrash),
    ("import recognises messy layouts", T.ImportLayouts),
    ("import zip / 7z, zip slip refused", T.Archives),
    ("import: archives inside archives", T.Nested),
    ("import: several versions, one is chosen", T.VersionsAsked),
    ("import: unclear files are asked, others explained", T.DoubtsAsked),
    ("import: a clear pack asks nothing", T.NothingAsked),
    ("import: the rules of FiveM's own source", T.FiveMRules),
    ("import: ReShade finds its preset, or the user is told", T.PresetFound),
    ("add to active and stored pack", T.AddTo),
    ("duplicate, rename, remove", T.Manage),
    ("modsa + pluginsa adopted as one pack", T.Disabled),
    ("bad names refused", T.Names),
    ("settings follow the pack", T.Settings),
    ("cover stays with its pack", T.Covers),
    ("GTA: no ENB before, clean afterwards", T.GtaClean),
    ("GTA: own ENB set aside, two packs with different ENBs", T.GtaSwap),
    ("GTA: sound off, per pack, live and stored", T.GtaSound),
    ("GTA: ENB settings tuned in game are kept", T.GtaTuned),
    ("GTA: sound replaced by a game update stays", T.GtaUpdate),
    ("GTA: failure at every step rolls back", () => T.GtaFaults(false)),
    ("GTA: crash at every step recovers", () => T.GtaFaults(true)),
    ("GTA: running, missing, not writable", T.GtaBlocked),
    ("GTA: add to active pack, keep mine, duplicate, rename", T.GtaAdd),
    ("GTA: import tells mods, sounds and ENB apart", T.GtaImport),
    ("GTA: on another drive", T.GtaOtherDrive),
    ("GTA: backups made under the app's former name come back", T.GtaFormerName),
    ("share: same pack on another PC, active or stored", T.ShareRoundTrip),
    ("share: nothing personal leaves", T.SharePrivate),
    ("share: hostile or broken files", T.ShareHostile),
    ("health: what FiveM's log says", T.HealthLog),
    ("health: servers and sounds", T.HealthServers),
    ("report: nothing personal, errors kept", T.ReportText),
    ("single-player mods: off unless asked", T.SoloMods),
    ("uninstall: FiveM and GTA back, packs kept", T.LeaveApp),
    ("ReShade: same rules as FiveM", T.ReShadeRules),
    ("ReShade: line added, rest of the file kept", T.ReShadeLine),
    ("review: read-only folders do not block the app", T.ReadOnlyFolders),
    ("review: damaged files are explained or replaced", T.Damaged),
    ("review: adding asks before replacing what was tuned", T.AddTuned),
    ("review: adding leaves the pack's own choices alone", T.AddParts),
    ("review: settings on another drive follow the pack", T.SettingsOtherDrive),
    ("review: changed leftovers belong to the user", T.ChangedLeftover),
    ("favorites come first, parts are recognised", T.Favorites),
    ("review: bad archives, programs, volumes, full drive", T.BadArchives),
    ("languages: plurals, order of names, dates", T.Languages),
};
var failed = 0;
Parallel.ForEach(tests, t =>
{
    var sw = Stopwatch.StartNew();
    try { t.Item2(); lock (tests) Console.WriteLine($"ok    {t.Item1} ({sw.ElapsedMilliseconds} ms)"); }
    catch (Exception e) { Interlocked.Increment(ref failed); lock (tests) Console.WriteLine($"FAIL  {t.Item1}\n{e}"); }
});
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed;

sealed class Box : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "packfivem-tests", Guid.NewGuid().ToString("N")[..10]);
    public string F => Path.Combine(Root, "FiveM", "FiveM.app");
    public string L => Path.Combine(Root, "Packs");
    public string S => Path.Combine(Root, "gta5_settings.xml");
    public bool Running, GtaRunning;
    string? _g;
    public string G => _g ??= Path.Combine(Root, "GTA V");
    /// <summary>A small GTA V, with or without an ENB installed by hand.</summary>
    public Box Game(bool enb = false, string? at = null)
    {
        _g = at;
        foreach (var f in new[] { "GTA5.exe", "d3dcompiler_46.dll", "common.rpf", "update/update.rpf", "mods/perso.ytd", "x64/audio/sfx/RESIDENT.rpf", "x64/audio/sfx/WEAPONS_PLAYER.rpf" }) W(Path.Combine(G, f), "base " + f);
        if (enb) foreach (var f in new[] { "d3d11.dll", "enblocal.ini", "enbseries/old.fx", "enbseries/enbbloom.fx", "dxgi.dll" }) W(Path.Combine(G, f), "own " + f);
        return this;
    }
    public string RG(string rel) => File.ReadAllText(Path.Combine(G, rel));
    public bool HasG(string rel) => File.Exists(Path.Combine(G, rel));
    /// <summary>What GTA V sees, without this app's own folder.</summary>
    public SortedDictionary<string, string> SnapG()
    {
        var d = new SortedDictionary<string, string>();
        foreach (var f in Files.All(G)) { var r = Path.GetRelativePath(G, f); if (!r.StartsWith("_PackSwitch")) d[r] = File.ReadAllText(f); }
        return d;
    }
    public Engine Packs()
    {
        var e = E();
        using (var p = Plan(e, Src("ga", ("FIVEM/mods/a.rpf", "mod a"), ("GTA5/d3d11.dll", "enb a"), ("GTA5/enbseries.ini", "ini a"), ("GTA5/enbseries/enbbloom.fx", "bloom a"), ("GTA5/shaderinput/p.txt", "s a"),
            ("GTA5/mods/update/update.rpf", "upd a"), ("PACK SON/RESIDENT.rpf", "son a")))) e.Import(p, "A", solo: true);
        using (var p = Plan(e, Src("gb", ("mods/b.rpf", "mod b"), ("GTA V/d3d11.dll", "enb b"), ("GTA V/enbseries/enblens.fx", "lens b"), ("x64/audio/sfx/WEAPONS_PLAYER.rpf", "son b")))) e.Import(p, "B");
        using (var p = Plan(e, Src("gc", ("mods/c.rpf", "mod c")))) e.Import(p, "C");
        return e;
    }
    readonly Dictionary<string, string> _base = new()
    {
        ["citizen/common/data/gameconfig.xml"] = "base gameconfig",
        ["citizen/common/data/visualsettings.dat"] = "base visual",
        ["citizen/platform/x.rpf"] = "base x",
        ["citizen/scripting/lua/a.lua"] = "code",
    };
    public Box()
    {
        foreach (var (k, v) in _base) W(Path.Combine(F, k), v);
        W(Path.Combine(F, "citizen/scripting/old_natives.lua"), "unlisted FiveM leftover");
        Index();
        W(S, "settings A");
    }
    public void Update(string rel, string text) { _base[rel] = text; W(Path.Combine(F, rel), text); Index(); }
    void Index()
    {
        var sb = new StringBuilder("<Caches>\n<Cache ID=\"fivereborn\" Version=\"1\"><![CDATA[<CacheInfo>");
        foreach (var (k, v) in _base)
            sb.Append($"<ContentFile Name=\"{k}\" Size=\"{Encoding.UTF8.GetByteCount(v)}\" SHA1Hash=\"0\" SHA256Hash=\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(v)))}\"></ContentFile>");
        W(Path.Combine(F, "content_index.xml"), sb.Append("</CacheInfo>]]></Cache></Caches>").ToString());
    }
    public static void W(string p, string t) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, t); }
    public string R(string rel) => File.ReadAllText(Path.Combine(F, rel));
    public bool Has(string rel) => File.Exists(Path.Combine(F, rel));
    public Engine E() => new(F, L, S, () => Running, File.Exists(Path.Combine(G, "GTA5.exe")) ? G : null, () => GtaRunning);
    public void SetupA()
    {
        W(Path.Combine(F, "mods/a.rpf"), "mod a"); W(Path.Combine(F, "mods/shared.rpf"), "shared from a");
        W(Path.Combine(F, "plugins/dxgi.dll"), "reshade a"); W(Path.Combine(F, "plugins/reshade-shaders/s.fx"), "fx a");
    }
    public string Src(string name, params (string, string)[] files)
    {
        foreach (var (r, t) in files) W(Path.Combine(Root, "src", name, r), t);
        return Path.Combine(Root, "src", name);
    }
    public ImportPlan Plan(Engine e, params string[] p) => ImportPlan.Create(p, e.LoadIndex(), e.Library, e.Gta);
    /// <summary>A is active with citizen edits installed from a pack, B is stored.</summary>
    public Engine Two()
    {
        SetupA();
        var e = E();
        e.SaveCurrentAs("A");
        using (var p = Plan(e, Src("ca", ("citizen/common/data/visualsettings.dat", "visual a"), ("citizen/common/data/timecycle/w.xml", "tc a")))) e.AddTo(p, "A");
        using (var p = Plan(e, Src("cb", ("mods/b.rpf", "mod b"), ("mods/shared.rpf", "shared from b"), ("plugins/enbseries.ini", "enb b"),
            ("citizen/common/data/visualsettings.dat", "visual b"), ("citizen/platform/x.rpf", "x b"), ("citizen/platform/new.rpf", "new b")))) e.Import(p, "B");
        return e;
    }
    public SortedDictionary<string, string> Snap(bool live = false)
    {
        var d = new SortedDictionary<string, string>();
        var root = live ? F : Root;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var r = Path.GetRelativePath(root, f);
            if (r.Contains("_journal") || r.Contains("_tmp") || r.Contains(@"_PackSwitch\tmp") || r.EndsWith("READ ME.txt") || r.StartsWith("src")) continue;
            d[r] = File.ReadAllText(f);
        }
        return d;
    }
    public void Dispose() { try { Files.DeleteDirectory(Root); } catch { } }
}

static class T
{
    static void Eq<X>(X want, X got, string what = "") { if (!EqualityComparer<X>.Default.Equals(want, got)) throw new Exception($"{what}: want <{want}> got <{got}>"); }
    static void True(bool b, string what) { if (!b) throw new Exception(what); }
    static void SameSnap(SortedDictionary<string, string> a, SortedDictionary<string, string> b, string what)
    {
        var diff = a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k)).Select(k => $"{k}: <{a.GetValueOrDefault(k)}> -> <{b.GetValueOrDefault(k)}>").ToList();
        if (diff.Count > 0) throw new Exception(what + "\n" + string.Join("\n", diff));
    }
    static X Throws<X>(Action a) where X : Exception { try { a(); } catch (X e) { return e; } throw new Exception("expected " + typeof(X).Name); }

    public static void RoundTrip()
    {
        using var b = new Box(); var e = b.Two();
        var a1 = b.Snap(true);
        Eq(0, e.Activate("B").Count);
        Eq("mod b", b.R("mods/b.rpf")); Eq("shared from b", b.R("mods/shared.rpf")); True(!b.Has("mods/a.rpf"), "a left behind");
        Eq("x b", b.R("citizen/platform/x.rpf")); Eq("visual b", b.R("citizen/common/data/visualsettings.dat"));
        True(!b.Has("plugins/dxgi.dll") && !b.Has("citizen/common/data/timecycle/w.xml"), "a files left");
        var b1 = b.Snap(true);
        for (var i = 0; i < 3; i++) { e.Activate("A"); SameSnap(a1, b.Snap(true), "A"); e.Activate("B"); SameSnap(b1, b.Snap(true), "B"); }
        True(!Directory.Exists(Path.Combine(b.L, "_tmp")), "tmp left");
    }
    public static void Unsaved()
    {
        using var b = new Box(); b.SetupA(); var e = b.E();
        using (var p = b.Plan(e, b.Src("x", ("mods/b.rpf", "b")))) e.Import(p, "B");
        True(e.HasUnsavedSetup(), "unsaved"); var s = b.Snap();
        Throws<UnsavedSetupException>(() => e.Activate("B")); SameSnap(s, b.Snap(), "changed");
        e.SaveCurrentAs("Mien"); e.Activate("B"); True(File.Exists(Path.Combine(b.L, "Mien/mods/a.rpf")), "stored");
    }
    public static void Deactivate()
    {
        using var b = new Box(); var clean = b.Snap(true); var e = b.Two();
        e.Activate(null); SameSnap(clean, b.Snap(true), "not clean"); True(!e.HasUnsavedSetup(), "dirty");
        e.Activate("B"); e.Activate(null); SameSnap(clean, b.Snap(true), "not clean 2");
    }
    public static void EditsKept()
    {
        using var b = new Box(); var e = b.Two();
        Box.W(Path.Combine(b.F, "mods/added.rpf"), "by hand"); Box.W(Path.Combine(b.F, "citizen/common/data/visualsettings.dat"), "visual a tuned");
        Box.W(Path.Combine(b.F, "citizen/common/data/handmade.xml"), "hand");
        var s = b.Snap(true); e.Activate("B"); True(!b.Has("citizen/common/data/handmade.xml"), "leak"); e.Activate("A"); SameSnap(s, b.Snap(true), "edits lost");
    }
    public static void UpdateReapply()
    {
        using var b = new Box(); var e = b.Two();
        b.Update("citizen/common/data/visualsettings.dat", "base visual v2");
        Eq(1, e.OverwrittenCount(), "count"); e.Reapply(); Eq(0, e.OverwrittenCount()); Eq("visual a", b.R("citizen/common/data/visualsettings.dat"));
        e.Activate(null); Eq("base visual v2", b.R("citizen/common/data/visualsettings.dat"));
        e.Activate("A"); b.Update("citizen/common/data/visualsettings.dat", "base visual v3");
        e.Activate("B"); e.Activate("A"); Eq("visual a", b.R("citizen/common/data/visualsettings.dat"), "master lost");
        e.Activate(null); Eq("base visual v3", b.R("citizen/common/data/visualsettings.dat"));
    }
    public static void Leftover()
    {
        using var b = new Box(); b.SetupA(); Box.W(Path.Combine(b.F, "citizen/platform/x.rpf"), "x premodded");
        var e = b.E(); e.SaveCurrentAs("A");
        using (var p = b.Plan(e, b.Src("x", ("mods/b.rpf", "b")))) e.Import(p, "B");
        Eq(1, e.Activate("B").Count, "warnings"); Eq("x premodded", b.R("citizen/platform/x.rpf"));
        e.Activate("A"); Eq("x premodded", b.R("citizen/platform/x.rpf")); e.Activate("B");
        True(!File.Exists(Path.Combine(b.L, "B/citizen/platform/x.rpf")), "captured by B");
        e.Activate(null); True(!e.HasUnsavedSetup(), "leftover counted as unsaved"); e.Activate("A"); Eq("x premodded", b.R("citizen/platform/x.rpf"));
        b.Update("citizen/platform/x.rpf", "base x v2"); e.Reapply(); e.Activate(null); Eq("base x v2", b.R("citizen/platform/x.rpf"));
    }
    public static void Running()
    {
        using var b = new Box(); var e = b.Two(); var s = b.Snap(); b.Running = true;
        Throws<PackException>(() => e.Activate("B")); Throws<PackException>(() => e.Reapply());
        using var p = b.Plan(e, b.Src("x", ("mods/z.rpf", "z"))); Throws<PackException>(() => e.AddTo(p, "A"));
        SameSnap(s, b.Snap(), "changed");
    }
    public static void Locked()
    {
        using var b = new Box(); var e = b.Two(); var s = b.Snap();
        using (File.Open(Path.Combine(b.L, "B/plugins/enbseries.ini"), FileMode.Open, FileAccess.Read, FileShare.None))
            Throws<IOException>(() => e.Activate("B"));
        SameSnap(s, b.Snap(), "not rolled back"); e.Activate("B"); Eq("mod b", b.R("mods/b.rpf"));
    }
    static int Crash(int at, bool crash, Action run)
    {
        var n = 0;
        Transaction.Hook.Value = _ => { if (n++ == at) { if (crash) throw new Transaction.SimulatedCrash(); throw new IOException("injected"); } };
        try { run(); } catch (IOException) when (!crash) { } catch (Transaction.SimulatedCrash) when (crash) { } finally { Transaction.Hook.Value = null; }
        return n;
    }
    public static void Faults(bool crash)
    {
        var step = 0;
        for (; ; step++)
        {
            using var b = new Box(); var e = b.Two(); var s = b.Snap();
            var n = Crash(step, crash, () => e.Activate("B"));
            if (n <= step) break;
            // Hook only fires on forward steps here unless rollback itself was hit.
            e = b.E(); SameSnap(s, b.Snap(), $"step {step}");
            e.Activate("B"); Eq("x b", b.R("citizen/platform/x.rpf")); e.Activate("A"); Eq("mod a", b.R("mods/a.rpf"));
        }
        True(step > 15, $"only {step} steps covered");
    }
    public static void DoubleCrash()
    {
        var tried = 0;
        int total; using (var b = new Box()) { var e = b.Two(); total = Crash(int.MaxValue, true, () => e.Activate("B")); }
        for (var first = 3; first < total; first += 2)
            for (var second = 0; second < first; second += 2)
            {
                using var b = new Box(); var e = b.Two(); var s = b.Snap();
                Crash(first, true, () => e.Activate("B"));
                Crash(second, true, () => b.E());
                b.E(); SameSnap(s, b.Snap(), $"crash {first}/{second}"); tried++;
            }
        True(tried > 30, "too few");
    }
    static string Kinds(ImportPlan p) => string.Join(" ", p.Found.Select(f => f.Kind + ":" + f.Rel.Replace('\\', '/')).Order(StringComparer.Ordinal));
    public static void ImportLayouts()
    {
        using var b = new Box(); var e = b.E();
        string K(string n, params (string, string)[] f) { using var p = b.Plan(e, b.Src(n, f)); return Kinds(p); }
        Eq("mods:r.rpf plugins:dxgi.dll", K("nested", ("My Pack/FiveM.app/MODS/r.rpf", "1"), ("My Pack/FiveM.app/plugins/dxgi.dll", "2"), ("My Pack/readme.txt", "3")));
        Eq("mods:r.rpf", K("loose", ("roads/r.rpf", "1"), ("preview.png", "2")));
        Eq("plugins:ReShade.ini plugins:dxgi.dll plugins:reshade-shaders/t/lut.png", K("reshade", ("ReShade.ini", "1"), ("dxgi.dll", "2"), ("reshade-shaders/t/lut.png", "3"), ("read.txt", "4")));
        Eq("citizen:common/data/tc.xml citizen:platform-3258/y.rpf", K("bare", ("common/data/tc.xml", "1"), ("platform-3258/y.rpf", "2")));
        Eq("mods:m.rpf", K("mods", ("m.rpf", "1")), "folder named mods");
        Eq("gta:d3d11.dll", K("gta", ("GTA V/update/update.rpf", "1"), ("Grand Theft Auto V/d3d11.dll", "2")));
        using var full = b.Plan(e, b.Src("full", ("citizen/common/data/gameconfig.xml", "base gameconfig"), ("citizen/platform/x.rpf", "x mod"), ("citizen/scripting/lua/a.lua", "evil or old code")));
        Eq("citizen:platform/x.rpf", Kinds(full)); Eq(1, full.UnchangedCitizen); Eq(1, full.Ignored.Count);
        using var c = b.Plan(e, b.Src("opt", ("Option 1/mods/r.rpf", "one"), ("Option 2/mods/r.rpf", "two"))); Eq(1, c.Conflicts.Count);
        using var x = b.Plan(e, b.Src("exe", ("plugins/a.asi", "1"))); Eq(1, x.Executables.Count());
        using var none = b.Plan(e, b.Src("none", ("a.txt", "1"))); Throws<PackException>(() => e.Import(none, "None"));
    }
    public static void Archives()
    {
        using var b = new Box(); var e = b.E(); var src = b.Src("z", ("Pack/mods/r.rpf", "rr"), ("Pack/plugins/dxgi.dll", "dd"));
        var zip = Path.Combine(b.Root, "src", "Mon Pack.zip"); ZipFile.CreateFromDirectory(src, zip);
        using (var p = b.Plan(e, zip)) { Eq("mods:r.rpf plugins:dxgi.dll", Kinds(p)); Eq("Mon Pack", p.SuggestedName); e.Import(p, "Zip"); }
        var sz = Path.Combine(b.Root, "src", "p.7z");
        using (var pr = Process.Start(new ProcessStartInfo(@"C:\Program Files\7-Zip\7z.exe", ["a", "-bso0", "-bsp0", sz, src + "\\*"]) { UseShellExecute = false })!) pr.WaitForExit();
        using (var p = b.Plan(e, sz)) Eq("mods:r.rpf plugins:dxgi.dll", Kinds(p));
        var bad = Path.Combine(b.Root, "src", "bad.zip");
        using (var a = ZipFile.Open(bad, ZipArchiveMode.Create)) using (var w = new StreamWriter(a.CreateEntry("../../evil.rpf").Open())) w.Write("x");
        Throws<PackException>(() => b.Plan(e, bad)); True(!File.Exists(Path.Combine(b.Root, "evil.rpf")), "escaped");
        File.WriteAllText(Path.Combine(b.Root, "src", "broken.7z"), "nope"); Throws<PackException>(() => b.Plan(e, Path.Combine(b.Root, "src", "broken.7z")));
        Eq(0, Directory.GetDirectories(b.L, "_extraction-*").Length, "extraction left");
    }
    static string Asked(ImportPlan p) => string.Join(" ", p.Doubts.Select(d => $"{string.Join(",", d.Files.Select(f => f.Replace('\\', '/')))}:{string.Join("|", d.Kinds)}={d.Suggested}").Order(StringComparer.Ordinal));
    static void Zip(string to, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var z = ZipFile.Open(to, ZipArchiveMode.Create);
        foreach (var (n, d) in files) { using var w = z.CreateEntry(n).Open(); w.Write(d); }
    }
    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    static byte[] Zipped(params (string, byte[])[] files)
    {
        var t = Path.Combine(Path.GetTempPath(), "packfivem-tests", Guid.NewGuid() + ".zip");
        Zip(t, files); var d = File.ReadAllBytes(t); File.Delete(t); return d;
    }
    public static void Nested()
    {
        using var b = new Box().Game(); var e = b.E(); var src = Path.Combine(b.Root, "src");
        var zip = Path.Combine(src, "Pack.zip");
        Zip(zip, ("mods/NVE.zip", Zipped(("NVE/nve.rpf", B("n")), ("NVE/readme.txt", B("r")))), ("Extra/ReShade.zip", Zipped(("dxgi.dll", B("d")), ("reshade-shaders/s.fx", B("s")))),
            ("mods.zip", Zipped(("mods/a.rpf", B("a")))), ("plugins.zip", Zipped(("b.asi", B("b")))), ("GTA V.zip", Zipped(("d3d11.dll", B("e")))),
            ("Deep/one.zip", Zipped(("two.zip", Zipped(("three.rpf", B("3")))))), ("broken.7z", B("nope")));
        using (var p = b.Plan(e, zip))
        {
            Eq("gta:d3d11.dll mods:a.rpf mods:nve.rpf mods:three.rpf plugins:b.asi plugins:dxgi.dll plugins:reshade-shaders/s.fx", Kinds(p));
            Eq("Pack", p.SuggestedName); Eq("", Asked(p)); True(p.Versions is null, "version asked");
            True(p.WhyIgnored("broken.7z")!.StartsWith("Could not be opened"), "why"); e.Import(p, "Nested");
        }
        Eq("3", File.ReadAllText(Path.Combine(b.L, "Nested/mods/three.rpf"))); Eq(0, Directory.GetDirectories(b.L, "_extraction-*").Length, "extraction left");
        // The user's own archives stay where they are.
        Zip(Path.Combine(src, "dir", "x.zip"), ("x.rpf", B("x"))); using (var p = b.Plan(e, Path.Combine(src, "dir"))) Eq("mods:x.rpf", Kinds(p)); True(File.Exists(Path.Combine(src, "dir", "x.zip")), "deleted the user's archive");
        // An escape attempt one level down is refused, the rest is kept.
        Zip(Path.Combine(src, "evil.zip"), ("in.zip", Zipped(("../../../evil.rpf", B("x")))), ("ok.rpf", B("k")));
        using (var p = b.Plan(e, Path.Combine(src, "evil.zip"))) Eq("mods:ok.rpf", Kinds(p)); True(!Files.All(b.Root).Any(f => f.EndsWith("evil.rpf")), "escaped");
        // Two archives dropped together.
        Zip(Path.Combine(src, "Low.zip"), ("mods/r.rpf", B("low"))); Zip(Path.Combine(src, "High.zip"), ("mods/r.rpf", B("high")));
        using (var p = b.Plan(e, Path.Combine(src, "Low.zip"), Path.Combine(src, "High.zip"))) Eq("High,Low", string.Join(",", p.Versions!.Names));
        // A shared pack inside another archive.
        using (var p = b.Plan(e, zip)) { } b.SetupA(); e = b.E(); e.SaveCurrentAs("S"); var sent = Path.Combine(src, "S.zip"); e.Share("S", sent);
        Zip(Path.Combine(src, "wrap.zip"), ("S.zip", File.ReadAllBytes(sent))); using (var p = b.Plan(e, Path.Combine(src, "wrap.zip"))) Eq("S", p.SuggestedName);
    }
    public static void VersionsAsked()
    {
        using var b = new Box().Game(); var e = b.E();
        using (var p = b.Plan(e, b.Src("a", ("Low/mods/r.rpf", "low"), ("Low/mods/l.rpf", "l"), ("Ultra/mods/r.rpf", "ultra"), ("Ultra/mods/u.rpf", "u"), ("mods/base.rpf", "b"))))
        {
            var q = p.Versions!; Eq("Low,Ultra", string.Join(",", q.Names)); True(!q.HasBase && q.Alike, "kind"); Eq("r.rpf", q.Doubles.Single()); Eq("a", q.Parent); Eq(6L, p.SizeOf(q, "Ultra"));
            p.Pick(q, "Ultra"); True(p.Versions is null, "asked twice"); Eq("mods:base.rpf mods:r.rpf mods:u.rpf", Kinds(p)); Eq(0, p.Conflicts.Count);
            Eq("ultra", File.ReadAllText(p.Found.Single(f => f.Rel == "r.rpf").Source));
            p.Pick(q, [.. q.Names]); Eq("mods:base.rpf mods:l.rpf mods:r.rpf mods:u.rpf", Kinds(p)); Eq(1, p.Conflicts.Count); True(p.Versions is null, "asked again");
        }
        // Extras on top of the pack: they replace its files.
        foreach (var (keep, want) in new[] { ("Sang", "sang"), ("", "base") })
            using (var p = b.Plan(e, b.Src("o", ("mods/r.rpf", "base"), ("mods/z.rpf", "z"), ("Sang/mods/r.rpf", "sang"))))
            {
                var q = p.Versions!; True(q.HasBase, "base"); Eq("Sang", q.Names.Single()); p.Pick(q, keep.Length > 0 ? [keep] : []);
                Eq(want, File.ReadAllText(p.Found.Single(f => f.Rel == "r.rpf").Source)); Eq("mods:r.rpf mods:z.rpf", Kinds(p)); Eq(0, p.Conflicts.Count); True(p.Versions is null, "again");
            }
        // Same thing with loose files, an ENB in GTA V and one question after the other.
        using (var p = b.Plan(e, b.Src("l", ("ENB Low/enbseries.ini", "1"), ("ENB High/enbseries.ini", "2"), ("ENB High/enbseries/a.fx", "x")))) { p.Pick(p.Versions!, "ENB High"); Eq("plugins:enbseries.ini plugins:enbseries/a.fx", Kinds(p)); }
        using (var p = b.Plan(e, b.Src("i", ("enbseries.ini", "1"), ("dxgi.dll", "d"), ("Ultra/enbseries.ini", "2")))) { Eq("Ultra", p.Versions!.Names.Single()); p.Pick(p.Versions!, "Ultra"); Eq("2", File.ReadAllText(p.Found.Single(f => f.Rel == "enbseries.ini").Source)); Eq(2, p.Found.Count); }
        using (var p = b.Plan(e, b.Src("g", ("GTA V/Jour/d3d11.dll", "1"), ("GTA V/Nuit/d3d11.dll", "2"), ("Routes/Low/r.rpf", "1"), ("Routes/High/r.rpf", "2"))))
        {
            var n = 0; while (p.Versions is { } q) { p.Pick(q, q.Names[^1]); True(++n < 5, "endless"); }
            Eq(2, n); Eq("gta:d3d11.dll mods:r.rpf", Kinds(p)); Eq("2", File.ReadAllText(p.Found.Single(f => f.Kind == "gta").Source));
        }
        // Different file names, told apart by the folder names only. Folders with other names are not versions.
        using (var p = b.Plan(e, b.Src("n", ("Option 1/mods/r1.rpf", "1"), ("Option 2/mods/r2.rpf", "2")))) Eq("Option 1,Option 2", string.Join(",", p.Versions!.Names));
        using (var p = b.Plan(e, b.Src("m", ("Routes/r.rpf", "1"), ("Sang/s.rpf", "2")))) True(p.Versions is null, "not versions");
        // An ENB and a ReShade share one file: asked, but installing everything is the likely answer.
        using (var p = b.Plan(e, b.Src("d", ("ENB/dxgi.dll", "1"), ("ENB/enblocal.ini", "1"), ("ENB/enbseries/a.fx", "1"), ("RS/dxgi.dll", "2"), ("RS/ReShade.ini", "2"), ("RS/reshade-shaders/b.fx", "2")))) True(!p.Versions!.Alike, "alike");
    }
    public static void DoubtsAsked()
    {
        using var b = new Box().Game(); var e = b.E();
        var d = b.Src("d", ("mods/a.rpf", "a"), ("mods/x.asi", "x"), ("plugins/m.rpf", "m"), ("GTA V/route.rpf", "r"), ("GTA V/update/update.rpf", "u"), ("GTA V/GTA5.exe", "bad"), ("Divers/visualsettings.dat", "v"), ("Divers/w_clear.xml", "w"),
            ("Divers/tool.dll", "t"), ("Divers/preset.ini", "p"), ("Divers/tex.ytd", "y"), ("Divers/pack.oiv", "o"), ("Divers/setup.exe", "s"), ("Divers/lisez.txt", "l"), ("Divers/desktop.ini", "j"), ("FX/Shaders/a.fx", "f"), ("FX/Textures/lut.png", "g"));
        Rpf(Path.Combine(d, "mods", "WEAPONS_PLAYER.rpf"), 0x0FEFFFFF, "secret"); Rpf(Path.Combine(d, "Divers", "x64e.rpf"), 0x0FEFFFFF, "secret"); Rpf(Path.Combine(d, "mods", "SCRIPT.rpf"), 0x4E45504F, "", "content.xml", "voice.awc");
        using var p = b.Plan(e, d); string S(string x) => "d/" + x;
        Eq(string.Join(" ", new[] { S("Divers/preset.ini") + "," + S("Divers/tool.dll") + ":plugins|gta=plugins", S("Divers/visualsettings.dat") + "," + S("Divers/w_clear.xml") + ":citizen=citizen", S("Divers/x64e.rpf") + ":mods=",
            S("FX/Shaders/a.fx") + "," + S("FX/Textures/lut.png") + ":plugins=plugins", S("GTA V/route.rpf") + ":mods=mods", S("mods/WEAPONS_PLAYER.rpf") + ":mods|gta=gta", S("mods/x.asi") + ":plugins|mods=plugins", S("plugins/m.rpf") + ":mods|plugins=mods" }.Order(StringComparer.Ordinal)), Asked(p));
        foreach (var (f, why) in new[] { ("GTA V/update/update.rpf", "Files of the game"), ("GTA V/GTA5.exe", "Programs"), ("Divers/tex.ytd", "Loose"), ("Divers/pack.oiv", "OpenIV"), ("Divers/setup.exe", "Programs") })
            True(p.WhyIgnored(S(f).Replace('/', '\\'))?.StartsWith(why) == true, f);
        Eq(null, p.WhyIgnored("d\\Divers\\lisez.txt"));
        p.Answer(p.Doubts.Select(x => (x, x.Suggested)));
        Eq("citizen:common/data/timecycle/w_clear.xml citizen:common/data/visualsettings.dat gta:x64/audio/sfx/WEAPONS_PLAYER.rpf mods:SCRIPT.rpf mods:a.rpf mods:m.rpf mods:route.rpf plugins:preset.ini plugins:reshade-shaders/Shaders/a.fx plugins:reshade-shaders/Textures/lut.png plugins:tool.dll plugins:x.asi", Kinds(p));
        p.Answer(p.Doubts.Select(x => (x, x.Kinds.Contains("gta") ? "gta" : "")));
        Eq("gta:preset.ini gta:tool.dll gta:x64/audio/sfx/WEAPONS_PLAYER.rpf mods:SCRIPT.rpf mods:a.rpf", Kinds(p));
        // An answer that was not offered never places a file, and the pack works once imported.
        p.Answer(p.Doubts.Select(x => (x, "citizen\\..\\.."))); Eq("mods:SCRIPT.rpf mods:a.rpf", Kinds(p));
        p.Answer(p.Doubts.Select(x => (x, x.Suggested))); e.Import(p, "D"); e.Activate("D");
        Eq("v", b.R("citizen/common/data/visualsettings.dat")); Eq("x", b.R("plugins/x.asi")); True(!b.Has("mods/x.asi"), "wrong place"); e.Activate(null); Eq("base visual", b.R("citizen/common/data/visualsettings.dat")[..11]);
    }
    public static void FiveMRules()
    {
        using var b = new Box().Game(true); var own = b.SnapG(); var e = b.E();
        // citizen: a foreign cache list makes FiveM delete content_index.xml, others are never read.
        using (var p = b.Plan(e, b.Src("c", ("citizen/common/data/gta5_cache_y.dat", "old"), ("citizen/common/data/relationships.dat", "r"), ("citizen/common/data/levels/gta5/trains.xml", "t"), ("citizen/common/data/visualsettings.dat", "v"))))
        { Eq("citizen:common/data/visualsettings.dat", Kinds(p)); True(p.WhyIgnored(@"c\citizen\common\data\relationships.dat")!.StartsWith("FiveM never reads"), "why"); e.Import(p, "C"); }
        // A pack stored by an earlier version may still hold it.
        Box.W(Path.Combine(b.L, "C/citizen/common/data/gta5_cache_y.dat"), "old"); e.Activate("C"); True(!b.Has("citizen/common/data/gta5_cache_y.dat"), "cache list replaced"); Eq(0, e.OverwrittenCount()); e.Activate(null);
        // plugins: forbidden names, and only the folder itself is read, with small letters.
        using (var p = b.Plan(e, b.Src("p", ("plugins/OpenIV.asi", "o"), ("plugins/ScriptHookVDotNet.asi", "s"), ("plugins/Good.ASI", "g"), ("plugins/sub/deep.asi", "d"), ("mods/Old/x.rpf", "x"), ("mods/NVE/n.RPF", "n"))))
        {
            Eq("mods:n.rpf mods:x.rpf plugins:Good.asi plugins:deep.asi", Kinds(p)); True(p.WhyIgnored(@"p\plugins\OpenIV.asi")!.Contains("OpenIV"), "why");
            Eq("p/mods/NVE/n.RPF:mods=mods p/mods/Old/x.rpf:mods= p/plugins/sub/deep.asi:plugins=plugins", Asked(p)); True(p.Versions is null, "version");
            p.Answer(p.Doubts.Select(d => (d, d.Suggested))); Eq("mods:n.rpf plugins:Good.asi plugins:deep.asi", Kinds(p)); e.Import(p, "P");
            True(new DirectoryInfo(Path.Combine(b.L, "P", "mods")).GetFiles("*.rpf").Single().Name == "n.rpf", "case on disk");
        }
        using (var p = b.Plan(e, b.Src("v", ("mods/Low/r.rpf", "1"), ("mods/High/r.rpf", "2")))) { Eq("High,Low", string.Join(",", p.Versions!.Names)); p.Pick(p.Versions!, "High"); Eq("mods:r.rpf", Kinds(p)); }
        using (var p = b.Plan(e, b.Src("w", ("mods/r.rpf", "1"), ("mods/Sang/r.rpf", "2")))) { var q = p.Versions!; True(q.HasBase, "base"); Eq("Sang", q.Names.Single()); }
        // A shared pack cannot bring a forbidden plugin either.
        using (var p = b.Plan(e, b.Src("h", ("packswitch.json", "{\"Format\":1}"), ("mods/a.rpf", "a"), ("plugins/openiv.asi", "o")))) { Eq("mods:a.rpf", Kinds(p)); Eq(1, p.Ignored.Count); }
        // mods: without assembly.xml or the OPEN mark, FiveM skips the archive.
        var m = Path.Combine(b.Root, "src", "m", "mods");
        Rpf(m + "/good.rpf", 0x4E45504F, "", "assembly.xml", "content"); Rpf(m + "/signed.rpf", 0x50584643, "x"); Rpf(m + "/dlc.rpf", 0x4E45504F, "", "content.xml", "setup2.xml"); Rpf(m + "/plain.rpf", 0, "", "assembly.xml"); Rpf(m + "/game.rpf", 0x0FEFFFFF, "secret"); Rpf(m + "/gun.rpf", 0x4E45504F, "", "gun.awc");
        using (var p = b.Plan(e, Path.Combine(b.Root, "src", "m"))) { Eq(6, p.Found.Count); Eq("dlc.rpf,game.rpf,gun.rpf,plain.rpf", string.Join(",", p.Unreadable.Order())); e.Import(p, "M"); }
        e.Activate("M"); var h = e.CheckHealth()!; Eq(HealthState.Bad, h.State); Eq("dlc.rpf,game.rpf,gun.rpf,plain.rpf", string.Join(",", h.Issues.Select(i => i.File).Order())); e.Activate(null);
        // ENB only in plugins: settings in both places, also from an archive, and the user's own ones come back.
        var zip = Path.Combine(b.Root, "src", "enb.zip"); Zip(zip, ("plugins/d3d11.dll", B("d")), ("plugins/enbseries.ini", B("ini")), ("plugins/enbseries/bloom.fx", B("fx")), ("plugins/dxgi.dll", B("r")));
        using (var p = b.Plan(e, zip)) { Eq(2, p.EnbCopied); e.Import(p, "E"); }
        e.Activate("E"); Eq("ini", b.RG("enbseries.ini")); Eq("fx", b.RG("enbseries/bloom.fx")); Eq("ini", b.R("plugins/enbseries.ini")); True(!b.HasG("d3d11.dll"), "library not needed in GTA"); e.Activate(null); SameSnap(own, b.SnapG(), "own ENB");
        using (var p = b.Plan(e, b.Src("g", ("plugins/d3d11.dll", "d"), ("plugins/enbseries.ini", "a"), ("GTA V/enbseries.ini", "b")))) { Eq(0, p.EnbCopied); Eq("gta:enbseries.ini plugins:d3d11.dll plugins:enbseries.ini", Kinds(p)); }
        using (var p = b.Plan(e, b.Src("s", ("sfx/RESIDENT.rpf", "1"), ("sfx/STREAMED_VEHICLES_LOW_LATENCY.rpf", "2"), ("sfx/ONESHOT_AMBIENCE.rpf", "3"), ("sfx/PAIN.rpf", "4")))) Eq("ONESHOT_AMBIENCE.rpf,PAIN.rpf", string.Join(",", p.PureSounds.Order()));
    }
    public static void HealthServers()
    {
        using var b = new Box().Game(); var e = b.Packs(); e.Activate("A"); Directory.CreateDirectory(Path.Combine(b.F, "logs"));
        void Log(int minutes, string text) => Box.W(Path.Combine(b.F, "logs", $"CitizenFX_log_{DateTime.UtcNow.AddMinutes(minutes):yyyy-MM-dd'T'HHmmss}.log"), text);
        const string hello = "[ 234] [ FiveM] MainThrd/ hello from \"C:\\F\\FiveM.exe\" -b3095  "; const string end = "Creating backbuffer\n";
        Log(1, hello + " -switchcl:1 \"fivem://connect/1.2.3.4\"\n" + end); var h = e.CheckHealth()!; Eq(HealthState.Good, h.State); True(!h.NoModsThere, "pure 0");
        Log(2, hello + "-pure_1 -switchcl:1 \"fivem://x\"\n" + end); True(!e.CheckHealth()!.NoModsThere, "pure 1");
        Log(3, hello + "-pure_2 -switchcl:1 \"fivem://x\"\n" + end); h = e.CheckHealth()!; Eq(HealthState.Unknown, h.State); True(h.NoModsThere, "pure 2");
        // The game never appeared: the changed sound stopped it.
        Log(4, "Error: Detected modified game files (packfile x64/audio/sfx/RESIDENT.rpf).\nFound encryption type OPEN."); h = e.CheckHealth()!; Eq(HealthState.Bad, h.State); True(h.Issues.Single() is { Sound: true, File: "RESIDENT.rpf" } i && i.Why.Contains("ArchiveFix"), "sound");
        Log(5, "Error: Invalid modified game files (x64/audio/sfx/RESIDENT.rpf)\nThe server you are trying to join has enabled 'pure mode'"); True(e.CheckHealth()!.Issues.Single().Why.Contains("server"), "server");
        e.SetGtaParts("A", false, true); h = e.CheckHealth()!; Eq(0, h.Issues.Count); Eq(HealthState.Unknown, h.State);
    }
    public static void ReadOnlyFolders()
    {
        using var b = new Box(); var e = b.Two(); e.Activate(null);
        void Lock(string d) => new DirectoryInfo(d).Attributes |= FileAttributes.ReadOnly;
        Lock(Path.Combine(b.F, "mods")); e.Activate("A"); True(!Directory.Exists(Path.Combine(b.L, "_tmp")), "tmp left"); Lock(Path.Combine(b.F, "mods")); e.Activate("B"); Eq("mod b", b.R("mods/b.rpf")); e.Activate("A"); Eq("visual a", b.R("citizen/common/data/visualsettings.dat"));
        // Leftovers of an import, one of them still in use.
        var used = Path.Combine(b.L, "_extraction-1", "in", "x.rpf"); Box.W(used, "x"); Lock(Path.GetDirectoryName(used)!); Box.W(Path.Combine(b.L, "_extraction-2", "in", "y.rpf"), "y"); Lock(Path.Combine(b.L, "_extraction-2", "in"));
        using (File.Open(used, FileMode.Open, FileAccess.Read, FileShare.Read)) { Eq("A", b.E().Active); True(!Directory.Exists(Path.Combine(b.L, "_extraction-2")), "not cleaned"); }
        b.E(); True(!Directory.Exists(Path.Combine(b.L, "_extraction-1")), "not cleaned later");
        // What an earlier switch could not delete never mixes with the next one.
        Box.W(Path.Combine(b.L, "_tmp", "0", "mods", "old.rpf"), "old"); e.Activate("B"); Eq("mod b", b.R("mods/b.rpf")); True(!Directory.Exists(Path.Combine(b.L, "_tmp")), "tmp left");
        Eq(b.F, Engine.FindFiveM(b.F)); Eq(b.F, Engine.FindFiveM(Path.GetDirectoryName(b.F)!)); Eq(null, Engine.FindFiveM(b.L));
    }
    public static void Damaged()
    {
        using var b = new Box().Game(true); var e = b.Packs(); e.Activate("A"); var state = Path.Combine(b.L, "_etat.json");
        foreach (var bad in new[] { "", "\0\0\0\0", "null", "{\"Active\":" }) { File.WriteAllText(state, bad); Eq("A", e.Active); }
        e.Activate("B"); Eq("B", b.E().Active); Eq("enb b", b.RG("d3d11.dll"));
        foreach (var f in Directory.GetFiles(b.L, "_etat*")) File.WriteAllText(f, "\0\0");
        True(Throws<PackException>(() => e.ListPacks()).Message.Contains("_etat.json"), "message"); True(new Report(Path.Combine(b.L, "_errors.log")).Write(e, "1").Contains("Packs: not readable"), "report");
        File.Delete(state); Eq(null, e.Active);
        var index = Path.Combine(b.F, "content_index.xml"); var good = File.ReadAllText(index);
        foreach (var bad in new[] { "", good[..(good.Length / 2)], good.Replace("Size=", "Taille=") }) { File.WriteAllText(index, bad); Throws<PackException>(() => e.HasUnsavedSetup()); }
        var config = Path.Combine(b.Root, "c.json"); Files.ReplaceText(config, "1"); Files.ReplaceText(config, "2"); Eq("2", File.ReadAllText(config)); True(!File.Exists(config + ".tmp"), "tmp");
    }
    public static void AddTuned()
    {
        using var b = new Box().Game(true); var e = b.E();
        var src = b.Src("p", ("mods/a.rpf", "a"), ("GTA V/d3d11.dll", "d"), ("GTA V/enbseries.ini", "author"), ("GTA V/enbseries/a.fx", "fx"), ("citizen/common/data/visualsettings.dat", "author"));
        using (var p = b.Plan(e, src)) e.Import(p, "A");
        e.Activate("A"); File.WriteAllText(Path.Combine(b.G, "enbseries.ini"), "tuned"); File.WriteAllText(Path.Combine(b.F, "citizen/common/data/visualsettings.dat"), "tuned");
        Box.W(Path.Combine(src, "mods/new.rpf"), "new");
        using var q = b.Plan(e, src); Eq("citizen\\common\\data\\visualsettings.dat,gta\\enbseries.ini", string.Join(",", e.Replaced(q, "A").Order()));
        e.AddTo(q, "A", keep: true); Eq("tuned", b.RG("enbseries.ini")); Eq("tuned", b.R("citizen/common/data/visualsettings.dat")); Eq("new", b.R("mods/new.rpf"));
        Eq(2, e.Replaced(q, "A").Count); e.AddTo(q, "A"); Eq("author", b.RG("enbseries.ini")); Eq("author", b.R("citizen/common/data/visualsettings.dat")); Eq(0, e.Replaced(q, "A").Count);
    }
    public static void Favorites()
    {
        using var b = new Box().Game(true); var e = b.E(); PackInfo I(string n) => e.ListPacks().Single(p => p.Name == n);
        foreach (var (n, f) in new[] { ("A", "plugins/ReShade.ini"), ("B", "GTA V/enbseries.ini"), ("C", "plugins/enblocal.ini") })
            using (var p = b.Plan(e, b.Src(n, ("mods/" + n + ".rpf", n), (f, "x"), ("plugins/dxgi.dll", "x")))) e.Import(p, n);
        True(I("A") is { HasReShade: true, HasEnb: false } && I("B") is { HasReShade: false, HasEnb: true } && I("C").HasEnb, "parts");
        e.Activate("C"); True(I("C").HasEnb, "part of the active pack"); e.Activate("A"); True(I("A").HasReShade, "ReShade of the active pack");
        e.SetFavorite("B", true); Eq("A B C", string.Join(' ', e.ListPacks().Select(p => p.Name)));
        // Using it does not forget the choice; a copy starts without.
        e.Activate("B"); e.Activate(null); True(I("B").Favorite, "kept"); e.Duplicate("B", "B2"); True(!I("B2").Favorite, "copy");
        e.SetFavorite("B", false); True(e.ListPacks().All(p => !p.Favorite), "removed");
    }

    public static void AddParts()
    {
        using var b = new Box().Game(true); var e = b.E(); const string r = "x64/audio/sfx/RESIDENT.rpf", w = "x64/audio/sfx/WEAPONS_PLAYER.rpf", solo = "mods/update/update.rpf";
        PackInfo I(string n) => e.ListPacks().Single(p => p.Name == n);
        ImportPlan New(string n) => b.Plan(e, b.Src(n, ("mods/" + n + ".rpf", n), ("PACK SON/WEAPONS_PLAYER.rpf", n), ("GTA V/mods/x64/new.rpf", n)));
        using (var p = b.Plan(e, b.Src("a", ("mods/a.rpf", "a"), ("PACK SON/RESIDENT.rpf", "son a"), ("GTA V/" + solo, "solo a")))) e.Import(p, "A", solo: true);
        e.Activate("A"); Eq("solo a", b.RG(solo));
        // New ones not wanted: left out, and what the pack had stays on.
        using (var p = New("n1")) Eq(0, e.AddTo(p, "A", false, false, false).Count);
        Eq("solo a", b.RG(solo)); Eq("son a", b.RG(r)); Eq("base " + w, b.RG(w)); True(I("A") is { SoloOn: true, SoundOn: true, Solo: 1, Sounds: 1, Mods: 2 }, "parts");
        // Sounds the user turned off stay off, with a word about it. Ticked single-player mods come on.
        e.SetGtaParts("A", false, true, false);
        using (var p = New("n2")) Eq(1, e.AddTo(p, "A", false, true, true).Count);
        Eq("base " + r, b.RG(r)); Eq("solo a", b.RG(solo)); Eq("n2", b.RG("mods/x64/new.rpf")); True(I("A") is { SoloOn: true, SoundOn: false, Sounds: 2 }, "parts 2");
        // A pack without such files gets them the way the user chose.
        using (var p = b.Plan(e, b.Src("c", ("mods/c.rpf", "c")))) e.Import(p, "C");
        using (var p = New("n3")) e.AddTo(p, "C", false, false, false); True(I("C") is { SoloOn: false, SoundOn: false, Sounds: 1, Solo: 1 }, "parts 3");
        // All or nothing.
        using (var p = b.Plan(e, b.Src("d", ("mods/d.rpf", "d")))) e.Import(p, "D"); e.Activate("D"); var before = b.SnapG();
        using (var p = New("n4")) using (File.Open(Path.Combine(b.G, w), FileMode.Open, FileAccess.Read, FileShare.Read)) Throws<IOException>(() => e.AddTo(p, "D", false, true, true));
        SameSnap(before, b.SnapG(), "half added"); True(I("D") is { Sounds: 0, Mods: 1 }, "pack changed");
        // A game played before the change says nothing about it.
        Box.W(Path.Combine(b.F, "logs", $"CitizenFX_log_{DateTime.UtcNow.AddSeconds(1):yyyy-MM-dd'T'HHmmss}.log"), "Creating backbuffer\n"); Eq(HealthState.Good, e.CheckHealth()!.State); Thread.Sleep(1100);
        using (var p = b.Plan(e, b.Src("n5", ("mods/n5.rpf", "x")))) e.AddTo(p, "D"); Eq(HealthState.Unknown, e.CheckHealth()!.State);
    }
    public static void SettingsOtherDrive()
    {
        var other = DriveInfo.GetDrives().FirstOrDefault(x => x is { IsReady: true, DriveType: DriveType.Fixed } && x.AvailableFreeSpace > 5L << 30 && char.ToUpper(x.Name[0]) != char.ToUpper(Path.GetTempPath()[0]));
        if (other is null) { Console.WriteLine("      (no second drive here)"); return; }
        var dir = Path.Combine(other.Name, "packfivem-test-" + Guid.NewGuid().ToString("N")[..8]); var file = Path.Combine(dir, "gta5_settings.xml");
        try
        {
            using var b = new Box(); b.SetupA(); Box.W(file, "own"); var e = new Engine(b.F, b.L, file, () => false); e.SaveCurrentAs("A"); File.WriteAllText(file, "of a");
            using (var p = b.Plan(e, b.Src("b", ("mods/b.rpf", "b")))) e.Import(p, "B");
            e.Activate("B"); File.WriteAllText(file, "of b"); e.Activate("A"); Eq("of a", File.ReadAllText(file)); e.Activate("B"); Eq("of b", File.ReadAllText(file));
            for (var step = 0; step < 30; step += 3) { Crash(step, true, () => e.Activate("A")); e = new Engine(b.F, b.L, file, () => false); Eq(e.Active == "A" ? "of a" : "of b", File.ReadAllText(file), "crash " + step); if (e.Active == "A") e.Activate("B"); }
            Eq("gta5_settings.xml", string.Join(",", Directory.GetFileSystemEntries(dir).Select(Path.GetFileName)));
        }
        finally { if (Directory.Exists(dir)) Files.DeleteDirectory(dir); }
    }
    public static void ChangedLeftover()
    {
        using var b = new Box(); var e = b.E(); const string v = "citizen/common/data/visualsettings.dat"; File.Delete(Path.Combine(b.F, v));
        using (var p = b.Plan(e, b.Src("a", ("mods/a.rpf", "a"), (v, "of a")))) e.Import(p, "A"); File.WriteAllText(Path.Combine(b.F, v), "first");
        // The state names the file as left over by an earlier pack.
        File.WriteAllText(Path.Combine(b.L, "_etat.json"), System.Text.Json.JsonSerializer.Serialize(new { Active = (string?)null, Leftovers = new Dictionary<string, string> { [v["citizen/".Length..].Replace('/', '\\')] = Files.Sha256(Path.Combine(b.F, v)) } }));
        e.SaveCurrentAs("Same"); True(!File.Exists(Path.Combine(b.L, "Same", v)), "another pack's file"); 
        using var c = new Box(); e = c.E(); File.WriteAllText(Path.Combine(c.F, v), "first");
        File.WriteAllText(Path.Combine(c.L, "_etat.json"), System.Text.Json.JsonSerializer.Serialize(new { Active = (string?)null, Leftovers = new Dictionary<string, string> { [v["citizen/".Length..].Replace('/', '\\')] = Files.Sha256(Path.Combine(c.F, v)) } }));
        File.WriteAllText(Path.Combine(c.F, v), "mine"); True(e.HasUnsavedSetup(), "unsaved"); e.SaveCurrentAs("Mine"); Eq("mine", File.ReadAllText(Path.Combine(c.L, "Mine", v)));
        e.Duplicate("Mine", "Copy"); Eq("mine", File.ReadAllText(Path.Combine(c.L, "Copy", v)));
    }
    public static void BadArchives()
    {
        using var b = new Box(); var e = b.E(); var src = Path.Combine(b.Root, "src"); Directory.CreateDirectory(src);
        var zip = Path.Combine(src, "ok.zip"); using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) { using (var o = z.CreateEntry("mods/a.rpf", CompressionLevel.NoCompression).Open()) o.Write(B("HELLOHELLO")); z.CreateEntry("vide/"); }
        using (var p = b.Plan(e, zip)) Eq("mods:a.rpf", Kinds(p));
        var bytes = File.ReadAllBytes(zip); bytes[bytes.AsSpan().IndexOf("HELLO"u8)] = (byte)'X'; var bad = Path.Combine(src, "bad.zip"); File.WriteAllBytes(bad, bytes); Throws<PackException>(() => b.Plan(e, bad));
        var secret = Path.Combine(src, "secret.zip"); Box.W(Path.Combine(src, "s/mods/a.rpf"), "content");
        void Seven(params string[] a) { using var pr = Process.Start(new ProcessStartInfo(@"C:\Program Files\7-Zip\7z.exe", ["a", "-bso0", "-bsp0", .. a]) { UseShellExecute = false })!; pr.WaitForExit(); Eq(0, pr.ExitCode, "7z"); }
        Seven("-pabc", "-mx0", secret, Path.Combine(src, "s", "*")); Throws<PackException>(() => b.Plan(e, secret));
        // Programs are left out wherever they are, also from a shared pack.
        foreach (var note in new[] { false, true })
        {
            var d = b.Src("prog" + note, ("mods/a.rpf", "a"), ("mods/x.exe", "x"), ("plugins/INSTALL.bat", "x"), ("plugins/r.lnk", "x"), ("plugins/dxgi.dll", "d")); if (note) Box.W(Path.Combine(d, "packswitch.json"), "{\"Format\":1}");
            using var p = b.Plan(e, d); Eq("mods:a.rpf plugins:dxgi.dll", Kinds(p)); Eq(3, p.Ignored.Count); True(p.Ignored.All(i => p.WhyIgnored(i)!.StartsWith("Programs")), "why");
        }
        // All volumes dropped together: the first one is enough. 7-Zip looks at the content, not at the name.
        var one = Path.Combine(src, "Mon pack.part1.rar"); File.Copy(zip, one); var two = Path.Combine(src, "Mon pack.part2.rar"); File.WriteAllText(two, "volume");
        using (var p = b.Plan(e, two, one)) { Eq("mods:a.rpf", Kinds(p)); Eq("Mon pack", p.SuggestedName); }
        // The drive fills up while an archive opens: stopped, and nothing stays behind.
        var big = Path.Combine(src, "big.7z"); Seven(big, Path.Combine(src, "s", "*")); var asked = 0;
        Files.FreeHook.Value = () => asked++ == 0 ? 1L << 40 : 1 << 20;
        try { True(Throws<PackException>(() => b.Plan(e, big)).Message.Contains("to open this pack"), "message"); } finally { Files.FreeHook.Value = null; }
        Eq(0, Directory.GetDirectories(b.L, "_extraction-*").Length);
    }
    public static void NothingAsked()
    {
        using var b = new Box().Game(); var e = b.E();
        // Layout of a real pack, plus the usual ways to name folders.
        using var p = b.Plan(e, b.Src("Pack 2024", ("V2/GTA5/d3d11.dll", "1"), ("V2/GTA5/enbfeeder.asi", "1"), ("V2/GTA5/enblocal.ini", "1"), ("V2/GTA5/enbseries/a.fx.ini", "1"), ("V2/GTA5/shaderinput/p.txt", "1"), ("V2/Mods/4KBlood.rpf", "1"), ("V2/Mods/8kGrass.rpf", "2"),
            ("V2/PACK SON/RESIDENT.rpf", "1"), ("V2/FIVEM/plugins/d3d11.dll", "1"), ("V2/FIVEM/plugins/dxgi.dll", "1"), ("V2/FIVEM/plugins/QuantV.addon", "1"), ("V2/FIVEM/plugins/QuantV.preset.ini", "1"), ("V2/FIVEM/plugins/reshade-shaders/Shaders/x.fx", "1"),
            ("V2/FIVEM/plugins/reshade-shaders/Textures/x.png", "1"), ("V2/FIVEM/plugins/High/p.ini", "1"), ("V2/FIVEM/plugins/Low/p.ini", "2"), ("V2/lisez.txt", "1"), ("V2/apercu.jpg", "1"), ("V2/desktop.ini", "1")));
        Eq("", Asked(p)); True(p.Versions is null, "version"); Eq(16, p.Found.Count); Eq(3, p.Ignored.Count);
    }
    public static void PresetFound()
    {
        using var b = new Box(); var e = b.E(); var n = 0;
        const string on = "Techniques=A@a.fx\r\n[a.fx]\r\nX=1", dll = "plugins/dxgi.dll", ini = "plugins/ReShade.ini";
        ImportPlan P(string config, params string[] presets) => b.Plan(e, b.Src("p" + n++, [(dll, "d"), (ini, config), ("plugins/QuantV.preset.ini", "Techniques=Q@q.fx"), .. presets.Select(x => (x, on + x))]));
        string Ini(ImportPlan p) => File.ReadAllText(p.Found.Single(f => f.Rel == "ReShade.ini").Source);
        const string froid = "[GENERAL]\r\nA=1\r\nPresetPath=.\\V2\\! FROID CLAIR.ini\r\nB=é\r\n";
        // In its place: the file is the author's own, untouched.
        using (var p = P(froid, "plugins/V2/! FROID CLAIR.ini")) { Eq(null, p.MissingPreset); True(!p.Owns(p.Found.Single(f => f.Rel == "ReShade.ini").Source), "rewritten for nothing"); }
        // Next to plugins: its folder is kept, and so is a second one of the same name.
        using (var p = P(froid, "V2/! FROID CLAIR.ini", "V1/! FROID CLAIR.ini"))
        {
            p.Answer(p.Doubts.Select(d => (d, d.Suggested))); Eq(null, p.MissingPreset); Eq(0, p.Conflicts.Count);
            e.Import(p, "Froid"); e.Activate("Froid"); True(b.R("plugins/V2/! FROID CLAIR.ini").EndsWith("V2/! FROID CLAIR.ini") && b.Has("plugins/V1/! FROID CLAIR.ini"), "preset lost"); e.Activate(null);
        }
        // Elsewhere in the pack, or written with the path of the author's PC: ReShade.ini leads to it.
        using (var p = P(froid, "plugins/PRESET/! froid clair.ini", "plugins/PRESET/b.ini")) { Eq(null, p.MissingPreset); Eq(froid.Replace("V2\\! FROID CLAIR", "PRESET\\! froid clair"), Ini(p)); }
        using (var p = P("PresetPath=C:\\Users\\Zoé\\FiveM.app\\plugins\\été,, a.ini\nStartupPresetPath=", "plugins/été, a.ini", "plugins/b.ini")) { Eq(null, p.MissingPreset); Eq("PresetPath=.\\été,, a.ini\nStartupPresetPath=", Ini(p)); }
        // The startup preset comes first in ReShade.
        using (var p = P("PresetPath=.\\a.ini\nStartupPresetPath=.\\x\\b.ini", "plugins/a.ini")) Eq("PresetPath=.\\a.ini\nStartupPresetPath=.\\a.ini", Ini(p));
        // Not in the pack: the only other one is used, several are asked, none is said.
        using (var p = P(froid, "plugins/PRESET/b.ini")) { Eq("! FROID CLAIR.ini", p.MissingPreset); Eq("PRESET\\b.ini", p.PresetUsed); True(Ini(p).Contains("PresetPath=.\\PRESET\\b.ini\r\nB=é"), "not used"); }
        using (var p = P(froid, "plugins/PRESET/b.ini", "plugins/PRESET/c.ini"))
        {
            Eq("PRESET\\b.ini,PRESET\\c.ini", string.Join(",", p.Presets)); Eq(null, p.PresetUsed); Eq(froid, Ini(p));
            p.UsePreset("..\\x.ini"); Eq(froid, Ini(p));
            p.UsePreset("PRESET\\b.ini"); p.UsePreset("PRESET\\c.ini"); e.Import(p, "Choisi"); e.Activate("Choisi"); True(b.R(ini).Contains("PresetPath=.\\PRESET\\c.ini\r\n"), "choice lost"); e.Activate(null);
        }
        using (var p = P(froid)) { Eq("! FROID CLAIR.ini", p.MissingPreset); Eq(0, p.Presets.Count); }
        using (var p = P("PresetPath=.\\ReShadePreset.ini")) Eq(null, p.MissingPreset);
        // A pack made with Share is checked too.
        using (var p = b.Plan(e, b.Src("shared", ("packswitch.json", "{\"Format\":1,\"Name\":\"S\"}"), (dll, "d"), (ini, froid), ("plugins/PRESET/b.ini", on)))) { Eq("S", p.SuggestedName); Eq("PRESET\\b.ini", p.PresetUsed); }
        Eq(0, Directory.GetDirectories(b.L, "_extraction-*").Length);
    }
    public static void AddTo()
    {
        using var b = new Box(); var e = b.Two();
        using var p = b.Plan(e, b.Src("add", ("mods/shared.rpf", "new shared"), ("mods/extra.rpf", "extra"), ("citizen/platform/x.rpf", "x added")));
        Eq("mods\\shared.rpf", string.Join(",", e.Replaced(p, "A")));
        e.AddTo(p, "A"); Eq("new shared", b.R("mods/shared.rpf")); Eq("x added", b.R("citizen/platform/x.rpf"));
        e.AddTo(p, "B"); Eq("extra", File.ReadAllText(Path.Combine(b.L, "B/mods/extra.rpf")));
        e.Activate("B"); Eq("x added", b.R("citizen/platform/x.rpf")); e.Activate(null); Eq("base x", b.R("citizen/platform/x.rpf"));
    }
    public static void Manage()
    {
        using var b = new Box(); var e = b.Two(); Box.W(Path.Combine(b.F, "citizen/common/data/visualsettings.dat"), "tuned");
        e.Duplicate("A", "A v2"); Eq("tuned", File.ReadAllText(Path.Combine(b.L, "A v2/citizen/common/data/visualsettings.dat")));
        var s = b.Snap(true); s.Remove("x"); e.Activate("A v2"); SameSnap(s, b.Snap(true), "duplicate differs");
        e.Rename("A v2", "Final"); Eq("Final", e.Active); e.Activate("A"); SameSnap(s, b.Snap(true), "after rename");
        Throws<PackException>(() => e.Remove("A")); e.Remove("Final");
        True(e.ListPacks().All(p => p.Name != "Final") && Directory.GetFiles(Path.Combine(b.L, Engine.TrashName), "a.rpf", SearchOption.AllDirectories).Length == 1, "trash");
        Eq("A", e.ListPacks()[0].Name);
    }
    public static void Disabled()
    {
        using var b = new Box(); Box.W(Path.Combine(b.F, "modsa/r.rpf"), "r"); Box.W(Path.Combine(b.F, "pluginsa/dxgi.dll"), "d"); Directory.CreateDirectory(Path.Combine(b.F, "plugins"));
        var e = b.E(); var d = e.FindDisabled().Single(); Eq("modsa + pluginsa", d.Label); True(!e.HasUnsavedSetup(), "clean");
        e.AdoptDisabled(d, "Ancien"); Eq(0, e.FindDisabled().Count); e.Activate("Ancien"); Eq("r", b.R("mods/r.rpf")); Eq("d", b.R("plugins/dxgi.dll"));
    }
    public static void Names()
    {
        using var b = new Box(); var e = b.Two();
        foreach (var n in new[] { "", " ", "a/b", "..", "_x", "CON", "nul.txt", "x.", "A", "b", "a:b", new string('x', 61) }) Throws<PackException>(() => e.CheckNewName(n));
        Eq("Été PvP #2", e.CheckNewName(" Été PvP #2 "));
    }
    public static void Covers()
    {
        using var b = new Box(); var e = b.Two(); e.SetCover("A", [1, 2]); e.SetCover("A", [3, 4, 5]);
        e.Activate("B"); e.Rename("A", "A1"); e.Duplicate("A1", "A2"); Eq(3L, new FileInfo(e.CoverOf("A2")!).Length); Eq(null, e.CoverOf("B"));
        e.Activate("A1"); True(e.CoverOf("A1") is not null, "lost"); e.SetCover("A1", null); Eq(null, e.CoverOf("A1"));
        using var p = b.Plan(e, b.Src("pic", ("mods/r.rpf", "1"), ("small.png", "1"), ("preview.jpg", "123456"))); Eq("preview.jpg", Path.GetFileName(p.Cover));
    }
    public static void GtaClean()
    {
        using var b = new Box().Game(); var e = b.Packs(); var clean = b.SnapG();
        for (var i = 0; i < 2; i++)
        {
            Eq(0, e.Activate("A").Count); Eq("enb a", b.RG("d3d11.dll")); Eq("bloom a", b.RG("enbseries/enbbloom.fx")); Eq("upd a", b.RG("mods/update/update.rpf")); Eq("son a", b.RG("x64/audio/sfx/RESIDENT.rpf"));
            Eq("base update/update.rpf", b.RG("update/update.rpf"), "game archive touched");
            Eq(0, e.Activate(null).Count); SameSnap(clean, b.SnapG(), "not clean");
        }
        True(!Files.HasFiles(Path.Combine(b.G, "_PackSwitch", "originals")) && !Directory.Exists(Path.Combine(b.G, "_PackSwitch", "tmp")), "leftovers");
    }
    public static void GtaFormerName()
    {
        using var b = new Box().Game(true); var e = b.Packs(); var own = b.SnapG();
        e.Activate("A");
        Directory.CreateDirectory(Path.Combine(b.G, "_PackFiveM"));
        Directory.Move(Path.Combine(b.G, "_PackSwitch", "originals"), Path.Combine(b.G, "_PackFiveM", "originaux"));
        e.Activate(null); SameSnap(own, b.SnapG(), "own files not back");
    }
    public static void GtaSwap()
    {
        using var b = new Box().Game(true); var e = b.Packs(); var own = b.SnapG();
        e.Activate("A"); var a = b.SnapG(); True(!b.HasG("dxgi.dll") && !b.HasG("enbseries/old.fx") && !b.HasG("enblocal.ini"), "own ENB mixed with the pack's");
        e.Activate("B"); var bb = b.SnapG(); Eq("enb b", b.RG("d3d11.dll")); True(!b.HasG("enbseries/enbbloom.fx") && !b.HasG("enbseries.ini") && !b.HasG("shaderinput/p.txt"), "a left");
        Eq("base x64/audio/sfx/RESIDENT.rpf", b.RG("x64/audio/sfx/RESIDENT.rpf")); Eq("son b", b.RG("x64/audio/sfx/WEAPONS_PLAYER.rpf"));
        e.Activate("C"); SameSnap(own, b.SnapG(), "pack without ENB: own one back");
        e.Activate("A"); SameSnap(a, b.SnapG(), "A"); e.Activate("B"); SameSnap(bb, b.SnapG(), "B"); e.Activate(null); SameSnap(own, b.SnapG(), "own ENB lost");
    }
    public static void GtaSound()
    {
        using var b = new Box().Game(); var e = b.Packs(); var clean = b.SnapG(); const string r = "x64/audio/sfx/RESIDENT.rpf";
        e.SetGtaParts("A", false, true); e.Activate("A"); Eq("base " + r, b.RG(r)); Eq("enb a", b.RG("d3d11.dll"));
        var i = e.ListPacks()[0]; True(i is { Sounds: 1, SoundOn: false, Gta: 4, GtaOn: true, Solo: 1, SoloOn: true }, i.ToString());
        e.SetGtaParts("A", true, false); Eq("son a", b.RG(r)); True(!b.HasG("d3d11.dll"), "enb still there");
        e.SetGtaParts("A", false, false, false); SameSnap(clean, b.SnapG(), "all off"); True(!e.NeedsGta("A"), "needs");
        e.Activate("C"); e.Activate("A"); SameSnap(clean, b.SnapG(), "choice forgotten");
        e.SetGtaParts("A", true, true, true); Eq("son a", b.RG(r)); Eq("upd a", b.RG("mods/update/update.rpf"));
    }
    public static void GtaTuned()
    {
        using var b = new Box().Game(true); var e = b.Packs(); e.Activate("A");
        Box.W(Path.Combine(b.G, "enbseries.ini"), "ini a tuned"); Box.W(Path.Combine(b.G, "enbseries/new.ini"), "made in game"); Box.W(Path.Combine(b.G, "enbcache/c.bin"), "cache");
        e.Duplicate("A", "A2"); Eq("ini a tuned", File.ReadAllText(Path.Combine(b.L, "A2/gta/enbseries.ini")));
        var s = b.SnapG(); e.Activate("B"); True(!b.HasG("enbcache/c.bin"), "cache left"); e.Activate("A"); SameSnap(s, b.SnapG(), "tuning lost"); e.Activate("A2"); SameSnap(s, b.SnapG(), "copy differs");
    }
    public static void GtaUpdate()
    {
        using var b = new Box().Game(); var e = b.Packs(); const string r = "x64/audio/sfx/RESIDENT.rpf"; e.Activate("A");
        Box.W(Path.Combine(b.G, r), "base v2 from Rockstar"); Eq(1, e.Activate("C").Count, "warning"); Eq("base v2 from Rockstar", b.RG(r));
        Eq("son a", File.ReadAllText(Path.Combine(b.L, "A/gta", r)), "pack sound overwritten");
        e.Activate("A"); Eq("son a", b.RG(r)); Box.W(Path.Combine(b.G, r), "base v2 from Rockstar"); Eq(0, e.Activate(null).Count, "repair"); Eq("base v2 from Rockstar", b.RG(r));
    }
    public static void GtaFaults(bool crash)
    {
        var step = 0;
        for (; ; step++)
        {
            using var b = new Box().Game(true); var e = b.Packs(); e.Activate("A"); var s = b.Snap();
            var n = Crash(step, crash, () => e.Activate("B"));
            if (n <= step) break;
            e = b.E(); SameSnap(s, b.Snap(), $"step {step}");
            e.Activate("B"); Eq("enb b", b.RG("d3d11.dll")); e.Activate(null); Eq("own d3d11.dll", b.RG("d3d11.dll")); Eq("base x64/audio/sfx/RESIDENT.rpf", b.RG("x64/audio/sfx/RESIDENT.rpf"));
        }
        True(step > 20, $"only {step} steps covered");
    }
    public static void GtaBlocked()
    {
        using var b = new Box().Game(true); var e = b.Packs(); var s = b.Snap(); b.GtaRunning = true;
        Throws<PackException>(() => e.Activate("A")); SameSnap(s, b.Snap(), "changed while running"); e.Activate("C"); e.Activate(null); b.GtaRunning = false;
        s = b.Snap();
        using (File.Open(Path.Combine(b.G, "x64/audio/sfx/RESIDENT.rpf"), FileMode.Open, FileAccess.Read, FileShare.None)) Throws<IOException>(() => e.Activate("A"));
        SameSnap(s, b.Snap(), "locked");
        e.Gta = null; Eq(1, e.Activate("A").Count, "no GTA: warned"); Eq("mod a", b.R("mods/a.rpf")); Eq("own d3d11.dll", b.RG("d3d11.dll")); e.Activate(null);
        Throws<PackException>(() => e.Gta = b.Root);
        Box.W(Path.Combine(b.F, "CitizenFX.ini"), "[Game]\r\nIVPath=" + b.G + "\r\n"); Eq(b.G, Gta.Find(b.F)); File.Delete(Path.Combine(b.G, "GTA5.exe")); Eq(null, Gta.Find(b.F));
    }
    public static void GtaAdd()
    {
        using var b = new Box().Game(true); var e = b.Packs(); var own = b.SnapG(); e.Activate("C");
        using (var p = b.Plan(e, b.Src("ad", ("mods/c.rpf", "other c"), ("GTA5/enbseries.ini", "ini c"), ("GTA5/d3d11.dll", "enb c"), ("SON/RESIDENT.rpf", "son c")))) e.AddTo(p, "C", true);
        Eq("mod c", b.R("mods/c.rpf"), "keep mine"); Eq("enb c", b.RG("d3d11.dll")); Eq("son c", b.RG("x64/audio/sfx/RESIDENT.rpf")); True(!b.HasG("dxgi.dll"), "own left");
        using (var p = b.Plan(e, b.Src("ad2", ("GTA5/d3d11.dll", "enb c2")))) { Eq("gta\\d3d11.dll", string.Join(",", e.Replaced(p, "C"))); e.AddTo(p, "C"); }
        Eq("enb c2", b.RG("d3d11.dll")); Eq("ini c", b.RG("enbseries.ini")); e.Rename("C", "D"); e.SetGtaParts("D", false, true); e.Duplicate("D", "E");
        e.Activate("E"); Eq("enb c2", b.RG("d3d11.dll")); Eq("base x64/audio/sfx/RESIDENT.rpf", b.RG("x64/audio/sfx/RESIDENT.rpf"), "choice not copied"); e.Activate(null); SameSnap(own, b.SnapG(), "own lost");
    }
    static string Rpf(string path, uint enc, params string[] names)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var n = Encoding.Latin1.GetBytes(string.Join('\0', names) + "\0");
        using var w = new BinaryWriter(File.Create(path)); w.Write(0x52504637u); w.Write(1u); w.Write((uint)n.Length); w.Write(enc); w.Write(new byte[16]); w.Write(n); return path;
    }
    public static void GtaImport()
    {
        using var b = new Box().Game(); var e = b.E();
        string K(string n, params (string, string)[] f) { using var p = b.Plan(e, b.Src(n, f)); return Kinds(p); }
        Eq("mods:a.rpf", K("rp", ("Pack GTA RP/mods/a.rpf", "1")), "folder with GTA in its name");
        Eq("mods:a.rpf plugins:dxgi.dll", K("wrong", ("GTA V/mods/a.rpf", "1"), ("GTA V/plugins/dxgi.dll", "2")), "FiveM folders inside a GTA folder");
        Eq("citizen:common/data/x.xml mods:a.rpf", K("app", ("GTA 5/FiveM.app/mods/a.rpf", "1"), ("GTA 5/FiveM.app/citizen/common/data/x.xml", "2")));
        Eq("gta:d3d11.dll gta:enbseries/a.fx", K("sub", ("A mettre dans GTA V/Mon ENB/d3d11.dll", "1"), ("A mettre dans GTA V/Mon ENB/enbseries/a.fx", "2")));
        Eq("gta:enbseries/a.fx plugins:d3d11.dll plugins:enbseries/a.fx", K("loose", ("ENB/d3d11.dll", "1"), ("ENB/enbseries/a.fx", "2")), "ENB without a GTA folder: loaded from plugins, settings in both");
        Eq("gta:x64/audio/sfx/PAIN.rpf mods:RESIDENT.rpf", K("snd", ("sfx/pain.RPF", "1"), ("mods/RESIDENT.rpf", "2")).Replace("pain.RPF", "PAIN.rpf"), "the author's mods folder wins");
        Eq("", K("bad", ("GTA V/GTA5.exe", "1"), ("GTA V/x64a.rpf", "2"), ("GTA V/update/update.rpf", "3"), ("GTA V/opus.dll", "4"), ("GTA V/scripts/x.asi", "5"), ("GTA V/readme.txt", "6")), "never replaced");
        var d = Path.Combine(b.Root, "src", "real");
        Rpf(d + "/1/RESIDENT.rpf", 0x0FEFFFFF, "secret"); Rpf(d + "/2/WEAPONS_PLAYER.rpf", 0x4E45504F, "", "weapons", "gun.awc"); Rpf(d + "/3/SCRIPT.rpf", 0x4E45504F, "", "content.xml", "voice.awc");
        Rpf(d + "/4/PAIN.rpf", 0x4E45504F, "", "blood.ytd"); Rpf(d + "/5/STREAMS.rpf", 0x50584643, "x"); Rpf(d + "/6/x64e.rpf", 0x4E45504F, "", "assembly.xml", "content"); Rpf(d + "/7/armes.rpf", 0x4E45504F, "", "gun.awc");
        using var r = b.Plan(e, d); Eq("gta:x64/audio/sfx/RESIDENT.rpf gta:x64/audio/sfx/WEAPONS_PLAYER.rpf mods:PAIN.rpf mods:SCRIPT.rpf mods:STREAMS.rpf mods:armes.rpf mods:x64e.rpf", Kinds(r)); Eq(2, r.Sounds); Eq("WEAPONS_PLAYER.rpf", string.Join(",", r.OpenSounds));
    }
    public static void GtaOtherDrive()
    {
        var other = DriveInfo.GetDrives().FirstOrDefault(x => x is { IsReady: true, DriveType: DriveType.Fixed } && x.AvailableFreeSpace > 5L << 30 && char.ToUpper(x.Name[0]) != char.ToUpper(Path.GetTempPath()[0]));
        if (other is null) { Console.WriteLine("      (no second drive here)"); return; }
        var dir = Path.Combine(other.Name, "packfivem-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            foreach (var step in new[] { -1, 6, 9, 12, 15, 18, 21, 24 })
            {
                if (Directory.Exists(dir)) Files.DeleteDirectory(dir);
                using var b = new Box().Game(true, dir); var e = b.Packs(); var own = b.SnapG(); e.Activate("A"); var a = b.SnapG();
                if (step >= 0) { Crash(step, true, () => e.Activate("B")); e = b.E(); True(e.RecoveredAtStart, "recovered"); SameSnap(a, b.SnapG(), "crash " + step); }
                e.Activate("B"); Eq("enb b", b.RG("d3d11.dll")); e.Activate(null); SameSnap(own, b.SnapG(), "own lost");
            }
        }
        finally { if (Directory.Exists(dir)) Files.DeleteDirectory(dir); }
    }
    static SortedDictionary<string, string> Content(string pack)
    {
        var d = new SortedDictionary<string, string>();
        foreach (var f in Files.All(pack)) if (Path.GetFileName(f) != "pack.json") d[Path.GetRelativePath(pack, f)] = File.ReadAllText(f);
        return d;
    }
    public static void ShareRoundTrip()
    {
        using var b = new Box().Game(true); using var c = new Box().Game(); var e = b.Packs(); var there = c.E();
        e.SetCover("A", [1, 2, 3]);
        // Stored, then the same pack while it is installed: its ENB settings were tuned in game.
        foreach (var live in new[] { false, true })
        {
            if (live) { e.Activate("A"); File.WriteAllText(Path.Combine(b.G, "enbseries.ini"), "tuned"); }
            var zip = Path.Combine(b.Root, $"envoi {live}.zip"); var last = 0.0;
            var before = b.Snap(true); e.Share("A", zip, progress: new Now(v => last = v)); SameSnap(before, b.Snap(true), "sharing changed something");
            Eq(1.0, last); Eq(0, Directory.GetFiles(b.Root, "*.part").Length);
            using var p = b.Plan(there, zip);
            Eq("A", p.SuggestedName); Eq(0, p.Ignored.Count, string.Join(",", p.Ignored)); Eq(0, p.Conflicts.Count);
            there.Import(p, "Recu " + live); there.SetCover("Recu " + live, File.ReadAllBytes(p.Cover!));
            var want = Content(Path.Combine(b.L, "A")); foreach (var k in want.Keys.Where(k => k.StartsWith("settings")).ToList()) want.Remove(k);
            if (live) { e.Activate(null); want = Content(Path.Combine(b.L, "A")); foreach (var k in want.Keys.Where(k => k.StartsWith("settings")).ToList()) want.Remove(k); Eq("tuned", want["gta\\enbseries.ini"]); }
            SameSnap(want, Content(Path.Combine(c.L, "Recu " + live)), "not the same pack");
        }
        Eq(0, there.Activate("Recu True").Count); Eq("enb a", c.RG("d3d11.dll")); Eq("son a", c.RG("x64/audio/sfx/RESIDENT.rpf"));
        // Parts left out
        var small = Path.Combine(b.Root, "petit.zip"); e.Share("A", small, sound: false, gta: false);
        using var q = b.Plan(there, small); Eq(0, q.Count("gta")); Eq(1, q.Count("mods"));
        // Zipped again inside another folder
        var again = Path.Combine(b.Root, "re"); ZipFile.ExtractToDirectory(small, Path.Combine(again, "dossier")); using var r = b.Plan(there, again); Eq("A", r.SuggestedName); Eq(1, r.Found.Count);
    }
    sealed class Now(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }
    public static void SharePrivate()
    {
        using var b = new Box(); var e = b.E(); const string home = @"C:\Users\Zoé.B";
        var plugins = Path.Combine(b.F, "plugins");
        using (var p = b.Plan(e, b.Src("p", ("mods/a.rpf", "x"), ("plugins/dxgi.dll", "d"), ("plugins/ReShade.ini", "tmp"), ("plugins/ReShade.log", "Zoé.B"), ("plugins/w.ini", "x"), ("plugins/n.json", "x"), ("plugins/enbcache/c.bin", "c")))) e.Import(p, "P");
        var dir = Path.Combine(b.L, "P", "plugins");
        File.WriteAllText(Path.Combine(dir, "ReShade.ini"), $"[GENERAL]\r\nIntermediateCachePath={home}\\AppData\\Local\\Temp\\ReShade\r\nPresetPath={plugins}\\PRESET\\a.ini\r\nShot=c:/users/zoé.b/Pictures\r\nOther={home}1\\x\r\nEnd=1\r\n");
        File.WriteAllText(Path.Combine(dir, "w.ini"), $"P={home}\\Videos", Encoding.Unicode);
        File.WriteAllText(Path.Combine(dir, "n.json"), "{\"p\":\"C:\\\\Users\\\\Zoé.B\\\\x\"}");
        var zip = Path.Combine(b.Root, "z.zip"); e.Share("P", zip, home: home);
        var o = Path.Combine(b.Root, "o"); ZipFile.ExtractToDirectory(zip, o);
        Eq("[GENERAL]\r\nPresetPath=.\\PRESET\\a.ini\r\nShot=C:/Users/Public/Pictures\r\nOther=C:\\Users\\Zoé.B1\\x\r\nEnd=1\r\n", File.ReadAllText(Path.Combine(o, "plugins", "ReShade.ini")));
        Eq(@"P=C:\Users\Public\Videos", File.ReadAllText(Path.Combine(o, "plugins", "w.ini"))); Eq("{\"p\":\"C:\\\\Users\\\\Public\\\\x\"}", File.ReadAllText(Path.Combine(o, "plugins", "n.json")));
        True(!Files.All(o).Any(f => f.EndsWith(".log") || f.Contains("enbcache") || f.Contains("settings") || f.EndsWith("pack.json")), "private file shared");
        True(File.ReadAllText(Path.Combine(dir, "ReShade.ini")).Contains(home), "the user's own file changed");
    }
    public static void ShareHostile()
    {
        using var b = new Box().Game(); var e = b.E();
        const string note = "{\"Format\":1,\"Name\":\"..\\\\x\"}";
        using (var p = b.Plan(e, b.Src("h", ("packswitch.json", note), ("mods/a.rpf", "a"), ("gta/GTA5.exe", "bad"), ("gta/common.rpf", "bad"), ("citizen/scripting/lua/a.lua", "bad"), ("autre/x.dll", "bad"), ("loose.asi", "bad"))))
        {
            Eq("mods/a.rpf", string.Join(",", p.Found.Select(f => f.Kind + "/" + f.Rel))); Eq(5, p.Ignored.Count);
            Throws<PackException>(() => e.Import(p, p.SuggestedName));
        }
        var evil = Path.Combine(b.Root, "evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create)) foreach (var (n, t) in new[] { ("packswitch.json", note), ("mods/../../../out.rpf", "bad") }) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
        try { using var p = b.Plan(e, evil); } catch (Exception x) when (x is IOException or PackException) { }
        True(!Files.All(b.Root).Any(f => f.EndsWith("out.rpf")), "file escaped");
        // A broken note or an unknown format is sorted like any other pack.
        foreach (var bad in new[] { "{", "null", "[]", "{\"Format\":9}" }) using (var p = b.Plan(e, b.Src("n" + bad.Length, ("packswitch.json", bad), ("X/mods/a.rpf", "a")))) Eq(1, p.Count("mods"), bad);
        // Full disk or blocked file: nothing half-written stays.
        using (var p = b.Plan(e, b.Src("k", ("mods/a.rpf", "a"), ("mods/b.rpf", "b")))) e.Import(p, "K");
        var zip = Path.Combine(b.Root, "k.zip"); File.WriteAllText(zip, "old");
        using (File.Open(Path.Combine(b.L, "K", "mods", "b.rpf"), FileMode.Open, FileAccess.Read, FileShare.None)) Throws<IOException>(() => e.Share("K", zip));
        Eq("old", File.ReadAllText(zip)); True(!File.Exists(zip + ".part"), "half file left");
    }
    public static void HealthLog()
    {
        using var b = new Box(); b.SetupA(); var e = b.E(); True(e.CheckHealth() is null, "no pack");
        foreach (var f in new[] { "mods/bad.rpf", "mods/open.rpf", "mods/sub/deep.rpf", "plugins/old.asi", "plugins/d3d11.dll" }) Box.W(Path.Combine(b.F, f), f);
        e.SaveCurrentAs("A");
        Eq(HealthState.Bad, e.CheckHealth()!.State); Eq(@"sub\deep.rpf", e.CheckHealth()!.Issues.Single().File); File.Delete(Path.Combine(b.F, "mods/sub/deep.rpf"));
        Eq(HealthState.Unknown, e.CheckHealth()!.State);
        string Log(DateTime at) => Path.Combine(b.F, "logs", $"CitizenFX_log_{at.ToUniversalTime():yyyy-MM-ddTHHmmss}.log");
        string Line(string s) => $"[     15547] [b3889_GTAProce]             MainThrd/ {s}\r\n";
        var end = Line("Creating backbuffer."); var both = Line(@"Loaded graphics mod: C:\F\FiveM.app\plugins/dxgi.dll") + Line(@"Loaded graphics mod: C:\F\FiveM.app\plugins/d3d11.dll");
        // Before the pack was installed, or a start that never reached the game: not about this pack.
        Box.W(Log(DateTime.Now.AddHours(-2)), Line("Opening packfile cfx:/mods/bad.rpf failed - it didn't pass signing validation!") + end);
        Box.W(Log(DateTime.Now.AddMinutes(1)), both); Eq(HealthState.Unknown, e.CheckHealth()!.State);
        Box.W(Log(DateTime.Now.AddMinutes(2)), both + Line(@"Ignored graphics mod: C:\Program Files\GTA V\d3d11.dll - these should go in plugins/ now!") + end);
        var h = e.CheckHealth()!; Eq(HealthState.Good, h.State); Eq("dxgi.dll,d3d11.dll", string.Join(",", h.Loaded)); True(!h.Seen, "seen too early");
        e.MarkSeen(h.Played!.Value); True(e.CheckHealth()!.Seen, "not remembered");
        // The newest game counts. Real lines of FiveM.
        Box.W(Log(DateTime.Now.AddMinutes(3)), Line(@"Loaded graphics mod: C:\F\FiveM.app\plugins/d3d11.dll") + Line(@"Ignored graphics mod: C:\F\FiveM.app\plugins/dxgi.dll")
            + Line(@"Unable to load C:\F\FiveM.app\plugins\old.asi - this ASI plugin does not claim to support game build 3889. If you have access to its source code, add")
            + Line("Opening packfile cfx:/mods/bad.rpf failed - it didn't pass signing validation!") + Line("Opening packfile cfx:/mods/open.rpf failed - it needs to be signed...") + Line("Opening packfile cfx:/mods/gone.rpf failed - it needs to be signed...") + end);
        h = e.CheckHealth()!; Eq(HealthState.Bad, h.State); True(!h.Seen, "new game already seen"); Eq("bad.rpf,dxgi.dll,old.asi,open.rpf", string.Join(",", h.Issues.Select(i => i.File).Order())); True(h.Issues.Single(i => i.File == "old.asi").Why.Contains("3889"), "build missing");
        // A server that forbids plugins: FiveM does not name them at all. The log is still open in FiveM.
        var last = Log(DateTime.Now.AddMinutes(4)); Box.W(last, end);
        using (new FileStream(last, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) Eq("d3d11.dll,dxgi.dll", string.Join(",", e.CheckHealth()!.Issues.Select(i => i.File).Order()));
        // ReShade blocked in that game, then unblocked: the old log no longer counts.
        foreach (var f in Directory.GetFiles(Path.Combine(b.F, "logs"))) File.Delete(f);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestReShade.dll"), Path.Combine(b.F, "plugins/dxgi.dll"), true); File.WriteAllText(Path.Combine(b.F, "CitizenFX.ini"), "[Game]\r\n");
        Box.W(Log(DateTime.Now.AddMinutes(5)), Line(@"Loaded graphics mod: C:\F\FiveM.app\plugins/d3d11.dll") + Line(@"Ignored graphics mod: C:\F\FiveM.app\plugins/dxgi.dll") + end);
        Eq("dxgi.dll", e.CheckHealth()!.Issues.Single().File); e.AcceptReShade(); Eq(HealthState.Unknown, e.CheckHealth()!.State);
        e.Activate(null); True(e.CheckHealth() is null, "health without a pack");
    }
    public static void ReportText()
    {
        Eq(@"%USERPROFILE%\x %USERPROFILE%\\y … … … ID:… Zoélie", Report.Clean(@"C:\Users\Zoé.B\x C:\\Users\\Zoé.B\\y zoé PC-ZO 10.2.33.4:30120 ID:e6ae82ce Zoélie", "Zoé", "PC-ZO"));
        using var b = new Box(); b.SetupA(); var e = b.E(); e.SaveCurrentAs("Secret name"); var file = Path.Combine(b.L, "_errors.log"); var r = new Report(file);
        True(r.Write(e, "1.3.0").Contains("Latest errors:" + Environment.NewLine + "none"), "no error yet");
        r.Note(new IOException($@"Cannot open C:\Users\{Environment.UserName}\pack.rpf")); var text = r.Write(e, "1.3.0");
        True(text.Contains(@"IOException: Cannot open %USERPROFILE%\pack.rpf") && text.Contains("PackSwitch 1.3.0") && text.Contains("Active pack: 2 mods"), text);
        True(!text.Contains("Secret name") && !Regex.IsMatch(text, $@"\b{Regex.Escape(Environment.UserName)}\b", RegexOptions.IgnoreCase) && !text.Contains(b.Root), "personal data in the report");
        for (var i = 0; i < 400; i++) r.Note(new IOException(new string('x', 400) + i));
        True(new FileInfo(file).Length < 80 << 10 && File.ReadAllText(file).Contains("x399"), "log grows forever"); Eq(1, e.ListPacks().Count);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { r.Note(new IOException("blocked")); _ = r.Write(e, "1"); }
    }
    public static void SoloMods()
    {
        using var b = new Box().Game(); var e = b.E(); var before = b.SnapG();
        using (var p = Plan2(b, e)) { Eq(1, p.Solo); e.Import(p, "P"); }
        Eq(true, e.ListPacks()[0] is { Solo: 1, SoloOn: false, Gta: 1 }); e.Activate("P"); Eq("enb", b.RG("d3d11.dll")); Eq("base", Before("mods/perso.ytd")); True(!b.HasG("mods/update/update.rpf"), "installed without asking");
        e.SetGtaParts("P", true, true, true); Eq("solo", b.RG("mods/update/update.rpf")); e.SetGtaParts("P", true, false); True(b.HasG("mods/update/update.rpf") && !b.HasG("d3d11.dll"), "parts depend on each other");
        e.Activate(null); SameSnap(before, b.SnapG(), "GTA not back");
        // A pack from before 1.3 keeps what it had.
        File.WriteAllText(Path.Combine(b.L, "P/pack.json"), "{}"); True(e.ListPacks()[0].SoloOn, "old pack changed by the update"); e.Activate("P"); Eq("solo", b.RG("mods/update/update.rpf"));
        e.SetGtaParts("P", true, false); True(b.HasG("mods/update/update.rpf"), "old pack: parts depend on each other"); e.Activate(null); SameSnap(before, b.SnapG(), "GTA not back after an old pack");
        string Before(string f) => b.HasG(f) ? "base" : "gone";
        static ImportPlan Plan2(Box b, Engine e) => b.Plan(e, b.Src("s", ("mods/a.rpf", "a"), ("GTA V/d3d11.dll", "enb"), ("GTA V/mods/update/update.rpf", "solo")));
    }
    public static void LeaveApp()
    {
        using var b = new Box().Game(true); var clean = b.Snap(true); var gta = b.SnapG(); var e = b.Packs();
        True(e.Leave() is null, "nothing installed"); e.Activate("A"); b.Running = true; True(e.Leave() is { Length: > 0 } && e.Active == "A", "reason expected"); b.Running = false;
        True(e.Leave() is null && e.Active is null, "still installed"); SameSnap(gta, b.SnapG(), "GTA not back"); True(!b.Has("mods/a.rpf") && e.ListPacks().Count == 3, "packs lost");
    }
    public static void ReShadeRules()
    {
        // Known pair, worked out apart from this code: one-at-a-time hash of the lower-case name.
        Eq("ID:ca2e9442 acknowledged that ReShade 5.x has a bug that will lead to game crashes", ReShade.Accepted("a"));
        Eq(ReShade.Accepted("pc-de-lea"), ReShade.Accepted("PC-DE-LEA")); True(ReShade.Accepted("a") != ReShade.Accepted("b"), "same line for two PCs");
        foreach (var (p, a, b, c, ok, want) in new[]
        {
            ("ReShade", 6, 1, 1, false, ReShadeState.Blocked), ("ReShade", 6, 1, 1, true, ReShadeState.Fine), ("ReShade", 5, 0, 0, false, ReShadeState.Blocked),
            ("ReShade", 5, 9, 0, true, ReShadeState.Refused), ("ReShade", 5, 9, 1, true, ReShadeState.Fine), ("ReShade", 4, 9, 1, false, ReShadeState.Fine),
            ("ReShade", 3, 1, 0, false, ReShadeState.Fine), ("ReShade", 3, 0, 8, true, ReShadeState.Refused), ("ENBSeries", 0, 4, 8, false, ReShadeState.Fine),
        }) Eq(want, ReShade.Judge(p, new Version(a, b, c, 0), null, ok), $"{p} {a}.{b}.{c} {ok}");
        // IsValidGraphicsLibrary: old ENBs, the 2019 ones and any other brand are refused, files without a description are loaded.
        Eq(ReShadeState.Refused, ReShade.Judge("ENBSeries", new Version(0, 3, 8, 6), "", true)); Eq(ReShadeState.Fine, ReShade.Judge("ENBSeries", new Version(0, 3, 8, 7), "", true)); Eq(ReShadeState.Refused, ReShade.Judge("ENBSeries", new Version(0, 2, 9, 9), "", true));
        Eq(ReShadeState.Refused, ReShade.Judge("ENBSeries", new Version(0, 4, 0, 0), "Copyright (C) 2007-2019, Boris Vorontsov", true)); Eq(ReShadeState.Refused, ReShade.Judge("Other", new Version(1, 0), "", true)); Eq(ReShadeState.Fine, ReShade.Judge(null, new Version(0, 0), null, false));
    }
    public static void ReShadeLine()
    {
        using var b = new Box(); b.SetupA(); var e = b.E(); e.SaveCurrentAs("A");
        var ini = Path.Combine(b.F, "CitizenFX.ini"); var dll = Path.Combine(b.F, "plugins", "dxgi.dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestReShade.dll"), dll, true);
        Eq(ReShadeState.Fine, e.InstalledReShade, "FiveM never started");
        var line = "ReShade5=" + ReShade.Accepted();
        foreach (var (before, after) in new[]
        {
            ("[Game]\r\nIVPath=C:\\Jeux\\GTA é\r\nUpdateChannel=beta\r\n", "[Game]\r\nIVPath=C:\\Jeux\\GTA é\r\nUpdateChannel=beta\r\n[Addons]\r\n" + line + "\r\n"),
            ("[Addons]\r\nReShade5=ID:00000000 other pc\r\nX=1\r\n\r\n[Game]\r\nY=2\r\n", "[Addons]\r\n" + line + "\r\nX=1\r\n\r\n[Game]\r\nY=2\r\n"),
        })
        {
            File.WriteAllText(ini, before, Encoding.Latin1); Eq(ReShadeState.Blocked, e.InstalledReShade);
            b.Running = true; Throws<PackException>(e.AcceptReShade); b.Running = false; Eq(before, File.ReadAllText(ini, Encoding.Latin1));
            using (File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.Read)) try { e.AcceptReShade(); throw new Exception("locked file replaced"); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            Eq(before, File.ReadAllText(ini, Encoding.Latin1)); Eq(1, Directory.GetFiles(b.F, "CitizenFX.ini*").Length);
            e.AcceptReShade(); Eq(after, File.ReadAllText(ini, Encoding.Latin1)); Eq(ReShadeState.Fine, e.InstalledReShade); Eq(1, Directory.GetFiles(b.F, "CitizenFX.ini*").Length);
        }
        // The line outlives the pack: nothing to do for the next one.
        e.Activate(null); True(ReShade.IsAccepted(ini), "line lost"); e.Activate("A"); Eq(ReShadeState.Fine, e.InstalledReShade);
    }
    public static void Languages()
    {
        string Count(string code, params int[] n) { Lang.Use(code); return string.Join(",", n.Select(i => Lang.Many(i, "file"))); }
        Eq("0 files,1 file,2 files", Count("en", 0, 1, 2)); Eq("0 fichier,1 fichier,2 fichiers", Count("fr", 0, 1, 2));
        Eq("1 plik,3 pliki,5 plików,12 plików,21 plików,22 pliki", Count("pl", 1, 3, 5, 12, 21, 22));
        Eq("1 файл,3 файла,5 файлов,12 файлов,21 файл,112 файлов", Count("ru", 1, 3, 5, 12, 21, 112));
        Eq("1 soubor,4 soubory,5 souborů,22 souborů", Count("cs", 1, 4, 5, 22)); Eq("1 fișier,19 fișiere,20 de fișiere,101 fișiere", Count("ro", 1, 19, 20, 101));
        Eq("3 dosya", Count("tr", 3)); Eq("3 个文件", Count("zh", 3));
        var (files, pack) = ("2 X", "P");
        Lang.Use("zh"); Eq("替换 P 中的 2 X？", Lang.T($"Replace {files} in {pack}?"));
        Lang.Use("en"); Eq("Replace 2 X in P?", Lang.T($"Replace {files} in {pack}?"));
        foreach (var (code, _) in Lang.All) { Lang.Use(code); True(DateTime.Today.ToString(Lang.T("MMM d, yyyy"), Lang.Culture).Contains(DateTime.Today.Year.ToString()), code); }
        Lang.Use("de"); Eq("16. Dez.", new DateTime(2026, 12, 16).ToString(Lang.T("MMM d"), Lang.Culture).TrimEnd('.') + "."); Eq("1,5 GB", Files.FormatSize(3L << 29));
        Lang.Use("xx"); Eq("en", Lang.Current);
    }
    public static void Settings()
    {
        using var b = new Box(); var e = b.Two(); e.Activate("B"); File.WriteAllText(b.S, "settings B"); e.Activate("A"); Eq("settings A", File.ReadAllText(b.S));
        e.Activate("B"); Eq("settings B", File.ReadAllText(b.S));
    }
}
