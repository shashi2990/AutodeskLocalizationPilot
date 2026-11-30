using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record NavigationItem(string Id, string ParentId, string Text, string Url,
    bool Expandable, string ExpandStatus, string CollapseStatus, string Reason);
public sealed record NavigationIssue(string Id, string EnglishText, string TargetText,
    string Status, string Category, string Reason);

public static class NavigationAudit
{
    // One asynchronous browser-side traversal replaces thousands of WebDriver round trips.
    private static readonly TimeSpan AuditLimit = TimeSpan.FromMinutes(3);
    private const int MaxNodes = 20000;
    // Lazy-loaded TOC branches can take well over a second to render their children.
    private const int DefaultExpandTimeoutMs = 3000;

    /// <summary>
    /// Minimum WebDriver HTTP command timeout needed for <see cref="CaptureDetailed"/>.
    /// Pass this when constructing the driver; Selenium's 60 s default is shorter than the audit budget.
    /// </summary>
    public static TimeSpan RequiredCommandTimeout => AuditLimit + TimeSpan.FromMinutes(2);

    public sealed record NavigationCapture(List<NavigationItem> Items, bool Complete,
        string Reason, int RootCount, int VisitedCount, double ElapsedSeconds);

    private sealed class BrowserCapture
    {
        public List<NavigationItem> Items { get; set; } = new();
        public bool Complete { get; set; }
        public string Reason { get; set; } = "";
        public int RootCount { get; set; }
        public int VisitedCount { get; set; }
    }

    public static List<NavigationItem> CaptureAndValidate(IWebDriver driver,
        Action<string>? failureScreenshot = null) =>
        CaptureDetailed(driver, failureScreenshot).Items;

    public static NavigationCapture CaptureDetailed(IWebDriver driver,
        Action<string>? failureScreenshot = null, int expandTimeoutMs = DefaultExpandTimeoutMs)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            // Selenium's async-script timeout must exceed the browser-side audit budget.
            driver.Manage().Timeouts().AsynchronousJavaScript = AuditLimit + TimeSpan.FromSeconds(30);
            var raw = ((IJavaScriptExecutor)driver).ExecuteAsyncScript(BrowserTraversal,
                (long)AuditLimit.TotalMilliseconds, MaxNodes, expandTimeoutMs)?.ToString();
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException("Browser returned an empty navigation audit");

            var capture = JsonSerializer.Deserialize<BrowserCapture>(raw,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidOperationException("Cannot parse browser navigation audit");

            // Screenshot only failed interactions; do not screenshot hundreds of ordinary nodes.
            if (failureScreenshot != null)
                foreach (var item in capture.Items.Where(i => i.ExpandStatus == "FAIL" || i.CollapseStatus == "FAIL").Take(3))
                    try { failureScreenshot(item.Id); } catch (WebDriverException) { }

            return new NavigationCapture(capture.Items, capture.Complete,
                capture.Reason, capture.RootCount, capture.VisitedCount, timer.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            return new NavigationCapture(new List<NavigationItem>(), false,
                $"Browser traversal interrupted: {ex.GetType().Name}: {ex.Message}",
                0, 0, timer.Elapsed.TotalSeconds);
        }
    }

