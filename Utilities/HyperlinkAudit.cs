using System.Net;
using System.Text;
using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record HyperlinkItem(string Text, string Context, string Path, string Href, string RawHref, string PageUrl, string Language, int Index);
public sealed record HyperlinkCheck(string Url, string Status, int? HttpStatus, string FinalUrl, string Reason);
public sealed record HyperlinkResult(string EnglishText, string TargetText, string EnglishUrl, string TargetUrl, string Language, string EnglishHttpStatus, string TargetHttpStatus, string Status, string Category, string Reason, string EnglishPath, string TargetPath);

public static class HyperlinkAudit
{
    public static List<HyperlinkItem> Capture(IWebDriver driver, string language)
    {
        const string script = """
        const items=[];
        function path(el){
          const p=[];
          while(el && el.nodeType===1 && el!==document.documentElement){
            let n=1,s=el.previousElementSibling;
            while(s){if(s.tagName===el.tagName)n++;s=s.previousElementSibling;}
            p.unshift(el.tagName.toLowerCase()+':nth-of-type('+n+')');el=el.parentElement;
          }
          return p.join('>');
        }
        for(const a of document.querySelectorAll('a[href], area[href]')){
          const st=getComputedStyle(a),r=a.getBoundingClientRect();
          if(st.display==='none'||st.visibility==='hidden'||r.width===0||r.height===0)continue;
          const raw=a.getAttribute('href')||'';
          const text=(a.innerText||a.getAttribute('aria-label')||a.getAttribute('title')||a.textContent||'').trim().replace(/\s+/g,' ');
          const context=(a.closest('li,p,h1,h2,h3,h4,td,th')?.innerText||a.parentElement?.innerText||text).trim().replace(/\s+/g,' ').slice(0,500);
          items.push({Text:text,Context:context,Path:path(a),Href:a.href||'',RawHref:raw,PageUrl:location.href,Language:arguments[0],Index:items.length});
        }
        return JSON.stringify(items);
        """;
        var json = ((IJavaScriptExecutor)driver).ExecuteScript(script, language)?.ToString() ?? "[]";
        return JsonSerializer.Deserialize<List<HyperlinkItem>>(json) ?? new();
    }

