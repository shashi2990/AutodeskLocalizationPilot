using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>One help-site language. <see cref="Code"/> is the help site's locale code (ENU, DEU, ITA, ...).</summary>
public sealed record LocaleInfo(string Code, string Culture, string Name, string NativeName, string TranslatorCode,
    string ExpectedTranslations = "", bool Enabled = true, bool ApprovedTranslationsReviewed = false,
    string[]? EnglishOnlyBooks = null)
{
    /// <summary>How text is normalized before comparing (full-width, CJK spacing/punctuation). Default: as for DEU/ITA.</summary>
    public TextComparison? TextComparison { get; init; }
    /// <summary>Script translated text must contain, e.g. "Han" for Chinese. Text without it counts as left in English.</summary>
    public string ExpectedScript { get; init; } = "";
    /// <summary>Check rendered characters for missing glyphs ("tofu"), U+FFFD and mojibake.</summary>
    public bool CheckGlyphs { get; init; }
    /// <summary>Cross-language layout tolerances for this language (unset values keep the defaults).</summary>
    public LayoutTolerances? Layout { get; init; }
    /// <summary>Overrides for ui-layout-config.json values for this language, e.g. { "AlignmentTolerancePx": 6 }.</summary>
    public Dictionary<string, System.Text.Json.JsonElement>? UiLayout { get; init; }
    /// <summary>Locale path segments this language uses in non-help URLs (footer), e.g. "zh-cn", "zh-hans".</summary>
    public string[]? UrlLocaleSegments { get; init; }

    public TextNormalizer Normalizer => new(TextComparison);

    /// <summary>
    /// Prefix for output files, e.g. "german" → german.json, german-navigation.json (unchanged from the German-only version).
    /// Characters that are awkward in file names are replaced: "Chinese (Simplified)" → "chinese-simplified".
    /// </summary>
    public string FilePrefix => Regex.Replace(Name.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "-").Trim('-');
    public override string ToString() => Code;
}

/// <summary>Per-language layout tolerances (languages.json "Layout"); null keeps the framework default.</summary>
public sealed record LayoutTolerances
{
    public double? PositionTolerancePx { get; init; }
    public double? FontSizeTolerancePx { get; init; }
    public int? ScrollbarTolerancePx { get; init; }
    /// <summary>Flag inline text whose width falls below this fraction of English (0 = off). Review only.</summary>
    public double? ShrinkRatioForReview { get; init; }

    public LayoutSettings Apply(LayoutSettings? baseline = null)
    {
        var b = baseline ?? new LayoutSettings();
        return new LayoutSettings
        {
            PositionTolerancePx = PositionTolerancePx ?? b.PositionTolerancePx,
            FontSizeTolerancePx = FontSizeTolerancePx ?? b.FontSizeTolerancePx,
            OverflowTolerancePx = b.OverflowTolerancePx,
            RequireSameFontWeight = b.RequireSameFontWeight,
            RequireSameTextAlignment = b.RequireSameTextAlignment,
            RequireSameVerticalAlignment = b.RequireSameVerticalAlignment,
            FlagAdditionalWrappingForReview = b.FlagAdditionalWrappingForReview,
            ScrollbarTolerancePx = ScrollbarTolerancePx ?? b.ScrollbarTolerancePx,
            ShrinkRatioForReview = ShrinkRatioForReview ?? b.ShrinkRatioForReview,
        };
    }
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
