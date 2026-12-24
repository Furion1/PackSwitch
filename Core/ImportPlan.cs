using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

public sealed record ImportFile(string Source, string Kind, string Rel);

/// <summary>What was recognised in a dropped folder, archive or file. Nothing is installed yet.</summary>
public sealed partial class ImportPlan : IDisposable
{
    public List<ImportFile> Found { get; } = [];
    public List<string> Ignored { get; } = [];
    public List<string> Conflicts { get; } = [];
    /// <summary>Largest preview picture shipped next to the pack's files, if any.</summary>
    public string? Cover { get; private set; }
    public int UnchangedCitizen { get; private set; }
    public string SuggestedName { get; private set; } = T("New pack");
    public bool IsTemporary => _temp.Count > 0;
    readonly List<string> _temp = [];

    public IEnumerable<string> Executables => Found
        .Where(f => Path.GetExtension(f.Rel).ToLowerInvariant() is ".dll" or ".asi" or ".addon" or ".addon64" or ".exe")
        .Select(f => f.Kind + "/" + f.Rel);

    public int Count(string kind) => Found.Count(f => f.Kind == kind);
    public long BytesOf(Func<ImportFile, bool> which) => Found.Where(which).Sum(f => new FileInfo(f.Source).Length);
    public long Bytes => Found.Sum(f => new FileInfo(f.Source).Length);

    public static bool IsArchive(string p) => Path.GetExtension(p).ToLowerInvariant() is ".zip" or ".rar" or ".7z";

    /// <summary>True for files extracted by this plan, which nobody else needs.</summary>
    public bool Owns(string file) => _temp.Any(t => file.StartsWith(t + "\\", StringComparison.OrdinalIgnoreCase));

    public int Solo => Found.Count(f => f.Kind == "gta" && Gta.IsSolo(f.Rel));
    public int Sounds => Found.Count(f => f.Kind == "gta" && Gta.IsSound(f.Rel));
    /// <summary>Game sounds that are not encrypted like the game's own. FiveM may refuse to start with them.</summary>
    public IEnumerable<string> OpenSounds => Found.Where(f => f.Kind == "gta" && Gta.IsSound(f.Rel) && Gta.Inspect(f.Source) == RpfKind.Audio).Select(f => Path.GetFileName(f.Rel));
    HashSet<string> _sounds = [];

