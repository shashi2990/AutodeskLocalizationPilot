using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>A page to validate in both languages (help topic or header-menu page).</summary>
public sealed record PageTarget(string Id, string Name, string Kind, string EnglishUrl, string TargetUrl, bool EnglishOnly = false,
    string SourceCode = "ENU", string TargetCode = "DEU");

/// <summary>Everything captured from one page in one language.</summary>
public sealed class PageCapture
{
    public string Url { get; init; } = "";
    public string FinalUrl { get; set; } = "";
    public int HttpStatus { get; set; }
    public string Title { get; set; } = "";
    public JsonElement? Page { get; set; }
    public LayoutSnapshot? Layout { get; set; }
    public UiLayoutResult? Ui { get; set; }
    public List<HyperlinkItem> Links { get; set; } = new();
    public List<ImageItem> Images { get; set; } = new();
    public GlyphCapture? Glyphs { get; set; }
    public List<string> Errors { get; } = new();
    public bool Loaded => Page != null;
}

/// <summary>Language-specific comparison settings for the page crawl (from languages.json).</summary>
public sealed record PageCompareOptions(LayoutSettings? Layout = null, TextNormalizer? Normalizer = null,
    string ExpectedScript = "", bool CheckGlyphs = false);

/// <summary>Result of comparing one page across the source and target language. Large snapshots are not kept.</summary>
public sealed record PagePairResult(
    PageTarget Target,
    string Availability, string AvailabilityCategory, string AvailabilityReason,
    int EnglishHttpStatus, int TargetHttpStatus, string TargetFinalUrl, string TargetTitle,
    bool Overflow, List<string> NewlyClipped, List<LayoutIssue> LayoutFailures,
    List<UiLayoutIssue> NewUiIssues, bool UiComplete, string UiReason,
    int TargetStrings, List<string> SameAsEnglish,
    List<HyperlinkItem> EnglishLinks, List<HyperlinkItem> TargetLinks,
    string Errors)
{
    public string? Screenshot { get; set; }
    /// <summary>Text shortened on purpose with "…" (line-clamp/ellipsis) that is new in the target language: review, not a failure.</summary>
    public List<string> TruncatedByDesign { get; init; } = new();
    /// <summary>Everything to mark on the target-language screenshot, including clipped elements.</summary>
    public List<UiLayoutIssue> Marks { get; init; } = new();
    /// <summary>Image checks for this page (PASS, REVIEW and FAIL rows).</summary>
    public List<ImageIssue> Images { get; init; } = new();
    /// <summary>Missing glyphs, U+FFFD, mojibake and non-UTF-8 charset new on the target page (only when CheckGlyphs).</summary>
    public List<GlyphIssue> GlyphIssues { get; init; } = new();
    /// <summary>Distinct characters checked for glyphs on the target page; -1 when the check did not run.</summary>
    public int GlyphCharactersChecked { get; init; } = -1;
    /// <summary>Target strings without the expected script (e.g. no Chinese characters): probably left in English. Review only.</summary>
    public List<string> WithoutTargetScript { get; init; } = new();
    public bool Compared => Availability == "PASS";
}

public static class PagePairAudit
{
    // ------------------------------------------------------------------
    // Targets
    // ------------------------------------------------------------------

    /// <summary>
    /// Topic pages from the navigation tree. The target URL is taken from the target tree (same node id);
    /// if the target node has no URL, the source URL with the locale swapped is used.
    /// </summary>
    public static List<PageTarget> TopicTargets(IReadOnlyList<NavigationItem> english,
        IReadOnlyList<NavigationItem> german, string origin, LocalizationScope? scope = null,
        string sourceCode = "ENU", string targetCode = "DEU")
    {
        var germanById = german.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<PageTarget>();
        foreach (var en in english)
        {
            if (string.IsNullOrWhiteSpace(en.Url)) continue;
            var enUrl = Absolute(origin, en.Url);
            if (!seen.Add(enUrl)) continue;
            var deUrl = germanById.TryGetValue(en.Id, out var de) && !string.IsNullOrWhiteSpace(de.Url)
                ? Absolute(origin, de.Url) : LanguageSettings.Localize(enUrl, sourceCode, targetCode);
            bool englishOnly = scope?.IsEnglishOnly(enUrl) == true;
            targets.Add(new PageTarget(en.Id, en.Text, englishOnly ? "Topic (English only)" : "Topic",
                enUrl, englishOnly ? enUrl : deUrl, englishOnly, sourceCode, targetCode));
        }
        return targets;
    }

