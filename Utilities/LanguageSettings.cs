using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>One help-site language. <see cref="Code"/> is the help site's locale code (ENU, DEU, ITA, ...).</summary>
public sealed record LocaleInfo(string Code, string Culture, string Name, string NativeName, string TranslatorCode,
    string ExpectedTranslations = "", bool Enabled = true, bool ApprovedTranslationsReviewed = false,
    string[]? EnglishOnlyBooks = null)
{
    /// <summary>
    /// Prefix for output files, e.g. "german" → german.json, german-navigation.json (unchanged from the German-only version).
    /// Characters that are awkward in file names are replaced: "Chinese (Simplified)" → "chinese-simplified".
    /// </summary>
    public string FilePrefix => Regex.Replace(Name.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "-").Trim('-');
    public override string ToString() => Code;
}

/// <summary>Languages to validate, read from languages.json. Adding a language is a configuration change only.</summary>
public sealed class LanguageSettings
{
    public string BaseUrl { get; set; } = "https://help.autodesk.com/";
    public string Product { get; set; } = "ACD";
    public string Year { get; set; } = "2027";
    public LocaleInfo Source { get; set; } = new("ENU", "en", "English", "English (US)", "en");
    public List<LocaleInfo> Targets { get; set; } = new();

    /// <summary>Used when languages.json is missing: the original English → German pilot.</summary>
    public static LanguageSettings Default => new()
    {
        Targets = { new LocaleInfo("DEU", "de", "German", "Deutsch", "de", "TestData/de-DE.json", ApprovedTranslationsReviewed: true) }
    };

    public static LanguageSettings Load(string path)
    {
        if (!File.Exists(path)) return Default;
        var settings = JsonSerializer.Deserialize<LanguageSettings>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip })
            ?? throw new InvalidOperationException($"Cannot read {path}");
        if (settings.Targets.Count == 0) throw new InvalidOperationException($"{path} lists no target languages");
        var duplicate = settings.Targets.GroupBy(t => t.Code, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new InvalidOperationException($"{path} lists language {duplicate.Key} twice");
        return settings;
    }

    /// <summary>
    /// Languages for this run. <paramref name="filter"/> is the LANGUAGES environment variable:
    /// empty = all Enabled targets; "all" = every target; "DEU,ITA" = those codes (unknown codes are an error).
    /// </summary>
    public IReadOnlyList<LocaleInfo> Selected(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return Targets.Where(t => t.Enabled).ToList();
        if (filter.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return Targets.ToList();
        var codes = filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unknown = codes.Where(c => !Targets.Any(t => t.Code.Equals(c, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException($"LANGUAGES contains unknown code(s) {string.Join(", ", unknown)}; " +
                $"configured: {string.Join(", ", Targets.Select(t => t.Code))}");
        return Targets.Where(t => codes.Contains(t.Code, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public string HomeUrl(LocaleInfo locale) => $"{BaseUrl.TrimEnd('/')}/view/{Product}/{Year}/{locale.Code}/";

    /// <summary>Swaps the locale segment of a help URL: /cloudhelp/2027/ENU/... → /cloudhelp/2027/ITA/...</summary>
    public static string Localize(string url, string fromCode, string toCode) =>
        Regex.Replace(url ?? "", $"(?i)/{Regex.Escape(fromCode)}(?=/|$|\\?)", "/" + toCode);

    /// <summary>True when the URL path contains the given locale segment.</summary>
    public static bool HasLocale(string url, string code) =>
        Regex.IsMatch(url ?? "", $"(?i)/{Regex.Escape(code)}(/|$|\\?)");
}
