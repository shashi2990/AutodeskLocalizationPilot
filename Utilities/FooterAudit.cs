using System;
using System.Collections.Generic;
using System.Linq;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record FooterLink(int Index, string Text, string Url, string Title);
public sealed record FooterSnapshot(string Language, string Text, string Copyright,
    IReadOnlyList<FooterLink> Links, bool Present);
public sealed record FooterIssue(string Key, string EnglishText, string TargetText,
    string EnglishUrl, string TargetUrl, string Status, string Category, string Reason);

public static class FooterAudit
{
    public static FooterSnapshot Capture(IWebDriver driver, string language)
    {
        var footer = driver.FindElements(By.CssSelector("footer#athena-footer[role='contentinfo']"))
            .FirstOrDefault(e => e.Displayed);
        if (footer == null)
            return new FooterSnapshot(language, "", "", Array.Empty<FooterLink>(), false);
        var links = footer.FindElements(By.CssSelector("a[href]"))
            .Select((a, index) => new FooterLink(index, a.Text.Trim(),
                a.GetAttribute("href") ?? "", a.GetAttribute("title") ?? ""))
            .ToList();
        var copyright = footer.FindElements(By.CssSelector(".copyright-notice"))
            .FirstOrDefault()?.Text.Trim() ?? "";
        return new FooterSnapshot(language, footer.Text.Trim(), copyright, links, true);
    }

    public static List<FooterIssue> Compare(FooterSnapshot english, FooterSnapshot target)
    {
        var results = new List<FooterIssue>();
        if (!english.Present || !target.Present)
        {
            results.Add(new FooterIssue("footer", "", "", "", "", "FAIL",
                "MISSING_FOOTER", "Footer missing or hidden in one language"));
            return results;
        }
        results.Add(new FooterIssue("copyright", english.Copyright, target.Copyright,
            "", "", string.IsNullOrWhiteSpace(english.Copyright) || string.IsNullOrWhiteSpace(target.Copyright) ? "FAIL" : "PASS",
            "COPYRIGHT", "Copyright presence checked; wording needs translation audit"));
        // Match by destination first: localized footers often add links (e.g. German Impressum),
        // which would shift every later link if links were paired by position.
        var unmatchedTarget = target.Links.ToList();
        var pairs = new List<(FooterLink English, FooterLink? Target, string Method)>();
        foreach (var a in english.Links)
        {
            var key = NormalizeUrl(a.Url);
            var b = key.Length == 0 ? null : unmatchedTarget.FirstOrDefault(t => NormalizeUrl(t.Url) == key);
            var method = "URL";
            if (b == null && !string.IsNullOrWhiteSpace(a.Title))
            {
                b = unmatchedTarget.FirstOrDefault(t => string.Equals(t.Title, a.Title, StringComparison.OrdinalIgnoreCase));
                method = "TITLE";
            }
            if (b != null) unmatchedTarget.Remove(b);
            pairs.Add((a, b, b == null ? "" : method));
        }
        // Whatever is left over on both sides, in the same order, is paired by position.
        var leftoverEnglish = pairs.Where(p => p.Target == null).Select(p => p.English).ToList();
        if (leftoverEnglish.Count > 0 && leftoverEnglish.Count == unmatchedTarget.Count)
        {
            for (int i = 0; i < pairs.Count; i++)
                if (pairs[i].Target == null)
                {
                    pairs[i] = (pairs[i].English, unmatchedTarget[0], "POSITION");
                    unmatchedTarget.RemoveAt(0);
                }
        }
        foreach (var (a, b, method) in pairs)
        {
            if (b == null)
            {
                results.Add(new FooterIssue($"link-{a.Index}", a.Text, "", a.Url, "", "FAIL",
                    "MISSING_LINK", "Source footer link has no target-language counterpart (matched by URL, title, then position)"));
                continue;
            }
            var missing = string.IsNullOrWhiteSpace(a.Url) || string.IsNullOrWhiteSpace(b.Url);
            var invalid = !IsHttpUrl(a.Url) || !IsHttpUrl(b.Url);
            var status = missing || invalid ? "FAIL" : "PASS";
            results.Add(new FooterIssue($"link-{a.Index}", a.Text, b.Text, a.Url, b.Url,
                status, missing ? "MISSING_URL" : invalid ? "INVALID_URL" : "LINK_PRESENT",
                $"Matched by {method}; destination and semantic equivalence require browser/HTTP checks"));
        }
        foreach (var b in unmatchedTarget)
            results.Add(new FooterIssue($"target-link-{b.Index}", "", b.Text, "", b.Url, "REVIEW",
                "TARGET_ONLY_LINK", "Additional target-language footer link; verify it is expected (e.g. German Impressum)"));
        return results;
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static readonly HashSet<string> LocaleSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "enu", "deu", "ita", "en", "de", "it", "en-us", "de-de", "it-it", "en_us", "de_de", "it_it", "de-ch", "de-at", "it-ch"
    };

    /// <summary>Adds the locale path segments of another language (e.g. "fr", "fr-fr", "fra") so its footer URLs match.</summary>
    public static void AddLocaleSegments(LocaleInfo locale)
    {
        lock (LocaleSegments)
            foreach (var s in new[] { locale.Code, locale.Culture, $"{locale.Culture}-{locale.Culture}", $"{locale.Culture}_{locale.Culture}" }
                         .Concat(locale.UrlLocaleSegments ?? Array.Empty<string>()))
                LocaleSegments.Add(s.ToLowerInvariant());
    }

    // Host + path without locale segments, so /en-us/legal and /de-de/legal compare equal.
    internal static string NormalizeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return "";
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => { lock (LocaleSegments) return !LocaleSegments.Contains(s); });
        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        return (host + "/" + string.Join("/", segments)).ToLowerInvariant();
    }
}