    /// <summary>Header-menu pages (Quick References etc.), source and target language item by item.</summary>
    public static List<PageTarget> MenuTargets(IReadOnlyList<MenuCapture> english, IReadOnlyList<MenuCapture> german,
        string sourceCode = "ENU", string targetCode = "DEU")
    {
        var targets = new List<PageTarget>();
        for (int m = 0; m < Math.Min(english.Count, german.Count); m++)
            for (int i = 0; i < Math.Min(english[m].Items.Count, german[m].Items.Count); i++)
            {
                var a = english[m].Items[i];
                var b = german[m].Items[i];
                if (string.IsNullOrWhiteSpace(a.Href) || string.IsNullOrWhiteSpace(b.Href)) continue;
                targets.Add(new PageTarget($"menu{m}-{i}", $"{english[m].Label} › {a.Text}", "Menu page", a.Href, b.Href, false, sourceCode, targetCode));
            }
        return targets;
    }

    /// <summary>
    /// Limits the topic list. 0 (or "all") means every page; otherwise pages are picked evenly across the
    /// tree so every book is represented, not just the first one.
    /// </summary>
    public static List<PageTarget> Sample(IReadOnlyList<PageTarget> targets, int limit)
    {
        if (limit <= 0 || limit >= targets.Count) return targets.ToList();
        var step = (double)targets.Count / limit;
        return Enumerable.Range(0, limit).Select(i => targets[(int)Math.Floor(i * step)]).ToList();
    }

    public static string Absolute(string origin, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https"
            ? abs.ToString()
            : new Uri(new Uri(origin), url).ToString();

    [Obsolete("Use LanguageSettings.Localize(url, from, to).")]
    public static string Localize(string url) => LanguageSettings.Localize(url, "ENU", "DEU");

    // ------------------------------------------------------------------
    // Capture
    // ------------------------------------------------------------------

    public static PageCapture Capture(IWebDriver driver, string url, string language, UiLayoutOptions uiOptions, string outputDirectory,
        bool checkGlyphs = false)
    {
        var capture = new PageCapture { Url = url };
        var js = (IJavaScriptExecutor)driver;
        try
        {
            driver.Navigate().GoToUrl(url);
        }
        catch (WebDriverException ex)
        {
            capture.Errors.Add(BrowserLinkVerifier.IsNetworkError(ex.Message)
                ? "Navigation failed: " + FirstLine(ex.Message)
                : "Navigation error: " + FirstLine(ex.Message));
            if (BrowserLinkVerifier.IsNetworkError(ex.Message)) return capture;
        }
        WaitSettled(driver);
        try
        {
            capture.FinalUrl = driver.Url;
            capture.Title = driver.Title ?? "";
            var status = js.ExecuteScript(
                "const n = performance.getEntriesByType('navigation')[0];" +
                "return n && typeof n.responseStatus === 'number' ? n.responseStatus : 0;");
            capture.HttpStatus = status is long l ? (int)l : 0;
        }
        catch (WebDriverException ex) { capture.Errors.Add("Page info: " + FirstLine(ex.Message)); }

        if (capture.HttpStatus >= 400 || LooksLikeErrorPage(capture.Title)) return capture;

        Try(capture, "Text capture", () => capture.Page = PageAudit.Capture(driver));
        Try(capture, "Layout capture", () => capture.Layout = LayoutAudit.Capture(driver));
        Try(capture, "UI layout scan", () => capture.Ui = UiLayoutAudit.Capture(driver, url, language, outputDirectory,
            CopyWithoutScreenshot(uiOptions)));
        Try(capture, "Link capture", () => capture.Links = HyperlinkAudit.Capture(driver, language));
        Try(capture, "Image capture", () => capture.Images = ImageAudit.Capture(driver));
        if (checkGlyphs) Try(capture, "Glyph check", () => capture.Glyphs = GlyphAudit.Capture(driver));
        return capture;
    }

    private static void Try(PageCapture capture, string step, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is WebDriverException or InvalidOperationException or JsonException)
        { capture.Errors.Add($"{step}: {FirstLine(ex.Message)}"); }
    }

