using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PackSwitch.Core;

/// <summary>Note inside a shared file. With it, the other side sorts nothing: the folders are already the right ones.</summary>
public sealed record SharedNote(int Format, string Name)
{
    public const string File = "packswitch.json";
}

public sealed partial class Engine
{
    static readonly string[] Private = [".log", ".dmp", ".tmp"];
    static readonly string[] Text = [".ini", ".cfg", ".txt", ".json", ".xml", ".bak", ".config", ".toml", ".yml"];

    /// <summary>Writes the pack, its name and its picture into one .zip that PackSwitch imports as is.</summary>
    /// <param name="home">User folder whose path must not leave this PC.</param>
    public void Share(string name, string file, bool sound = true, bool gta = true, IProgress<double>? progress = null, string? home = null)
    {
        lock (_gate)
        {
            EnsurePack(name);
            home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var jobs = FilesOf(name, false).Where(j =>
            {
                var gtaRel = j.Key.StartsWith("gta\\", StringComparison.OrdinalIgnoreCase) ? j.Key[4..] : null;
                if (gtaRel is not null && !(Core.Gta.IsSound(gtaRel) ? sound : gta)) return false;
                return !Private.Contains(Path.GetExtension(j.Key).ToLowerInvariant()) && !j.Key.Split('\\').Contains("enbcache", StringComparer.OrdinalIgnoreCase);
            }).ToList();
            if (jobs.Count == 0) throw new PackException(T("No pack files found."));
            var total = jobs.Sum(j => new FileInfo(j.Value).Length);
            var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
            if (!folder.StartsWith(@"\\")) EnsureSpace(folder, total);

            // The finished file only appears once it is complete.
            var part = file + ".part";
            try
            {
                using (var zip = new ZipArchive(File.Create(part), ZipArchiveMode.Create))
                {
                    using (var note = zip.CreateEntry(SharedNote.File).Open()) JsonSerializer.Serialize(note, new SharedNote(1, name), Json);
                    long done = 0;
                    var buffer = new byte[1 << 20];
                    foreach (var (rel, src) in jobs)
                    {
                        // Game archives are already compressed: trying again only takes time.
                        var packed = Path.GetExtension(rel).ToLowerInvariant() is ".rpf" or ".jpg" or ".png";
                        var entry = zip.CreateEntry(rel.Replace('\\', '/'), packed ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                        using var output = entry.Open();
                        using var input = Cleaned(src, home) ?? File.Open(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        for (int n; (n = input.Read(buffer)) > 0;)
                        {
                            output.Write(buffer, 0, n);
                            done += n;
                            progress?.Report(Math.Min(1, done / (double)Math.Max(1, total)));
                        }
                    }
                }
                File.Move(part, file, true);
            }
            catch { if (File.Exists(part)) File.Delete(part); throw; }
        }
    }

    /// <summary>The text file without the path of the user's folder, which holds their Windows name. Null when there is nothing to remove.</summary>
    Stream? Cleaned(string file, string home)
    {
        if (!Text.Contains(Path.GetExtension(file).ToLowerInvariant()) || new FileInfo(file).Length > 8 << 20) return null;
        var bytes = File.ReadAllBytes(file);
        // One byte per character keeps every other byte of the file as it is, whatever its encoding.
        var wide = bytes is [0xFF, 0xFE, ..];
        var encoding = wide ? Encoding.Unicode : Encoding.Latin1;
        var text = encoding.GetString(bytes);
        string Seen(string path) => wide ? path : Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(path));
        string Slashes(string path) => string.Join(@"(?:\\{1,2}|/)", Seen(path).Split('\\').Select(Regex.Escape));

        var clean = text;
        // ReShade makes its own folder for temporary files when none is written.
        clean = Regex.Replace(clean, $@"^[^\r\n=]*=\s*{Slashes(home)}(?:\\{{1,2}}|/)AppData(?:\\{{1,2}}|/)Local(?:\\{{1,2}}|/)Temp\b[^\r\n]*(?:\r?\n|$)", "", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        clean = Regex.Replace(clean, Slashes(Live("plugins")) + @"(?=\\|/)", ".", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, Slashes(home) + @"(?![\w-])", m => Path.GetPathRoot(home)!.TrimEnd('\\') + (m.Value.Contains('/') ? "/Users/Public" : m.Value.Contains(@"\\") ? @"\\Users\\Public" : @"\Users\Public"), RegexOptions.IgnoreCase);
        return clean == text ? null : new MemoryStream(encoding.GetBytes(clean));
    }
}
