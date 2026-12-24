using System.Text;
using System.Text.Json;

namespace PackSwitch.Core;

/// <summary>
/// Journaled file operations. Each operation is written to disk before it runs, so a failure
/// or a power cut can be undone, now or at the next start.
/// </summary>
public sealed class Transaction : IDisposable
{
    sealed record Entry(string Op, string? Src, string? Dst, int N);

    readonly string _library;
    readonly FileStream _log;
    int _count;
    int _temp;
    // Keeps what this transaction sets aside apart from what an earlier one could not delete.
    readonly string _id = Guid.NewGuid().ToString("N")[..6];
    bool _finished;

    /// <summary>Test hook: called after logging and before running each operation.</summary>
    public static readonly AsyncLocal<Action<string>?> Hook = new();
    /// <summary>Test hook: simulates the process dying, so nothing is rolled back.</summary>
    public sealed class SimulatedCrash : Exception { }
    bool _crashed;

    static string JournalPath(string library) => Path.Combine(library, "_journal.jsonl");
    static string TempPath(string library) => Path.Combine(library, "_tmp");

    public Transaction(string library)
    {
        _library = library;
        // Only happens when a file stayed locked during an earlier cleanup.
        if (Recover(library)) throw new PackException(T("An interrupted operation was just undone. Try again."));
        _log = new FileStream(JournalPath(library), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    static void Append(FileStream log, Entry e)
    {
        log.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e) + "\n"));
        log.Flush(true);
    }

    void Run(string op, string? src, string? dst, Action action)
    {
        Append(_log, new Entry(op, src, dst, _count++));
        try
        {
            Hook.Value?.Invoke(op);
            action();
        }
        catch (SimulatedCrash) { _crashed = true; throw; }
    }

    public void Move(string src, string dst)
    {
        if (Files.Exists(dst)) throw new PackException(T($"Already exists: {dst}"));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Run("move", src, dst, () => Files.Move(src, dst));
    }

    public void Copy(string src, string dst)
    {
        if (Files.Exists(dst)) throw new PackException(T($"Already exists: {dst}"));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Run("create", null, dst, () => Files.Copy(src, dst));
    }

    /// <summary>Copies a file or a whole folder.</summary>
    public void CopyAny(string src, string dst)
    {
        if (File.Exists(src)) { Copy(src, dst); return; }
        if (Files.Exists(dst)) throw new PackException(T($"Already exists: {dst}"));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Run("createdir", null, dst, () => Files.CopyDirectory(src, dst));
    }

    readonly Dictionary<string, string> _areas = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files under this folder are set aside in their own temporary folder: it can be on another drive.</summary>
    public void UseArea(string root, string temp)
    {
        if (_areas.ContainsKey(root)) return;
        Append(_log, new Entry("area", null, temp, _count++));
        _areas[root] = temp;
    }

    string TempFor(string path) =>
        _areas.FirstOrDefault(a => path.StartsWith(a.Key.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).Value ?? TempPath(_library);

    public void MakeDirectory(string dir) =>
        Run("mkdir", null, dir, () => Directory.CreateDirectory(dir));

    /// <summary>Sets a file or folder aside. It is only deleted once everything succeeded.</summary>
    public void Discard(string path) =>
        Move(path, Path.Combine(TempFor(path), $"{_id}-{_temp++}", Path.GetFileName(path)));

    public void WriteText(string path, string text)
    {
        if (File.Exists(path)) Discard(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Run("create", null, path, () => Files.WriteText(path, text));
    }

    public void Commit()
    {
        Append(_log, new Entry("commit", null, null, _count));
        _finished = true;
        _log.Dispose();
        try { Recover(_library); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_finished) return;
        _finished = true;
        _log.Dispose();
        if (!_crashed) Recover(_library);
    }

    /// <summary>Finishes or undoes an interrupted operation. Returns true if something was undone.</summary>
    public static bool Recover(string library)
    {
        var journal = JournalPath(library);
        if (!File.Exists(journal))
        {
            // Without a journal, this can only hold leftovers that were in use at the time.
            Files.TryDeleteDirectory(TempPath(library));
            return false;
        }

        var entries = new List<Entry>();
        var undone = new HashSet<int>();
        var temps = new List<string> { TempPath(library) };
        var committed = false;
        foreach (var line in File.ReadAllLines(journal))
        {
            Entry? e;
            // A torn line means its operation never started.
            try { e = JsonSerializer.Deserialize<Entry>(line); } catch (JsonException) { continue; }
            if (e is null) continue;
            if (e.Op == "commit") committed = true;
            else if (e.Op == "undone") undone.Add(e.N);
            else if (e.Op == "area") temps.Add(e.Dst!);
            else entries.Add(e);
        }

        var missing = entries.SelectMany(e => new[] { e.Src, e.Dst }).Concat(temps).OfType<string>().Select(Path.GetPathRoot).FirstOrDefault(r => !Directory.Exists(r));
        if (missing is not null) throw new PackException(T($"A pack switch was interrupted and drive {missing} is not connected. Connect it, then restart the app."));

        if (!committed)
        {
            using var log = new FileStream(journal, FileMode.Append, FileAccess.Write, FileShare.Read);
            log.Write("\n"u8);
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var e = entries[i];
                if (undone.Contains(e.N)) continue;
                Hook.Value?.Invoke("undo");
                Undo(e);
                // Recorded so that a second recovery never repeats an undo.
                Append(log, new Entry("undone", null, null, e.N));
            }
        }

        foreach (var temp in temps.Where(Directory.Exists))
        {
            // The switch is done: old versions that are still in use must not block the next one.
            if (committed) Files.TryDeleteDirectory(temp);
            else if (!Files.HasFiles(temp)) Files.DeleteDirectory(temp);
            else Directory.Move(temp, Path.Combine(Path.GetDirectoryName(temp)!, "_recuperation-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
        }
        File.Delete(journal);
        return !committed && entries.Count > 0;
    }

    static void Undo(Entry e)
    {
        switch (e.Op)
        {
            case "move":
                if (!Files.Exists(e.Dst!)) return;
                if (Directory.Exists(e.Src!) && !Files.HasFiles(e.Src!)) Files.DeleteDirectory(e.Src!);
                if (Files.Exists(e.Src!)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(e.Src!)!);
                Files.Move(e.Dst!, e.Src!);
                break;
            case "create":
                if (File.Exists(e.Dst!)) Files.DeleteFile(e.Dst!);
                break;
            case "createdir":
                if (Directory.Exists(e.Dst!)) Files.DeleteDirectory(e.Dst!);
                break;
            case "mkdir":
                if (Directory.Exists(e.Dst!) && !Files.HasFiles(e.Dst!)) Files.DeleteDirectory(e.Dst!);
                break;
        }
    }
}