    /// <summary>Waits until the document is complete and its text has stopped changing (async help content).</summary>
    public static void WaitSettled(IWebDriver driver, int timeoutMs = 20000)
    {
        var js = (IJavaScriptExecutor)driver;
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        string previous = "";
        int stable = 0;
        while (DateTime.UtcNow < until)
        {
            try
            {
                var state = js.ExecuteScript(
                    "return document.readyState + '|' + (document.body ? document.body.innerText.length : 0)")?.ToString() ?? "";
                if (state.StartsWith("complete|", StringComparison.Ordinal) && !state.EndsWith("|0", StringComparison.Ordinal))
                {
                    stable = state == previous ? stable + 1 : 0;
                    if (stable >= 2) return;
                }
                previous = state;
            }
            catch (WebDriverException) { stable = 0; }
            Thread.Sleep(300);
        }
    }

    internal static bool LooksLikeErrorPage(string title) =>
        Regex.IsMatch(title ?? "", @"(?i)\b404\b|\bnot found\b|nicht gefunden");

    private static UiLayoutOptions CopyWithoutScreenshot(UiLayoutOptions o)
    {
        var copy = JsonSerializer.Deserialize<UiLayoutOptions>(JsonSerializer.Serialize(o))!;
        copy.HighlightScreenshot = false;
        return copy;
    }

    private static string FirstLine(string message) => (message ?? "").Split('\n')[0].Trim();

    // ------------------------------------------------------------------
    // Compare (pure: unit-testable)
    // ------------------------------------------------------------------

