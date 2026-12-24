using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>Unknown: FiveM has not run with this pack yet. Good: nothing was refused. Bad: something does not work.</summary>
public enum HealthState { Unknown, Good, Bad }

/// <param name="Sound">One of the sounds in the GTA V folder.</param>
public sealed record HealthIssue(string File, string Why, bool Sound = false);

/// <summary>What FiveM did with the installed pack, taken from its own log of the last game.</summary>
public sealed record Health(HealthState State, DateTime? Played, IReadOnlyList<string> Loaded, IReadOnlyList<HealthIssue> Issues)
{
    /// <summary>The user has already read about this game.</summary>
    public bool Seen { get; init; }
    /// <summary>The server of the last game was in pure mode 2: FiveM skips the mods folder and the plugins there, without a word.</summary>
    public bool NoModsThere { get; init; }
}

/// <summary>
/// FiveM only writes about graphics libraries it loads, and about the rest when it refuses something.
/// The texts come from its source: ReShadeFixups.cpp, asi-five/Component.cpp and VFSRagePackfile7.cpp.
/// </summary>
public static partial class FiveMLog
{
    [GeneratedRegex(@"Loaded graphics mod: .*[\\/]plugins[\\/]([^\\/\r\n]+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex LoadedMod();
    [GeneratedRegex(@"Ignored graphics mod: .*[\\/]plugins[\\/]([^\\/\r\n]+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex IgnoredMod();
    [GeneratedRegex(@"Unable to load .*[\\/]([^\\/\r\n]+\.asi) - this ASI plugin does not claim to support game build (\d+)", RegexOptions.IgnoreCase)] private static partial Regex OldPlugin();
    [GeneratedRegex(@"Skipping blacklisted (?:ASI|CLR assembly) (.+?) - this plugin", RegexOptions.IgnoreCase)] private static partial Regex Forbidden();
    [GeneratedRegex(@"Opening packfile cfx:/mods/(.+?) failed - it (didn't pass|needs to be signed)", RegexOptions.IgnoreCase)] private static partial Regex RefusedMod();
    [GeneratedRegex(@"(Invalid|Detected) modified game files \((?:packfile )?x64[\\/]audio[\\/]sfx[\\/]([^)\\/\r\n]+)\)", RegexOptions.IgnoreCase)] private static partial Regex RefusedSound();
    [GeneratedRegex(@"hello from .* -pure_2\b", RegexOptions.IgnoreCase)] private static partial Regex PureServer();
    [GeneratedRegex(@"^CitizenFX_log_(\d{4}-\d\d-\d\dT\d{6})\.log$", RegexOptions.IgnoreCase)] private static partial Regex Name();

    /// <summary>When the game of this log started. FiveM names its logs in universal time.</summary>
    public static DateTime? Started(string file) =>
        Name().Match(Path.GetFileName(file)) is { Success: true } m && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>The start of a log holds everything needed. The rest can weigh many megabytes.</summary>
    static string Head(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[Math.Min(s.Length, 4 << 20)];
        return Encoding.UTF8.GetString(b, 0, s.ReadAtLeast(b, b.Length, false));
    }

    /// <param name="since">When the pack was installed: earlier games say nothing about it.</param>
    /// <param name="accepted">Whether FiveM may load a recent ReShade on this PC now.</param>
    public static Health Read(string fivemApp, DateTime since, bool accepted)
    {
        string plugins = Path.Combine(fivemApp, "plugins"), mods = Path.Combine(fivemApp, "mods");
        var issues = new List<HealthIssue>();
        // FiveM only looks at the .rpf files that lie directly in mods.
        foreach (var f in Files.All(mods).Where(f => f.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase)).Select(f => Path.GetRelativePath(mods, f)).Where(f => f.Contains('\\')))
            issues.Add(new(f, T("It is in a subfolder. FiveM only reads mods placed directly in the mods folder.")));

        if (Directory.Exists(mods))
            foreach (var f in Directory.EnumerateFiles(mods, "*.rpf").Where(Gta.IsUnreadable)) issues.Add(new(Path.GetFileName(f), T("FiveM cannot read it: it was made for GTA V without FiveM.")));

        var logs = Path.Combine(fivemApp, "logs");
        // A log without a picture on screen comes from a start that never got as far as the mods.
        foreach (var (file, start) in (Directory.Exists(logs) ? Directory.GetFiles(logs, "CitizenFX_log_*.log") : [])
            .Select(f => (f, Started(f))).Where(x => x.Item2 >= since).OrderByDescending(x => x.Item2).Take(5))
        {
            var log = Head(file);
            var sounds = RefusedSound().Matches(log);
            // A changed sound stops FiveM before it shows anything.
            if (sounds.Count == 0 && !log.Contains("Creating backbuffer", StringComparison.Ordinal)) continue;
            var outdated = false;
            var loaded = LoadedMod().Matches(log).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var dll in IgnoredMod().Matches(log).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = Path.Combine(plugins, dll);
                if (!File.Exists(path)) continue;
                var (isReShade, state) = ReShade.OfFile(path, accepted);
                // Unblocked since that game: only the next one can tell.
                if (isReShade && state == ReShadeState.Fine) outdated = true;
                else issues.Add(new(dll, state == ReShadeState.Blocked ? T("FiveM is blocking this pack's ReShade.") : T("FiveM refuses this version of ReShade or ENB. Ask the pack's author for another one.")));
            }
            foreach (Match m in OldPlugin().Matches(log))
                issues.Add(new(m.Groups[1].Value, T($"It was not made for your version of the game ({m.Groups[2].Value}). Look for a newer version of this file.")));
            foreach (Match m in Forbidden().Matches(log)) issues.Add(new(m.Groups[1].Value, T("FiveM does not allow this plugin.")));
            foreach (Match m in RefusedMod().Matches(log))
                issues.Add(new(m.Groups[1].Value, m.Groups[2].Value.StartsWith("needs", StringComparison.OrdinalIgnoreCase)
                    ? T("The server only accepts signed mods, and this one is not.")
                    : T("Its signature is wrong: the file is damaged or was changed. Get it again from the pack's author.")));
            // FiveM mentions each of these libraries that it finds, loaded or not.
            foreach (var dll in ReShade.Names.Where(d => File.Exists(Path.Combine(plugins, d)) && !log.Contains($"plugins/{d}", StringComparison.OrdinalIgnoreCase)))
                issues.Add(new(dll, T("FiveM did not load it, and its log does not say why.")));
            // A file that changed or left since that game is no longer the pack's problem.
            foreach (Match m in sounds)
                issues.Add(new(m.Groups[2].Value, m.Groups[1].Value.StartsWith("I", StringComparison.OrdinalIgnoreCase)
                    ? T("This server refuses this changed sound. Turn off the pack's sounds to play there.")
                    : T("FiveM did not start because of this sound: it was not prepared with ArchiveFix. Turn off the pack's sounds."), true));
            issues.RemoveAll(i => !i.Sound && !File.Exists(Path.Combine(plugins, i.File)) && !File.Exists(Path.Combine(mods, i.File)));
            var pure = PureServer().IsMatch(log);
            return new(issues.Count > 0 ? HealthState.Bad : outdated || pure ? HealthState.Unknown : HealthState.Good, start, loaded, issues.DistinctBy(i => i.File.ToLowerInvariant()).ToList()) { NoModsThere = pure };
        }
        return new(issues.Count > 0 ? HealthState.Bad : HealthState.Unknown, null, [], issues);
    }
}

public sealed partial class Engine
{
    /// <summary>Null when no pack is installed.</summary>
    public Health? CheckHealth()
    {
        if (Active is not { } pack) return null;
        var meta = LoadMeta(pack);
        var since = new[] { meta.LastUsed, meta.Changed }.Max() ?? DateTime.MinValue;
        var h = FiveMLog.Read(FiveM, since, ReShade.IsAccepted(Ini));
        // Turned off or replaced since: no longer this pack's problem.
        var gone = h.Issues.Where(i => i.Sound && (meta.NoSound || !File.Exists(Path.Combine(ContentDir(pack, "gta"), Core.Gta.SoundPath(i.File))))).ToList();
        if (gone.Count > 0) h = h with { Issues = h.Issues.Except(gone).ToList(), State = gone.Count == h.Issues.Count ? HealthState.Unknown : h.State };
        return h with { Seen = h.Played is { } p && meta.Seen >= p };
    }

    public void MarkSeen(DateTime played)
    {
        lock (_gate)
        {
            if (Active is not { } pack) return;
            var meta = LoadMeta(pack);
            meta.Seen = played;
            using var tx = new Transaction(Library);
            SaveMeta(tx, pack, meta);
            tx.Commit();
        }
    }

    /// <summary>Puts FiveM and GTA V back before the app leaves. Null when it worked or nothing was installed, otherwise the reason.</summary>
    public string? Leave()
    {
        try
        {
            if (Active is not null) Activate(null);
            return null;
        }
        catch (PackException e) { return e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return T("Nothing was changed. Another program may be using one of the pack's files (OpenIV, File Explorer, antivirus).\n\n") + e.Message;
        }
    }
}