    public static ImportPlan Create(IReadOnlyList<string> paths, ContentIndex index, string library, string? gta = null)
    {
        var plan = new ImportPlan { _sounds = Gta.Sounds(gta) };
        try
        {
            var files = new List<(string Full, string Rel)>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(p));
                    files.AddRange(Files.All(p).Select(f => (f, Path.Combine(name, Path.GetRelativePath(p, f)))));
                }
                else if (IsArchive(p))
                {
                    var inside = plan.Open(p, library);
                    // Several archives dropped together may be versions of each other: their names tell them apart.
                    files.AddRange(paths.Count > 1 ? Within([], Path.GetFileNameWithoutExtension(p), inside) : inside);
                }
                else if (File.Exists(p)) files.Add((p, Path.GetFileName(p)));
            }
            if (paths.Count > 0)
            {
                var first = Path.TrimEndingDirectorySeparator(paths[0]);
                plan.SuggestedName = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
            }
            if (plan.Shared(files, index)) return plan;
            if (plan.OpenNested(files, library) && plan.Shared(files, index)) return plan;
            plan.UnchangedCitizen = 0;
            plan.Classify(files, index);
            return plan;
        }
        catch { plan.Dispose(); throw; }
    }

    /// <summary>Extracts next to the library, on the drive where the pack will be stored.</summary>
    List<(string Full, string Rel)> Open(string archive, string library)
    {
        var dir = Path.Combine(library, "_extraction-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        _temp.Add(dir);
        Extract(archive, dir);
        return Files.All(dir).Select(f => (f, Path.GetRelativePath(dir, f))).ToList();
    }

    [GeneratedRegex(@"\.part0*([2-9]|\d{2,})\.rar$", RegexOptions.IgnoreCase)] private static partial Regex LaterVolume();

    /// <summary>
    /// Replaces the archives inside the pack by what they contain, up to three levels deep. One that
    /// cannot be opened stays in the list and is reported as left out.
    /// </summary>
    bool OpenNested(List<(string Full, string Rel)> files, string library)
    {
        var any = false;
        for (var level = 0; level < 3; level++)
        {
            var archives = files.Where(f => IsArchive(f.Rel)).ToList();
            var opened = false;
            foreach (var a in archives)
            {
                // The first volume already brings the content of the others.
                if (LaterVolume().IsMatch(a.Rel)) { files.Remove(a); continue; }
                List<(string, string)> inside;
                try { inside = Open(a.Full, library); }
                catch (Exception e) when (e is PackException or IOException or UnauthorizedAccessException or NotSupportedException) { continue; }
                files.Remove(a);
                files.AddRange(Within((Path.GetDirectoryName(a.Rel) ?? "").Split('\\', StringSplitOptions.RemoveEmptyEntries), Path.GetFileNameWithoutExtension(a.Rel), inside));
                if (Owns(a.Full)) File.Delete(a.Full);
                any = opened = true;
            }
            if (!opened) break;
        }
        return any;
    }

    static bool IsPlace(string folder) => folder.ToLowerInvariant() is "mods" or "plugins" or "citizen";

    /// <summary>
    /// Where the content of an archive belongs in the pack. It is sorted by its own folders and files, not as
    /// a subfolder of "mods" or "plugins", where FiveM would not find it.
    /// </summary>
    static List<(string Full, string Rel)> Within(string[] folder, string name, List<(string Full, string Rel)> inside)
    {
        var place = Array.FindIndex(folder, IsPlace);
        var parent = place < 0 ? folder : folder[..place];
        // "mods.zip" says where its files go, unless it has folders that already do.
        var sorted = inside.Any(f => f.Rel.Split('\\')[..^1].Any(p => IsPlace(p) || Gta.IsFolderName(p)));
        var named = (IsPlace(name) || Gta.IsFolderName(name)) && sorted ? parent : [.. parent, name];
        return inside.Select(f => (f.Full, Path.Combine([.. named, f.Rel]))).ToList();
    }

    static void Extract(string archive, string dir)
    {
        if (Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using (var zip = ZipFile.OpenRead(archive)) Engine.EnsureSpace(dir, zip.Entries.Sum(e => e.Length));
                ZipFile.ExtractToDirectory(archive, dir);
                return;
            }
            catch (InvalidDataException) { throw new PackException(T("The .zip file is damaged or protected.")); }
        }
        var seven = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
        if (File.Exists(seven))
        {
            psi.FileName = seven;
            foreach (var a in new[] { "x", "-y", "-p", "-bso0", "-bsp0", "-o" + dir, "--", archive }) psi.ArgumentList.Add(a);
        }
        else
        {
            // Windows ships bsdtar, which also reads .rar and .7z.
            psi.FileName = Path.Combine(Environment.SystemDirectory, "tar.exe");
            foreach (var a in new[] { "-xf", archive, "-C", dir }) psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi) ?? throw new PackException(T("Could not extract the file."));
        proc.StandardInput.Close();
        var error = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new PackException(T("Extraction failed (damaged or password-protected file?). ") + error.Trim());
    }

    [GeneratedRegex(@"^platform(-\d+)?$", RegexOptions.IgnoreCase)] private static partial Regex PlatformDir();

    static bool IsPluginMarker(string rel)
    {
        var name = Path.GetFileName(rel).ToLowerInvariant();
        return name is "dxgi.dll" or "d3d11.dll" or "reshade.ini" or "enbseries.ini" or "enblocal.ini"
            || Path.GetExtension(name) is ".asi" or ".addon" or ".addon64";
    }

    static bool IsDocument(string rel) =>
        Path.GetExtension(rel).ToLowerInvariant() is ".txt" or ".md" or ".url" or ".pdf" or ".jpg" or ".jpeg" or ".png" or ".rtf" or ".html" or ".docx";

    /// <summary>
    /// A pack made with Share says itself where each file goes. It may come from anybody, so a file is
    /// still only taken where any other import could put it.
    /// </summary>
    bool Shared(List<(string Full, string Rel)> files, ContentIndex index)
    {
        var notes = files.Where(f => Path.GetFileName(f.Rel).Equals(SharedNote.File, StringComparison.OrdinalIgnoreCase)).ToList();
        if (notes.Count != 1 || new FileInfo(notes[0].Full).Length > 1 << 16) return false;
        SharedNote? note;
        try { note = JsonSerializer.Deserialize<SharedNote>(File.ReadAllText(notes[0].Full)); }
        catch (JsonException) { return false; }
        if (note is not { Format: 1 }) return false;

        var root = Path.GetDirectoryName(notes[0].Rel) is { Length: > 0 } d ? d + "\\" : "";
        foreach (var (full, path) in files.OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase))
        {
            if (full == notes[0].Full) continue;
            var rel = path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path[root.Length..] : "";
            if (rel.Equals("cover.jpg", StringComparison.OrdinalIgnoreCase)) { Cover = full; continue; }
            var cut = rel.IndexOf('\\');
            var (kind, target) = cut < 0 ? ("", "") : (rel[..cut].ToLowerInvariant(), rel[(cut + 1)..]);
            var ok = kind switch { "mods" or "plugins" => true, "citizen" => ContentIndex.IsVisual(target), "gta" => Gta.Accepts(target), _ => false };
            var forbidden = ok && kind == "plugins" && IsForbidden(full);
            if (forbidden) _reasons[path] = ForbiddenWhy;
            if (!ok || forbidden) Ignored.Add(path);
            else if (kind == "citizen" && index.IsOriginal(target, full)) UnchangedCitizen++;
            else Found.Add(new ImportFile(full, kind, FiveMCase(kind, target)));
        }
        if (Found.Count == 0) { Ignored.Clear(); _reasons.Clear(); Cover = null; return false; }
        AddEnbSettings();
        if (note.Name is { } name && name.Trim() is { Length: > 0 and <= 60 } n) SuggestedName = n;
        return true;
    }

    /// <summary>
    /// Path inside the GTA V folder, empty when the file must not go there, null when a folder
    /// called GTA in fact holds FiveM's own folders.
    /// </summary>
    static string? InGta(string[] parts, int at, List<string> pluginRoots)
    {
        var rest = parts[(at + 1)..];
        if (rest[..^1].Any(p => p.Contains("fivem", StringComparison.OrdinalIgnoreCase))) return null;
        if (rest.Length > 1)
        {
            var top = rest[0].ToLowerInvariant();
            if (top is "plugins" or "citizen" || (top == "mods" && !Gta.IsGameLayout(rest[1]))) return null;
        }
        var inside = string.Join('\\', rest);
        if (Gta.Accepts(inside)) return inside;
        // An ENB in its own subfolder, such as "GTA V\Mon ENB\d3d11.dll".
        var root = string.Join('\\', parts[..(at + 1)]);
        var rel = string.Join('\\', parts);
        foreach (var r in pluginRoots.Where(r => r.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) && rel.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            if (r[(root.Length + 1)..].Split('\\')[0].ToLowerInvariant() is "scripts" or "mods" or "update" or "x64" or "common") continue;
            if (Gta.Accepts(rel[(r.Length + 1)..])) return rel[(r.Length + 1)..];
        }
        return "";
    }

    public void Dispose()
    {
        foreach (var t in _temp)
            try { if (Directory.Exists(t)) Files.DeleteDirectory(t); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _temp.Clear();
    }
}