    public static PagePairResult Compare(PageTarget target, PageCapture en, PageCapture de, LayoutSettings? layoutSettings = null,
        PageCompareOptions? options = null)
    {
        options ??= new PageCompareOptions();
        layoutSettings ??= options.Layout;
        if (target.EnglishOnly)
            return EnglishOnly(target, en);
        bool enBroken = en.HttpStatus >= 400 || LooksLikeErrorPage(en.Title) || (!en.Loaded && en.Errors.Any(e => e.StartsWith("Navigation failed")));
        bool deBroken = de.HttpStatus >= 400 || LooksLikeErrorPage(de.Title) || (!de.Loaded && de.Errors.Any(e => e.StartsWith("Navigation failed")));
        string availability, category, reason;
        string src = target.SourceCode, tgt = target.TargetCode;
        if (deBroken && !enBroken)
        { availability = "FAIL"; category = "LOCALIZATION_PAGE_MISSING"; reason = $"{src} page loads, {tgt} page is broken (HTTP {Show(de.HttpStatus)}, '{de.Title}')"; }
        else if (deBroken)
        { availability = "FAIL"; category = "COMMON_PAGE_MISSING"; reason = $"Page is broken in both languages ({src} HTTP {Show(en.HttpStatus)}, {tgt} HTTP {Show(de.HttpStatus)})"; }
        else if (enBroken)
        { availability = "REVIEW"; category = "SOURCE_PAGE_MISSING"; reason = $"{src} page shows '{en.Title}' (HTTP {Show(en.HttpStatus)}, opened as {en.FinalUrl}); {tgt} page loads"; }
        else if (LanguageSettings.HasLocale(de.FinalUrl, src) && !LanguageSettings.HasLocale(de.Url, src))
        { availability = "FAIL"; category = "WRONG_LOCALE_REDIRECT"; reason = $"{tgt} page redirected to {src}: {de.FinalUrl}"; }
        else if (!en.Loaded || !de.Loaded)
        { availability = "REVIEW"; category = "CAPTURE_ERROR"; reason = "Page loaded but could not be captured: " + string.Join("; ", en.Errors.Concat(de.Errors)); }
        else
        { availability = "PASS"; category = "LOADED"; reason = "Both pages load"; }

        var layoutFailures = new List<LayoutIssue>();
        var newUi = new List<UiLayoutIssue>();
        var marks = new List<UiLayoutIssue>();
        var truncated = new List<string>();
        var images = new List<ImageIssue>();
        var glyphs = new List<GlyphIssue>();
        var withoutScript = new List<string>();
        int glyphChars = -1;
        var clipped = new List<string>();
        var sameText = new List<string>();
        bool overflow = false, uiComplete = true;
        string uiReason = "";
        int germanStrings = 0;
        if (availability == "PASS")
        {
            var enPage = en.Page!.Value;
            var dePage = de.Page!.Value;
            overflow = PageAudit.HasHorizontalOverflow(dePage);
            // Three detectors can see the same cut-off text. Report clipping once, in the clipping
            // section, and keep the layout and UI sections for other kinds of problems.
            var clippedByPath = new Dictionary<string, string>(StringComparer.Ordinal);
            var byDesign = new HashSet<string>(PageAudit.TruncatedByDesign(dePage).Select(NormalizePath), StringComparer.Ordinal);
            var truncatedByPath = new Dictionary<string, string>(StringComparer.Ordinal);
            void AddClipped(string path, string text)
            {
                var key = NormalizePath(path);
                if (key.Length == 0) return;
                var target = byDesign.Contains(key) ? truncatedByPath : clippedByPath;
                if (!target.ContainsKey(key)) target[key] = text;
            }
            foreach (var path in PageAudit.NewlyClipped(enPage, dePage)) AddClipped(path, ClippedText(dePage, path));
            if (en.Layout != null && de.Layout != null)
            {
                var layout = LayoutAudit.Compare(en.Layout, de.Layout, layoutSettings, src, tgt).Where(x => x.Status == "FAIL").ToList();
                foreach (var issue in layout.Where(x => x.Check == "TEXT_CLIPPING")) AddClipped(issue.EnglishPath, issue.TargetText);
                layoutFailures = layout.Where(x => x.Check != "TEXT_CLIPPING").ToList();
            }
            if (en.Ui != null && de.Ui != null)
            {
                var ui = UiLayoutAudit.NewInTarget(en.Ui.Issues, de.Ui.Issues);
                marks = ui;
                foreach (var issue in ui.Where(IsClipping)) AddClipped(issue.Path, issue.Element);
                newUi = ui.Where(x => !IsClipping(x)).ToList();
                uiComplete = en.Ui.Complete && de.Ui.Complete;
                uiReason = $"{src}: {en.Ui.Reason}; {tgt}: {de.Ui.Reason}";
            }
            string Show(KeyValuePair<string, string> kv) => string.IsNullOrWhiteSpace(kv.Value) ? kv.Key : $"\"{Shorten(kv.Value)}\"";
            clipped = clippedByPath.Select(Show).ToList();
            truncated = truncatedByPath.Select(Show).ToList();
            images = ImageAudit.Compare(en.Images, de.Images, src, tgt);
            if (de.Glyphs != null)
            {
                glyphs = GlyphAudit.NewInTarget(en.Glyphs, de.Glyphs);
                if (!GlyphAudit.IsUtf8(de.Glyphs))
                    glyphs.Insert(0, new GlyphIssue("NOT_UTF8", "", "", "", "", $"Page declares charset {de.Glyphs.Charset}", new UiBox(0, 0, 0, 0)));
                glyphChars = de.Glyphs.CheckedCharacters;
                marks = marks.Concat(GlyphAudit.AsMarks(glyphs, tgt)).ToList();
            }
            germanStrings = dePage.TryGetProperty("strings", out var s) && s.ValueKind == JsonValueKind.Array ? s.GetArrayLength() : 0;
            try
            {
                var translations = TranslationAudit.Compare(enPage, dePage, new Dictionary<string, string>(), null,
                    options.Normalizer, options.ExpectedScript);
                sameText = translations.Where(x => x.Status == "SAME_TEXT_REVIEW").Select(x => x.English).ToList();
                withoutScript = translations.Where(x => x.English.Length > 0 && TextNormalizer.LooksUntranslated(x.ActualTranslation, options.ExpectedScript))
                    .Select(x => x.ActualTranslation).Distinct().ToList();
            }
            catch (InvalidOperationException) { }
        }
        return new PagePairResult(target, availability, category, reason,
            en.HttpStatus, de.HttpStatus, de.FinalUrl ?? "", de.Title ?? "",
            overflow, clipped, layoutFailures, newUi, uiComplete, uiReason,
            germanStrings, sameText, en.Links, de.Links,
            string.Join("; ", en.Errors.Select(e => src + " " + e).Concat(de.Errors.Select(e => tgt + " " + e))))
        { Marks = marks, TruncatedByDesign = truncated, Images = images, GlyphIssues = glyphs,
          GlyphCharactersChecked = glyphChars, WithoutTargetScript = withoutScript };
    }

