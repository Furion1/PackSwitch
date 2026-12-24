using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>Errors kept on this PC, and the text a user can choose to send. Nothing here goes on the internet.</summary>
public sealed partial class Report(string file)
{
    const int Limit = 64 << 10;

    [GeneratedRegex(@"\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b")] private static partial Regex Address();
    [GeneratedRegex(@"ID:[0-9a-f]{8}", RegexOptions.IgnoreCase)] private static partial Regex Id();
    [GeneratedRegex(@"[A-Z]:\\{1,2}Users\\{1,2}[^\\\r\n""']+", RegexOptions.IgnoreCase)] private static partial Regex Home();

    /// <summary>Takes out what names the user, their PC or a server.</summary>
    public static string Clean(string text, string? user = null, string? computer = null)
    {
        text = Address().Replace(Id().Replace(Home().Replace(text, "%USERPROFILE%"), "ID:…"), "…");
        foreach (var name in new[] { user ?? Environment.UserName, computer ?? Environment.MachineName }.Where(n => n.Length > 2))
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", "…", RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>Notes an error. Never fails: the error itself matters more.</summary>
    public void Note(Exception e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var before = File.Exists(file) ? File.ReadAllText(file) : "";
            // Only the latest errors are of use.
            if (before.Length > Limit) before = before[^(Limit / 2)..];
            var trace = string.Join("\n", (e.StackTrace ?? "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Contains("PackSwitch")).Take(8));
            File.WriteAllText(file, before + $"[{DateTime.Now:yyyy-MM-dd HH:mm}] {e.GetType().Name}: {Clean(e.Message)}\n{Clean(trace)}\n\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>In English, whatever the language of the app: it is read by whoever repairs it.</summary>
    public string Write(Engine engine, string version)
    {
        var t = new StringBuilder();
        t.AppendLine("What happened (please describe):\n\n");
        t.AppendLine($"PackSwitch {version}, {Current}");
        t.AppendLine($"Windows {Environment.OSVersion.Version}, {RuntimeInformation.OSArchitecture}");
        t.AppendLine($"FiveM: {(engine.IsRunning ? "running" : "closed")}, game build {Setting(engine, "SavedBuildNumber")}, channel {Setting(engine, "UpdateChannel")}");
        t.AppendLine($"GTA V folder: {(engine.Gta is null ? "not found" : "found")}, free space: {engine.FreeBytes >> 30} GB");
        // A report is most useful when something cannot be read.
        try { AddPacks(t, engine); }
        catch (Exception x) when (x is PackException or IOException or UnauthorizedAccessException) { t.AppendLine($"Packs: not readable, {x.Message}"); }
        var errors = "";
        try { errors = File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        t.AppendLine().AppendLine("Latest errors:").AppendLine(errors.Length == 0 ? "none" : errors.Length > 6000 ? "…" + errors[^6000..] : errors);
        return Clean(t.ToString());
    }

    static void AddPacks(StringBuilder t, Engine engine)
    {
        var packs = engine.ListPacks();
        t.AppendLine($"Packs: {packs.Count}, one active: {(packs.Any(p => p.IsActive) ? "yes" : "no")}, unnamed pack in FiveM: {(engine.HasUnsavedSetup() ? "yes" : "no")}");
        if (packs.FirstOrDefault(p => p.IsActive) is { } a)
            t.AppendLine($"Active pack: {a.Mods} mods, {a.Plugins} plugins, {a.Citizen} citizen, GTA {a.Gta} ({(a.GtaOn ? "on" : "off")}), single player {a.Solo} ({(a.SoloOn ? "on" : "off")}), sounds {a.Sounds} ({(a.SoundOn ? "on" : "off")})");
        t.AppendLine($"ReShade: {engine.InstalledReShade}");
        if (engine.CheckHealth() is not { } h) return;
        t.AppendLine($"Last game with this pack: {h.State}, loaded: {(h.Loaded.Count == 0 ? "-" : string.Join(", ", h.Loaded))}");
        foreach (var i in h.Issues.Take(30)) t.AppendLine($"- {i.File}: {i.Why}");
    }

    static string Setting(Engine engine, string key)
    {
        var ini = Path.Combine(engine.FiveM, "CitizenFX.ini");
        try { return File.Exists(ini) ? File.ReadLines(ini).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..].Trim() ?? "?" : "?"; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return "?"; }
    }
}
