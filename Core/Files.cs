using System.Security.Cryptography;

namespace PackSwitch.Core;

public class PackException(string message) : Exception(message);

/// <summary>FiveM holds a setup that belongs to no pack yet: it must be named before switching.</summary>
public sealed class UnsavedSetupException() : PackException(T("The current setup is not saved as a pack yet."));

public static class Files
{
    static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public static IEnumerable<string> All(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", Recursive) : [];

    /// <summary>Any file or link at all. Used before deleting a folder that should be empty.</summary>
    public static bool HasFiles(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir, "*",
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
            .Any(p => { var a = File.GetAttributes(p); return !a.HasFlag(FileAttributes.Directory) || a.HasFlag(FileAttributes.ReparsePoint); });

    public static void Move(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }

    public static void DeleteFile(string path)
    {
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    public static void DeleteDirectory(string dir)
    {
        foreach (var f in All(dir))
            if (File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    public static string Sha256(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    public static bool Same(string a, string b) =>
        new FileInfo(a).Length == new FileInfo(b).Length && Sha256(a) == Sha256(b);

    /// <summary>Same content, for files and folders. An untouched copy keeps its date, which avoids reading large files.</summary>
    public static bool SameAny(string a, string b)
    {
        if (File.Exists(a) && File.Exists(b))
            return new FileInfo(a).Length == new FileInfo(b).Length && (File.GetLastWriteTimeUtc(a) == File.GetLastWriteTimeUtc(b) || Same(a, b));
        if (!Directory.Exists(a) || !Directory.Exists(b)) return false;
        var left = All(a).Select(f => Path.GetRelativePath(a, f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return left.SetEquals(All(b).Select(f => Path.GetRelativePath(b, f))) && left.All(r => SameAny(Path.Combine(a, r), Path.Combine(b, r)));
    }

    public static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length : Measure(path).Bytes;

    public static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in All(src))
        {
            var to = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
    }

    public static (int Count, long Bytes) Measure(string dir)
    {
        var n = 0; long size = 0;
        foreach (var f in All(dir)) { n++; size += new FileInfo(f).Length; }
        return (n, size);
    }

    public static string FormatSize(long b) => b switch
    {
        >= 1L << 30 => string.Create(Culture, $"{b / (double)(1L << 30):0.0} {T("GB")}"),
        >= 1L << 20 => $"{b / (double)(1L << 20):0} {T("MB")}",
        _ => $"{Math.Max(1, b / 1024)} {T("KB")}",
    };
}