    /// <summary>English-only page: only checked for loading; nothing to compare across languages.</summary>
    private static PagePairResult EnglishOnly(PageTarget target, PageCapture en)
    {
        bool broken = en.HttpStatus >= 400 || LooksLikeErrorPage(en.Title) || (!en.Loaded && en.Errors.Any(e => e.StartsWith("Navigation failed")));
        var (availability, category, reason) = broken
            ? ("REVIEW", "ENGLISH_ONLY_PAGE_BROKEN", $"English-only page does not load (HTTP {Show(en.HttpStatus)}, '{en.Title}', {en.FinalUrl})")
            : en.Loaded
                ? ("SKIP", "ENGLISH_ONLY_BY_DESIGN", "Published in English only; not compared across languages")
                : ("REVIEW", "CAPTURE_ERROR", "Page loaded but could not be captured: " + string.Join("; ", en.Errors));
        return new PagePairResult(target, availability, category, reason, en.HttpStatus, en.HttpStatus, en.FinalUrl ?? "", en.Title ?? "",
            false, new(), new(), new(), true, "", 0, new(), en.Links, new(), string.Join("; ", en.Errors));
    }

    internal static bool IsClipping(UiLayoutIssue issue) => issue.Type is "TEXT_CLIPPING" or "CONTAINER_CLIPPING";

    /// <summary>The detectors write paths slightly differently (body vs body:nth-of-type(1)); compare them as one.</summary>
    internal static string NormalizePath(string path) =>
        Regex.Replace(path ?? "", @"^(html:nth-of-type\(1\)>)?body(:nth-of-type\(1\))?", "body");

    private static string ClippedText(JsonElement page, string path)
    {
        if (!page.TryGetProperty("clipped", out var list) || list.ValueKind != JsonValueKind.Array) return "";
        foreach (var item in list.EnumerateArray())
            if (item.TryGetProperty("path", out var p) && p.GetString() == path)
                return item.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        return "";
    }

    private static string Shorten(string text)
    {
        var clean = Regex.Replace(text, @"\s+", " ").Trim();
        return clean.Length <= 70 ? clean : clean[..70] + "…";
    }

    private static string Show(int status) => status == 0 ? "n/a" : status.ToString();

    public static bool HasLayoutProblem(PagePairResult r) =>
        r.Compared && (r.Overflow || r.NewlyClipped.Count > 0 || r.LayoutFailures.Count > 0 || r.NewUiIssues.Count > 0 || !r.UiComplete);

    // ------------------------------------------------------------------
    // Crawl
    // ------------------------------------------------------------------

