using System.Xml;
using System.Xml.Linq;

namespace PackSwitch.Core;

/// <summary>FiveM's own file list (content_index.xml): tells original files from modded ones.</summary>
public sealed class ContentIndex
{
    readonly Dictionary<string, (long Size, string Hash)> _files = new(StringComparer.OrdinalIgnoreCase);

    public static ContentIndex Load(string fivemApp)
    {
        var path = Path.Combine(fivemApp, "content_index.xml");
        if (!File.Exists(path))
            throw new PackException(T("content_index.xml not found. Start FiveM once, then try again."));
        var index = new ContentIndex();
        try
        {
            foreach (var cache in XDocument.Load(path).Descendants("Cache"))
                foreach (var f in XElement.Parse(cache.Value).Descendants("ContentFile"))
                {
                    var name = (string?)f.Attribute("Name");
                    var hash = (string?)f.Attribute("SHA256Hash");
                    if (name is not null && hash is not null && (long?)f.Attribute("Size") is { } size)
                        index._files[name.Replace('\\', '/')] = (size, hash);
                }
        }
        // FiveM may be writing it right now.
        catch (Exception e) when (e is XmlException or FormatException or OverflowException) { index._files.Clear(); }
        if (index._files.Count == 0) throw new PackException(T("content_index.xml cannot be read."));
        return index;
    }

    /// <summary>
    /// Only these parts of citizen hold visuals. The rest is FiveM's own code. FiveM checks its cache list at
    /// each start: with another version of it, it deletes the file and content_index.xml, then repairs itself.
    /// </summary>
    public static bool IsVisual(string rel)
    {
        if (Path.GetFileName(rel).Equals("gta5_cache_y.dat", StringComparison.OrdinalIgnoreCase)) return false;
        var first = rel.Replace('\\', '/').Split('/')[0].ToLowerInvariant();
        return first is "common" or "platform" || first.StartsWith("platform-");
    }

    // rage-device-five/src/CitizenMount.Shared.cpp, IsPathFiltered.
    static readonly string[] NeverRead = [@"data\levels\gta5\trains.xml", @"data\materials\materials.dat", @"data\relationships.dat", @"data\dlclist.xml", @"data\ai\scenarios.meta", @"data\ai\conditionalanims.meta"];

    /// <summary>FiveM skips these files in citizen on purpose, whatever they contain.</summary>
    public static bool IsNeverRead(string rel) => rel.IndexOf('\\') is > 0 and var i && NeverRead.Contains(rel[(i + 1)..], StringComparer.OrdinalIgnoreCase);

    static string Key(string rel) => "citizen/" + rel.Replace('\\', '/');

    public bool Contains(string rel) => _files.ContainsKey(Key(rel));

    /// <summary>Where FiveM has a visual file of this name, when there is only one such place.</summary>
    public string? PlaceOf(string name)
    {
        var all = _files.Keys.Where(k => k.StartsWith("citizen/", StringComparison.OrdinalIgnoreCase) && k.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase))
            .Select(k => k["citizen/".Length..].Replace('/', '\\')).Where(IsVisual).Take(2).ToList();
        return all.Count == 1 ? all[0] : null;
    }

    public bool IsOriginal(string rel, string file) =>
        _files.TryGetValue(Key(rel), out var e)
        && new FileInfo(file).Length == e.Size
        && Files.Sha256(file).Equals(e.Hash, StringComparison.OrdinalIgnoreCase);
}
