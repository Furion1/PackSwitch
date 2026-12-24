using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace PackSwitch.Core;

/// <summary>
/// The code is written in English. Every other language is one file in Core/Lang, keyed by the English text.
/// Keys starting with # are nouns that follow a number, with their plural forms separated by |.
/// </summary>
public static class Lang
{
    public static readonly (string Code, string Name)[] All =
    [
        ("en", "English"), ("fr", "Français"), ("es", "Español"), ("de", "Deutsch"), ("pt", "Português (Brasil)"), ("it", "Italiano"),
        ("nl", "Nederlands"), ("sv", "Svenska"), ("pl", "Polski"), ("cs", "Čeština"), ("ro", "Română"), ("hu", "Magyar"),
        ("tr", "Türkçe"), ("ru", "Русский"), ("zh", "简体中文"), ("ja", "日本語"),
    ];

    static Dictionary<string, string> _texts = [];

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static string Current { get; private set; } = "en";

    /// <summary>Language of this Windows when the app has it, English otherwise.</summary>
    public static readonly string OfWindows = Known(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? "en";

    static string? Known(string code) => All.Any(l => l.Code == code) ? code : null;

    /// <summary>Also sets how dates and numbers are written.</summary>
    public static void Use(string code)
    {
        Current = Known(code) ?? "en";
        _texts = Load(Current);
        Culture = CultureInfo.GetCultureInfo(Current switch { "en" => "en-US", "pt" => "pt-BR", "zh" => "zh-CN", _ => Current });
    }

    public static Dictionary<string, string> Load(string code)
    {
        if (code == "en") return [];
        using var file = typeof(Lang).Assembly.GetManifestResourceStream($"Lang.{code}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(file)!;
    }

    public static string T(string english) => _texts.GetValueOrDefault(english, english);

    /// <summary>T($"Back to {name}") looks up "Back to {0}", so each language can put the name where it belongs.</summary>
    public static string T(Phrase english) => string.Format(Culture, T(english.Key), english.Values);

    /// <summary>A count with its noun, such as "3 files".</summary>
    public static string Many(int n, string noun)
    {
        if (!_texts.TryGetValue("#" + noun, out var forms)) return $"{n} {noun}{(n == 1 ? "" : "s")}";
        var f = forms.Split('|');
        return $"{n} {f[Math.Min(f.Length - 1, Form(n))]}";
    }

    static int Form(int n) => Current switch
    {
        "fr" or "pt" => n > 1 ? 1 : 0,
        "ru" => n % 10 == 1 && n % 100 != 11 ? 0 : n % 10 is >= 2 and <= 4 && (n % 100 is < 12 or > 14) ? 1 : 2,
        "pl" => n == 1 ? 0 : n % 10 is >= 2 and <= 4 && (n % 100 is < 12 or > 14) ? 1 : 2,
        "cs" => n == 1 ? 0 : n is >= 2 and <= 4 ? 1 : 2,
        "ro" => n == 1 ? 0 : n == 0 || n % 100 is >= 1 and <= 19 ? 1 : 2,
        _ => n == 1 ? 0 : 1,
    };
}

[InterpolatedStringHandler]
public readonly struct Phrase(int literalLength, int formattedCount)
{
    readonly StringBuilder _key = new(literalLength + formattedCount * 3);
    readonly List<object?> _values = new(formattedCount);

    public string Key => _key.ToString();
    public object?[] Values => [.. _values];

    public void AppendLiteral(string s) => _key.Append(s);
    public void AppendFormatted<T>(T value) { _key.Append('{').Append(_values.Count).Append('}'); _values.Add(value); }
}