    /// <summary>
    /// Validates every target with <paramref name="workers"/> browsers in parallel.
    /// For a page with layout problems, a highlighted screenshot of the target-language page is saved (up to <paramref name="maxScreenshots"/>).
    /// </summary>
    public static List<PagePairResult> Crawl(IReadOnlyList<PageTarget> targets, int workers,
        Func<IWebDriver> createDriver, UiLayoutOptions uiOptions, string outputDirectory,
        Action<string> progress, int maxScreenshots = 50, PageCompareOptions? options = null)
    {
        var queue = new ConcurrentQueue<(int Index, PageTarget Target)>(targets.Select((t, i) => (i, t)));
        var results = new ConcurrentDictionary<int, PagePairResult>();
        int done = 0, screenshots = 0;
        var started = DateTime.UtcNow;
        var screenshotDir = Path.Combine(outputDirectory, "page-screenshots");
        Directory.CreateDirectory(screenshotDir);

        var progressLock = new object();
        void Report(string message) { lock (progressLock) progress(message); }

        void Work()
        {
            IWebDriver? driver = null;
            try
            {
                driver = createDriver();
                while (queue.TryDequeue(out var item))
                {
                    PagePairResult result;
                    try
                    {
                        bool glyphCheck = options?.CheckGlyphs == true;
                        var en = Capture(driver, item.Target.EnglishUrl, item.Target.SourceCode, uiOptions, outputDirectory, glyphCheck);
                        // English-only pages are opened once.
                        var de = item.Target.EnglishOnly ? en : Capture(driver, item.Target.TargetUrl, item.Target.TargetCode, uiOptions, outputDirectory, glyphCheck);
                        result = Compare(item.Target, en, de, null, options);
                        if ((HasLayoutProblem(result) || result.GlyphIssues.Count > 0) && Interlocked.Increment(ref screenshots) <= maxScreenshots)
                        {
                            // Still on the target page: mark the new findings and take a screenshot.
                            var path = Path.Combine(screenshotDir, $"{screenshots:000}-{Safe(item.Target.Id)}-{item.Target.TargetCode}.png");
                            if (UiLayoutAudit.HighlightAndScreenshot(driver, result.Marks, path))
                                result.Screenshot = path;
                        }
                    }
                    catch (Exception ex)
                    {
                        // A broken browser session must not lose the whole crawl: record and restart the driver.
                        result = Failed(item.Target, ex);
                        try { driver.Quit(); } catch (Exception) { }
                        try { driver.Dispose(); } catch (Exception) { }
                        driver = null;
                        driver = createDriver();
                    }
                    results[item.Index] = result;
                    var n = Interlocked.Increment(ref done);
                    if (n % 25 == 0 || n == targets.Count)
                    {
                        var elapsed = DateTime.UtcNow - started;
                        var eta = TimeSpan.FromSeconds(elapsed.TotalSeconds / n * (targets.Count - n));
                        Report($"Pages checked: {n}/{targets.Count} (elapsed {elapsed:hh\\:mm\\:ss}, remaining ~{eta:hh\\:mm\\:ss})");
                    }
                }
            }
            catch (Exception ex)
            {
                // An exception escaping a thread would kill the test process; the pages this worker
                // did not reach are reported as "not checked" below.
                Report($"Browser worker stopped: {ex.GetType().Name}: {FirstLine(ex.Message)}");
            }
            finally
            {
                if (driver != null)
                {
                    try { driver.Quit(); } catch (Exception) { }
                    try { driver.Dispose(); } catch (Exception) { }
                }
            }
        }

        var threads = Enumerable.Range(0, Math.Max(1, Math.Min(workers, targets.Count)))
            .Select(_ => new Thread(Work) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        // Anything a dead worker never got to is reported, not silently dropped.
        foreach (var (index, target) in targets.Select((t, i) => (i, t)))
            results.TryAdd(index, Failed(target, new InvalidOperationException("Page was not checked (browser worker stopped)")));
        return results.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    }

    private static PagePairResult Failed(PageTarget target, Exception ex) =>
        new(target, "REVIEW", "CAPTURE_ERROR", $"{ex.GetType().Name}: {FirstLine(ex.Message)}", 0, 0, "", "",
            false, new(), new(), new(), true, "", 0, new(), new(), new(), ex.Message);

    private static string Safe(string id) =>
        new string(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
}
