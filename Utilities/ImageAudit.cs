using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record ImageItem(int Index, string Path, string Src, string Alt, string Title,
    double Width, double Height, int NaturalWidth, bool Complete, bool Visible);

public sealed record ImageIssue(string Path, string SourceSrc, string TargetSrc, string SourceAlt, string TargetAlt,
    string Status, string Category, string Reason);

/// <summary>
/// Images on a page: they must load in the target language, keep a (translated) alt text, and preferably
/// not come from the source-language folder (an English screenshot may contain text that needs localizing).
/// </summary>
public static class ImageAudit
{
    public static List<ImageItem> Capture(IWebDriver driver)
    {
        const string script = """
            const path = el => { const p = []; for (let n = el; n && n.nodeType === 1 && n !== document.documentElement; n = n.parentElement) {
              let i = 1; for (let s = n.previousElementSibling; s; s = s.previousElementSibling) if (s.tagName === n.tagName) i++;
              p.unshift(n.tagName.toLowerCase() + ':nth-of-type(' + i + ')'); } return p.join('>'); };
            const clean = t => (t || '').replace(/\s+/g, ' ').trim();
            return JSON.stringify([...document.images].map((img, index) => {
              const r = img.getBoundingClientRect(), s = getComputedStyle(img);
              return { Index: index, Path: path(img), Src: img.currentSrc || img.src || '', Alt: clean(img.getAttribute('alt')),
                Title: clean(img.getAttribute('title')), Width: r.width, Height: r.height,
                NaturalWidth: img.naturalWidth, Complete: img.complete,
                Visible: r.width > 0 && r.height > 0 && s.display !== 'none' && s.visibility !== 'hidden' };
            }));
            """;
        var raw = ((IJavaScriptExecutor)driver).ExecuteScript(script)?.ToString();
        return string.IsNullOrWhiteSpace(raw) ? new()
            : JsonSerializer.Deserialize<List<ImageItem>>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
    }

    /// <summary>Broken = finished loading with no pixels. Lazy images that have not started loading are not broken.</summary>
    public static bool IsBroken(ImageItem image) => image.Complete && image.NaturalWidth == 0 && !string.IsNullOrWhiteSpace(image.Src);

    public static List<ImageIssue> Compare(IReadOnlyList<ImageItem> source, IReadOnlyList<ImageItem> target,
        string sourceCode = "ENU", string targetCode = "DEU")
    {
        var issues = new List<ImageIssue>();
        var matched = new HashSet<int>();
        // Pair images by DOM position first, then by file name (locale folder ignored). Never by index:
        // an extra image on one page would shift every later pair.
        var pairs = new Dictionary<int, ImageItem>();
        foreach (var t in target)
        {
            var s = source.FirstOrDefault(x => !matched.Contains(x.Index) && x.Path == t.Path);
            if (s != null) { matched.Add(s.Index); pairs[t.Index] = s; }
        }
        foreach (var t in target.Where(t => !pairs.ContainsKey(t.Index)))
        {
            var key = FileKey(t.Src, sourceCode, targetCode);
            var s = key.Length == 0 ? null : source.FirstOrDefault(x => !matched.Contains(x.Index) && FileKey(x.Src, sourceCode, targetCode) == key);
            if (s != null) { matched.Add(s.Index); pairs[t.Index] = s; }
        }
        foreach (var t in target)
        {
            var s = pairs.TryGetValue(t.Index, out var p) ? p : null;
            string status, category, reason;
            if (IsBroken(t) && s != null && !IsBroken(s) && t.Visible)
            { status = "FAIL"; category = "BROKEN_IMAGE"; reason = $"{targetCode} image does not load ({sourceCode} image does): {t.Src}"; }
            else if (IsBroken(t) && s == null)
            { status = "REVIEW"; category = "BROKEN_TARGET_ONLY_IMAGE"; reason = $"{targetCode} image without a {sourceCode} counterpart does not load: {t.Src}"; }
            else if (IsBroken(t) && !t.Visible)
            { status = "REVIEW"; category = "BROKEN_HIDDEN_IMAGE"; reason = $"Hidden {targetCode} image does not load: {t.Src}"; }
            else if (IsBroken(t))
            { status = "REVIEW"; category = "COMMON_BROKEN_IMAGE"; reason = $"Image does not load in {sourceCode} or {targetCode}: {t.Src}"; }
            else if (s != null && HasWords(s.Alt) && string.IsNullOrWhiteSpace(t.Alt))
            { status = "FAIL"; category = "MISSING_ALT_TEXT"; reason = $"{sourceCode} alt text '{s.Alt}' has no {targetCode} alt text"; }
            else if (s != null && HasWords(s.Alt) && string.Equals(s.Alt, t.Alt, StringComparison.Ordinal))
            { status = "REVIEW"; category = "UNTRANSLATED_ALT_TEXT"; reason = $"Alt text identical to {sourceCode}: '{t.Alt}'"; }
            else if (LanguageSettings.HasLocale(t.Src, sourceCode))
            { status = "REVIEW"; category = "SOURCE_LANGUAGE_IMAGE"; reason = $"{targetCode} page shows the {sourceCode} image (check it has no text to translate): {t.Src}"; }
            else
            { status = "PASS"; category = "OK"; reason = "Image loads; alt text present and localized"; }
            issues.Add(new ImageIssue(t.Path, s?.Src ?? "", t.Src, s?.Alt ?? "", t.Alt, status, category, reason));
        }
        foreach (var s in source.Where(s => !matched.Contains(s.Index) && s.Visible))
            issues.Add(new ImageIssue(s.Path, s.Src, "", s.Alt, "", "REVIEW", "SOURCE_ONLY_IMAGE",
                $"{sourceCode} image has no {targetCode} counterpart"));
        return issues;
    }

    /// <summary>Image identity across languages: host + path with the locale folder replaced.</summary>
    private static string FileKey(string src, string sourceCode, string targetCode)
    {
        if (!Uri.TryCreate(src, UriKind.Absolute, out var uri)) return "";
        var path = LanguageSettings.Localize(uri.AbsolutePath, targetCode, "{locale}");
        path = LanguageSettings.Localize(path, sourceCode, "{locale}");
        return (uri.Host + path).ToLowerInvariant();
    }

    // Alt text worth translating: at least one word of 3+ letters (not "logo.png" or "x").
    private static bool HasWords(string text) =>
        !string.IsNullOrWhiteSpace(text) && System.Text.RegularExpressions.Regex.IsMatch(text, @"\p{L}{3,}") &&
        !System.Text.RegularExpressions.Regex.IsMatch(text, @"\.(png|jpe?g|gif|svg|webp)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