    private const string BrowserTraversal = """
        const done = arguments[arguments.length - 1];
        const limitMs = Number(arguments[0]);
        const maxNodes = Number(arguments[1]);
        const expandTimeoutMs = Number(arguments[2]) || 3000;
        (async () => {
          const start = performance.now();
          const items = [];
          const visited = new Set();
          const errors = [];
          let nodeLimitReached = false;
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const expired = () => performance.now() - start >= limitMs;
          const direct = (node, selector) => node.querySelector(selector);
          const children = node => Array.from(node.querySelectorAll(':scope > ul.node-tree[role="group"] > li.node-tree-item[role="treeitem"][data-id]'));
          const expanded = node => node.getAttribute('aria-expanded') === 'true';
          const visible = node => !!node && getComputedStyle(node).display !== 'none' && getComputedStyle(node).visibility !== 'hidden' && node.getClientRects().length > 0;
          // When opening, wait for lazily loaded children too, not just aria-expanded.
          const settled = (node, want) => expanded(node) === want &&
            (!want || children(node).length > 0);
          async function toggle(node, want) {
            if (settled(node, want)) return true;
            if (expanded(node) !== want) {
              const button = direct(node, ':scope > span.expand-collapse[role="button"]');
              if (!button) return false;
              button.click();
            }
            const until = performance.now() + expandTimeoutMs;
            while (performance.now() < until && !expired()) {
              if (settled(node, want)) return true;
              await sleep(50);
            }
            return settled(node, want);
          }
          async function visit(node, parentId) {
            if (expired()) return;
            if (visited.size >= maxNodes) { nodeLimitReached = true; return; }
            const id = node.getAttribute('data-id') || '';
            if (!id || visited.has(id)) return;
            visited.add(id);
            const anchor = direct(node, ':scope > a');
            const clean = t => (t || '').replace(/\s+/g, ' ').trim();
            const text = clean(anchor?.innerText) || clean(anchor?.textContent) ||
              clean(anchor?.getAttribute('aria-label')) || clean(anchor?.getAttribute('title'));
            const url = anchor?.getAttribute('data-url') || anchor?.getAttribute('href') || '';
            const expandable = !!direct(node, ':scope > span.expand-collapse[role="button"]');
            const initiallyExpanded = expanded(node);
            let expandStatus = 'SKIP', collapseStatus = 'SKIP', reason = 'Leaf node';
            let nested = [];
            if (expandable) {
              try {
                const opened = await toggle(node, true);
                const group = direct(node, ':scope > ul.node-tree[role="group"]');
                nested = children(node);
                if (!opened || !visible(group) || nested.length === 0)
                  throw new Error('Expansion did not expose a visible nonempty child group');
                expandStatus = 'PASS';
                if (!await toggle(node, false))
                  throw new Error('Collapse did not update aria-expanded');
                const collapsedGroup = direct(node, ':scope > ul.node-tree[role="group"]');
                if (visible(collapsedGroup))
                  throw new Error('Child group remains visible after collapse');
                collapseStatus = 'PASS';
                if (!await toggle(node, true))
                  throw new Error('Cannot reopen menu for descendant traversal');
                nested = children(node);
                reason = 'Expand, collapse and child visibility verified';
              } catch (e) {
                if (expandStatus !== 'PASS') expandStatus = 'FAIL';
                else collapseStatus = 'FAIL';
                reason = String(e?.message || e);
                errors.push(id + ': ' + reason);
                await toggle(node, true);
                nested = children(node);
              }
            }
            items.push({Id:id, ParentId:parentId, Text:text, Url:url,
              Expandable:expandable, ExpandStatus:expandStatus,
              CollapseStatus:collapseStatus, Reason:reason});
            for (const child of nested) {
              if (expired()) break;
              if (visited.size >= maxNodes) { nodeLimitReached = true; break; }
              await visit(child, id);
            }
            if (expandable && !initiallyExpanded) {
              const restored = await toggle(node, false);
              if (!restored) {
                const record = items.find(x => x.Id === id);
                if (record) {
                  record.CollapseStatus = 'FAIL';
                  record.Reason += '; failed to restore initial collapsed state';
                }
              }
            }
          }
          // Only top-level tree items are roots; nested items are visited through their parent.
          const roots = Array.from(document.querySelectorAll('li.node-tree-item[role="treeitem"][data-id]'))
            .filter(node => !node.parentElement?.closest('li.node-tree-item'));
          for (const root of roots) {
            if (expired()) break;
            if (visited.size >= maxNodes) { nodeLimitReached = true; break; }
            await visit(root, '');
          }
          const complete = roots.length > 0 && !expired() && !nodeLimitReached;
          const reason = roots.length === 0 ? 'No root navigation items found' :
            expired() ? 'Time limit reached (' + Math.round(limitMs/1000) + ' seconds)' :
            nodeLimitReached ? 'Node limit reached (' + maxNodes + ')' :
            'Traversal completed';
          done(JSON.stringify({Items:items, Complete:complete, Reason:reason,
            RootCount:roots.length, VisitedCount:visited.size}));
        })().catch(e => done(JSON.stringify({Items:[], Complete:false,
          Reason:'Browser traversal exception: ' + String(e?.stack || e),
          RootCount:0, VisitedCount:0})));
        """;

