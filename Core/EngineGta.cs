using System.Diagnostics;

namespace PackSwitch.Core;

/// <summary>
/// The part of a pack that lives in the GTA V folder: ENB and game sounds. The pack keeps a master
/// copy in the library. What was there before is set aside in GTA V and comes back afterwards.
/// </summary>
public sealed partial class Engine
{
    sealed class GtaState
    {
        public string Root { get; set; } = "";
        /// <summary>Files and folders installed or set aside for the active pack.</summary>
        public List<string> Units { get; set; } = [];
    }

    string? _gta;
    readonly Func<bool> _gtaRunning;

    /// <summary>GTA V folder, or null when it is not known.</summary>
    public string? Gta
    {
        get => _gta;
        set => _gta = value is null || Core.Gta.IsGame(value) ? value : throw new PackException(T("This is not the GTA V folder: GTA5.exe is not in it."));
    }

    static string GtaBackup(string root, string unit) => Path.Combine(root, Core.Gta.Home, "originals", unit);
    string GtaMaster(string pack, string unit) => Path.Combine(PackDir(pack), "gta", unit);

    List<string> GtaUnits(string pack, Meta meta)
    {
        var dir = Path.Combine(PackDir(pack), "gta");
        return Files.All(dir).Select(f => Core.Gta.UnitOf(Path.GetRelativePath(dir, f)))
            .Where(u => Core.Gta.IsSound(u) ? !meta.NoSound : Core.Gta.IsSolo(u) ? meta.SoloOn : !meta.NoGta)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True when switching to this pack needs the GTA V folder.</summary>
    public bool NeedsGta(string pack) { lock (_gate) return GtaUnits(pack, LoadMeta(pack)).Count > 0; }

    void OpenGta(Transaction tx, string root)
    {
        if (_gtaRunning()) throw new PackException(T("GTA V is running. Close it, then try again."));
        tx.UseArea(root, Path.Combine(root, Core.Gta.Home, "tmp"));
        // Backups made while the app was still called Pack FiveM.
        var former = Path.Combine(root, "_PackFiveM", "originaux");
        if (Directory.Exists(former) && !Directory.Exists(GtaBackup(root, ""))) tx.Move(former, Path.Combine(root, Core.Gta.Home, "originals"));
        try
        {
            foreach (var dir in new[] { root, Path.GetDirectoryName(Path.Combine(root, Core.Gta.SoundPath("x")))! })
                if (Directory.Exists(dir))
                    using (new FileStream(Path.Combine(dir, "_packfivem-" + Guid.NewGuid().ToString("N")[..8]), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
        catch (UnauthorizedAccessException)
        {
            throw new PackException(T($"Windows does not allow writing to the GTA V folder ({root}). Restart the app as administrator, or turn off the pack's sounds and, in its … menu, its GTA V files."));
        }
    }

    static string GtaOld(string root, string unit)
    {
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(root, Core.Gta.Home, "old", $"{DateTime.Now:yyyy-MM-dd}-{i}", unit);
            if (!Files.Exists(p)) return p;
        }
    }

    void InstallGta(Transaction tx, State state, string pack, Meta meta, List<string> warnings)
    {
        var units = GtaUnits(pack, meta);
        if (units.Count == 0) return;
        if (_gta is not { } root || !Core.Gta.IsGame(root))
        {
            warnings.Add(T("GTA V folder not found: this pack's ENB and sounds are not installed."));
            return;
        }
        OpenGta(tx, root);
        EnsureSpace(root, units.Sum(u => Files.Size(GtaMaster(pack, u))));
        // An ENB or ReShade that is already there is set aside as a whole, even the files the new one does not have.
        var touched = units.Any(u => Core.Gta.Injected.Contains(u, StringComparer.OrdinalIgnoreCase))
            ? units.Union(Core.Gta.Injected, StringComparer.OrdinalIgnoreCase).ToList() : units;
        var note = Path.Combine(root, Core.Gta.Home, "READ ME.txt");
        if (!File.Exists(note)) tx.WriteText(note, "PackSwitch keeps your original GTA V files here while a pack is installed.\r\nThey go back in place when you turn the pack off. Do not delete this folder.\r\n\r\nPackSwitch garde ici tes fichiers GTA V d'origine pendant qu'un pack est installé.\r\nIls reviennent à leur place quand tu coupes le pack. Ne supprime pas ce dossier.\r\n");
        foreach (var unit in touched)
        {
            var live = Path.Combine(root, unit);
            if (Files.Exists(live))
            {
                // A backup is only here when the library lost track of it. It is the true original, so it stays.
                if (!Files.Exists(GtaBackup(root, unit))) tx.Move(live, GtaBackup(root, unit));
                else
                {
                    var old = GtaOld(root, unit);
                    tx.Move(live, old);
                    warnings.Add(T($"{unit}: a backup already existed. The version that was in place is kept in {old}."));
                }
            }
            if (units.Contains(unit, StringComparer.OrdinalIgnoreCase)) tx.CopyAny(GtaMaster(pack, unit), live);
        }
        state.Gta = new GtaState { Root = root, Units = touched };
    }

    void RemoveGta(Transaction tx, State state, string pack, List<string> warnings)
    {
        if (state.Gta is not { } gta) return;
        if (!Directory.Exists(gta.Root))
        {
            if (!Directory.Exists(Path.GetPathRoot(gta.Root))) throw new PackException(T($"The drive with GTA V is not connected ({gta.Root}). Connect it, then try again."));
            warnings.Add(T($"The GTA V folder no longer exists ({gta.Root}): nothing to restore there."));
            state.Gta = null;
            return;
        }
        OpenGta(tx, gta.Root);
        foreach (var unit in gta.Units)
        {
            string live = Path.Combine(gta.Root, unit), backup = GtaBackup(gta.Root, unit), master = GtaMaster(pack, unit);
            if (Files.Exists(live))
            {
                var changed = !Files.SameAny(live, master);
                if (changed && Core.Gta.IsSound(unit) && File.Exists(master))
                {
                    // Only a game update or repair rewrites these: the newer game file stays.
                    if (!File.Exists(backup)) continue;
                    if (Files.Same(live, backup)) { tx.Discard(backup); continue; }
                    var old = GtaOld(gta.Root, unit);
                    tx.Move(backup, old);
                    warnings.Add(T($"The game has replaced {Path.GetFileName(unit)} in the meantime. That version stays in place, the older one is in {old}."));
                    continue;
                }
                if (changed)
                {
                    // Settings tuned in game belong to the pack.
                    if (Files.Exists(master)) tx.Discard(master);
                    tx.CopyAny(live, master);
                }
                tx.Discard(live);
            }
            if (Files.Exists(backup)) tx.Move(backup, live);
        }
        state.Gta = null;
    }

    /// <summary>Chooses what this pack may install in GTA V. Applied at once when the pack is active.</summary>
    public List<string> SetGtaParts(string pack, bool sound, bool gta, bool? solo = null)
    {
        lock (_gate)
        {
            EnsurePack(pack);
            var warnings = new List<string>();
            var meta = LoadMeta(pack);
            var single = solo ?? meta.SoloOn;
            if (meta.NoSound == !sound && meta.NoGta == !gta && meta.SoloOn == single) return warnings;
            (meta.NoSound, meta.NoGta, meta.Solo) = (!sound, !gta, single);
            var state = LoadState();
            if (state.Active == pack) EnsureClosed();
            using var tx = new Transaction(Library);
            if (state.Active == pack)
            {
                RemoveGta(tx, state, pack, warnings);
                InstallGta(tx, state, pack, meta, warnings);
                meta.Changed = DateTime.Now;
                SaveState(tx, state);
            }
            SaveMeta(tx, pack, meta);
            tx.Commit();
            return warnings;
        }
    }

    static bool IsGtaRunning()
    {
        foreach (var name in new[] { "GTA5", "GTA5_BE" })
        {
            var found = Process.GetProcessesByName(name);
            foreach (var p in found) p.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }
}