    public static async Task<Dictionary<string, HyperlinkCheck>> CheckUrlsAsync(
        IEnumerable<HyperlinkItem> links, int maxConcurrency = 6, int timeoutSeconds = 15)
    {
        var urls = links.Select(x => x.Href).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).ToList(); // URL paths are case-sensitive
        return await CheckUrlsAsync(urls, maxConcurrency, timeoutSeconds);
    }

    /// <summary>
    /// HTTP-checks URLs. A URL is requested once even if it appears with different #fragments
    /// (the fragment is never sent to the server), and every original URL gets the result.
    /// </summary>
    public static async Task<Dictionary<string, HyperlinkCheck>> CheckUrlsAsync(
        IReadOnlyCollection<string> allUrls, int maxConcurrency = 6, int timeoutSeconds = 15)
    {
        var byResource = allUrls.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal)
            .GroupBy(WithoutFragment, StringComparer.Ordinal).ToList();
        var urls = byResource.Select(g => g.Key).ToList();
        using var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8, UseCookies = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AutodeskLocalizationPilot/1.0");
        using var gate = new SemaphoreSlim(maxConcurrency);
        var tasks = urls.Select(async url =>
        {
            await gate.WaitAsync();
            try { return (url, check: await CheckOneAsync(client, url)); }
            finally { gate.Release(); }
        });
        var checkedUrls = (await Task.WhenAll(tasks)).ToDictionary(x => x.url, x => x.check, StringComparer.Ordinal);
        var result = new Dictionary<string, HyperlinkCheck>(StringComparer.Ordinal);
        foreach (var group in byResource)
            foreach (var original in group)
                result[original] = checkedUrls[group.Key] with { Url = original };
        return result;
    }

    internal static string WithoutFragment(string url)
    {
        var hash = url.IndexOf('#');
        return hash < 0 ? url : url[..hash];
    }

    /// <summary>
    /// A 404/410 from Autodesk's help server for a static help file is definitive: no browser
    /// re-check is needed (that re-check exists for sites that block bots or need scripts).
    /// </summary>
    public static bool IsDefinitiveHelp404(HyperlinkResult result) =>
        result.Status == "FAIL" && result.Category is "LOCALIZATION_BROKEN_LINK" or "COMMON_LINK_ISSUE" &&
        result.TargetHttpStatus is "404" or "410" &&
        Uri.TryCreate(result.TargetUrl, UriKind.Absolute, out var uri) &&
        uri.Host.Equals("help.autodesk.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith("/cloudhelp/", StringComparison.OrdinalIgnoreCase);

    private static async Task<HyperlinkCheck> CheckOneAsync(HttpClient client, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return new(url, "FAIL", null, "", "Invalid absolute URL");
        if (uri.Scheme is not ("http" or "https"))
            return new(url, "SKIP", null, url, $"Non-HTTP scheme: {uri.Scheme}");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            int code = (int)response.StatusCode;
            var final = response.RequestMessage?.RequestUri?.ToString() ?? url;
            if (code is >= 200 and < 400)
                return new(url, "PASS", code, final, final != url ? "Redirected successfully" : "HTTP success");
            if (code is 401 or 403 or 429)
                return new(url, "SKIP", code, final, "Access restricted or rate-limited; authorized/manual verification required");
            return new(url, "FAIL", code, final, $"HTTP {code}");
        }
        catch (TaskCanceledException) { return new(url, "SKIP", null, "", "Timeout; browser verification required"); }
        catch (HttpRequestException ex) { return new(url, "SKIP", null, "", "Network/TLS failure: " + ex.Message); }
        catch (Exception ex) { return new(url, "SKIP", null, "", "Unable to validate: " + ex.Message); }
    }

    public static List<HyperlinkResult> Compare(
        List<HyperlinkItem> english, List<HyperlinkItem> target,
        Dictionary<string, HyperlinkCheck> checks, string targetLanguage,
        string sourceLocale = "ENU", string targetLocale = "DEU")
    {
        var results = new List<HyperlinkResult>();
        var used = new HashSet<int>();
        foreach (var en in english)
        {
            // Prefer same DOM position, but only when the corresponding anchor is unique.
            var candidates = target.Where(t => !used.Contains(t.Index) && t.Path == en.Path).ToList();
            HyperlinkItem? de = candidates.Count == 1 ? candidates[0] : null;
            if (de == null)
            {
                // Exact same URL or localized URL is a strong fallback signal.
                var expected = Localize(en.Href, sourceLocale, targetLocale);
                candidates = target.Where(t => !used.Contains(t.Index) &&
                    (SameUrl(t.Href, expected) || SameUrl(t.Href, en.Href))).ToList();
                if (candidates.Count == 1) de = candidates[0];
            }
            if (de != null) used.Add(de.Index);
            checks.TryGetValue(en.Href, out var ec);
            HyperlinkCheck? tc = null;
            if (de != null) checks.TryGetValue(de.Href, out tc);
            var eStatus = ec?.Status ?? "SKIP";
            var tStatus = tc?.Status ?? "SKIP";
            string status, category, reason;
            if (de == null)
            {
                // DOM-path/URL matching is heuristic (INTEGRATION.md): an unmatched anchor is
                // a review item, not proof that the localized page lost a link.
                status = "SKIP"; category = "LOCALIZATION_MISSING_LINK_REVIEW";
                reason = "No reliable matching target-language anchor found; inspect DOM differences";
            }
            else if (eStatus == "FAIL" && tStatus == "FAIL")
            {
                status = "FAIL"; category = "COMMON_LINK_ISSUE";
                reason = "Both English and target links failed HTTP validation";
            }
            else if (eStatus == "PASS" && tStatus == "FAIL")
            {
                status = "FAIL"; category = "LOCALIZATION_BROKEN_LINK";
                reason = "English link works but target-language link fails";
            }
            else if (eStatus == "SKIP" || tStatus == "SKIP")
            {
                bool restricted = ec?.HttpStatus is 401 or 403 || tc?.HttpStatus is 401 or 403;
                bool throttled = ec?.HttpStatus == 429 || tc?.HttpStatus == 429;
                status = "SKIP";
                category = restricted ? "ACCESS_RESTRICTED_REVIEW" : throttled ? "RATE_LIMIT_REVIEW" : "INCONCLUSIVE";
                reason = restricted ? "One or both endpoints require authorized verification"
                    : throttled ? "Rate-limited endpoint; retry in an approved later run"
                    : "One or both endpoints require browser/manual verification";
            }
            else if (eStatus == "FAIL")
            {
                status = "FAIL"; category = "SOURCE_LINK_ISSUE";
                reason = "English link failed; target link works";
            }
            else if (LocaleMismatch(en.Href, de!.Href, sourceLocale, targetLocale) ||
                     (tc != null && LocaleMismatch(en.Href, tc.FinalUrl, sourceLocale, targetLocale)))
            {
                status = "FAIL"; category = "LOCALIZATION_WRONG_LOCALE";
                reason = "Target-language link points or redirects to the source-language locale";
            }
            else if (!DestinationMatches(en.Href, de!.Href, sourceLocale, targetLocale))
            {
                status = "SKIP"; category = "DESTINATION_REVIEW";
                reason = "Links respond but destinations differ; confirm approved locale mapping";
            }
            else
            {
                status = "PASS"; category = "MATCHED";
                reason = "Both links respond and destination mapping matches";
            }
            results.Add(new(en.Text, de?.Text ?? "", en.Href, de?.Href ?? "", targetLanguage,
                ec?.HttpStatus?.ToString() ?? "", tc?.HttpStatus?.ToString() ?? "",
                status, category, reason + $"; English: {ec?.Reason}; Target: {tc?.Reason}",
                en.Path, de?.Path ?? ""));
        }
        foreach (var de in target.Where(x => !used.Contains(x.Index)))
        {
            checks.TryGetValue(de.Href, out var tc);
            results.Add(new("", de.Text, "", de.Href, targetLanguage, "",
                tc?.HttpStatus?.ToString() ?? "", "SKIP", "TARGET_ONLY_LINK",
                "Additional target-language link; verify expected content", "", de.Path));
        }
        return results;
    }

    /// <summary>HTTP categories where a browser re-check can confirm or clear the failure.</summary>
    public static bool NeedsBrowserVerification(HyperlinkResult result) =>
        result.Status == "FAIL" && result.Category is "COMMON_LINK_ISSUE" or "LOCALIZATION_BROKEN_LINK" or "SOURCE_LINK_ISSUE";

    /// <summary>
    /// Failures that are not about reachability, so a browser re-check cannot clear them
    /// (a target-language link that still points at the source locale loads fine but is still wrong).
    /// </summary>
    public static bool IsConfirmedWithoutBrowser(HyperlinkResult result) =>
        result.Status == "FAIL" && result.Category == "LOCALIZATION_WRONG_LOCALE";

    /// <summary>Combines the browser verdicts for the English and target URLs.</summary>
    public static (string Status, string Category) CombineBrowser(string englishBrowser, string targetBrowser) =>
        (englishBrowser, targetBrowser) switch
        {
            ("PASS", "PASS") => ("PASS", "HTTP_FALSE_POSITIVE"),
            ("PASS", "FAIL") => ("FAIL", "LOCALIZATION_DEFECT"),
            ("FAIL", "FAIL") => ("FAIL", "COMMON_LINK_ISSUE"),
            _ => ("SKIP", "BROWSER_REVIEW_REQUIRED")
        };

    private static bool SameUrl(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static string Localize(string url, string source, string target)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var path = uri.AbsolutePath;
        var segments = path.Split('/');
        for (int i = 0; i < segments.Length; i++)
            if (segments[i].Equals(source, StringComparison.OrdinalIgnoreCase)) segments[i] = target;
        var builder = new UriBuilder(uri) { Path = string.Join("/", segments) };
        return builder.Uri.ToString();
    }
    private static bool DestinationMatches(string english, string target, string source, string locale)
    {
        if (SameUrl(english, target) || SameUrl(Localize(english, source, locale), target)) return true;
        if (!Uri.TryCreate(english, UriKind.Absolute, out var e) || !Uri.TryCreate(target, UriKind.Absolute, out var t)) return false;
        // Cross-domain external destinations are not automatically assumed equivalent.
        return e.Host.Equals(t.Host, StringComparison.OrdinalIgnoreCase) &&
            SameUrl(Localize(english, source, locale), target);
    }
    private static bool LocaleMismatch(string english, string target, string source, string locale)
    {
        if (!Uri.TryCreate(english, UriKind.Absolute, out var e) || !Uri.TryCreate(target, UriKind.Absolute, out var t)) return false;
        var sourceSegment = "/" + source + "/";
        return e.AbsolutePath.Contains(sourceSegment, StringComparison.OrdinalIgnoreCase) &&
            t.AbsolutePath.Contains(sourceSegment, StringComparison.OrdinalIgnoreCase) &&
            !t.AbsolutePath.Contains("/" + locale + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static void SaveJson<T>(string path, T data) => JsonOutput.Write(path, data);
    public static void WriteCsv(string path, IEnumerable<HyperlinkResult> rows)
    {
        static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("EnglishText,TargetText,EnglishUrl,TargetUrl,Language,EnglishHttpStatus,TargetHttpStatus,Status,Category,Reason,EnglishPath,TargetPath");
        foreach (var r in rows) writer.WriteLine(string.Join(",", new[] { r.EnglishText, r.TargetText, r.EnglishUrl, r.TargetUrl, r.Language,
            r.EnglishHttpStatus, r.TargetHttpStatus, r.Status, r.Category, r.Reason, r.EnglishPath, r.TargetPath }.Select(Q)));
    }
}