    /// <summary>
    /// Checks the topic link behind every navigation node in both languages, using HTTP results keyed by
    /// absolute URL. The target-language node must point at its own copy of the source topic and must load.
    /// </summary>
    public static List<NavigationIssue> CompareLinks(IReadOnlyList<NavigationItem> english,
        IReadOnlyList<NavigationItem> target, string origin, IReadOnlyDictionary<string, HyperlinkCheck> checks,
        LocalizationScope? scope = null, string sourceCode = "ENU", string targetCode = "DEU")
    {
        var de = target.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var results = new List<NavigationIssue>();
        foreach (var a in english.GroupBy(x => x.Id).Select(g => g.First()))
        {
            if (string.IsNullOrWhiteSpace(a.Url) || !de.TryGetValue(a.Id, out var b) || string.IsNullOrWhiteSpace(b.Url))
                continue; // missing nodes/links are already reported by Compare
            var enUrl = PagePairAudit.Absolute(origin, a.Url);
            var deUrl = PagePairAudit.Absolute(origin, b.Url);
            checks.TryGetValue(enUrl, out var ec);
            checks.TryGetValue(deUrl, out var tc);
            string e = ec?.Status ?? "SKIP", t = tc?.Status ?? "SKIP";
            string status, category, reason;
            if (scope?.IsEnglishOnly(enUrl) == true)
            {
                // English-only book: the target node is expected to open the source topic.
                if (t == "FAIL" || e == "FAIL")
                { status = "REVIEW"; category = "ENGLISH_ONLY_LINK_BROKEN"; reason = $"English-only topic fails (HTTP {tc?.HttpStatus ?? ec?.HttpStatus}): {deUrl}"; }
                else if (t == "SKIP")
                { status = "SKIP"; category = "LINK_INCONCLUSIVE"; reason = tc?.Reason ?? "not checked"; }
                else
                { status = "PASS"; category = "ENGLISH_ONLY_BY_DESIGN"; reason = $"Book '{LocalizationScope.Book(enUrl)}' is published in English only; {targetCode} node opens it"; }
                results.Add(new NavigationIssue(a.Id, a.Text, b.Text, status, category, reason));
                continue;
            }
            if (LanguageSettings.HasLocale(new Uri(deUrl).AbsolutePath, sourceCode))
            { status = "FAIL"; category = "LINK_WRONG_LOCALE"; reason = $"{targetCode} node links to the {sourceCode} topic: {deUrl}"; }
            else if (e == "PASS" && t == "FAIL")
            { status = "FAIL"; category = "LINK_BROKEN_IN_TARGET"; reason = $"{targetCode} topic fails (HTTP {tc?.HttpStatus}); {sourceCode} works: {deUrl}"; }
            else if (e == "FAIL" && t == "FAIL")
            { status = "FAIL"; category = "LINK_BROKEN_IN_BOTH"; reason = $"Topic fails in both languages (HTTP {ec?.HttpStatus}/{tc?.HttpStatus}): {enUrl}"; }
            else if (e == "FAIL")
            { status = "REVIEW"; category = "LINK_BROKEN_IN_SOURCE"; reason = $"{sourceCode} topic fails (HTTP {ec?.HttpStatus}); {targetCode} works: {enUrl}"; }
            else if (e == "SKIP" || t == "SKIP")
            { status = "SKIP"; category = "LINK_INCONCLUSIVE"; reason = $"ENU: {ec?.Reason ?? "not checked"}; DEU: {tc?.Reason ?? "not checked"}"; }
            else if (!string.Equals(LanguageSettings.Localize(enUrl, sourceCode, targetCode), deUrl, StringComparison.OrdinalIgnoreCase))
            { status = "REVIEW"; category = "LINK_DIFFERENT_TOPIC"; reason = $"{targetCode} node points to a different topic file: {deUrl}"; }
            else
            { status = "PASS"; category = "LINK_OK"; reason = "Topic loads in both languages"; }
            results.Add(new NavigationIssue(a.Id, a.Text, b.Text, status, category, reason));
        }
        return results;
    }

    public static List<NavigationIssue> Compare(IReadOnlyList<NavigationItem> english,
        IReadOnlyList<NavigationItem> target, string sourceCode = "ENU", string targetCode = "DEU")
    {
        if (english.Count == 0 || target.Count == 0)
            throw new InvalidOperationException(
                $"Cannot compare empty navigation snapshots: ENU={english.Count}, target={target.Count}");
        var en = english.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var de = target.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var results = new List<NavigationIssue>();
        foreach (var id in en.Keys.Union(de.Keys))
        {
            en.TryGetValue(id, out var a);
            de.TryGetValue(id, out var b);
            string status, category, reason;
            if (a == null || b == null)
            { status = "FAIL"; category = "MISSING_MENU"; reason = "Menu ID missing in one locale"; }
            else if (a.ParentId != b.ParentId || a.Expandable != b.Expandable)
            { status = "FAIL"; category = "HIERARCHY_MISMATCH"; reason = "Parent or expandable state differs"; }
            else if (a.ExpandStatus == "FAIL" || a.CollapseStatus == "FAIL" || b.ExpandStatus == "FAIL" || b.CollapseStatus == "FAIL")
            { status = "FAIL"; category = "INTERACTION_FAILURE"; reason = $"{sourceCode}: {a.Reason}; {targetCode}: {b.Reason}"; }
            else if (string.IsNullOrWhiteSpace(a.Text) || string.IsNullOrWhiteSpace(b.Text))
            { status = "FAIL"; category = "MISSING_LABEL"; reason = "Empty navigation label"; }
            else if (!string.IsNullOrEmpty(a.Url) != !string.IsNullOrEmpty(b.Url))
            { status = "FAIL"; category = "MISSING_LINK"; reason = "Link exists in only one locale"; }
            else
            { status = "PASS"; category = "STRUCTURE"; reason = "Structure and menu interaction verified; translation and URL content need separate validation"; }
            results.Add(new NavigationIssue(id, a?.Text ?? "", b?.Text ?? "", status, category, reason));
        }
        return results;
    }
}
