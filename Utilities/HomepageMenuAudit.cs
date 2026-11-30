using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record MenuItem(int Index, string Text, string Href, string RawHref, string Type);
public sealed record MenuCapture(int Index, string Label, bool Opened, bool Closed, string Reason, List<MenuItem> Items);
public sealed record MenuIssue(string Menu, int ItemIndex, string EnglishText, string TargetText,
    string EnglishHref, string TargetHref, string Status, string Category, string Reason);

/// <summary>
/// Header tabs/dropdown menus (e.g. "Quick References" / "Schnellreferenzen").
/// Each menu is opened by clicking it, its items are read, and it is closed again.
/// The language selector is excluded: switching language is tested separately.
/// </summary>
public static class HomepageMenuAudit
{
    public static List<MenuCapture> Capture(IWebDriver driver)
    {
        var raw = ((IJavaScriptExecutor)driver).ExecuteAsyncScript(Script)?.ToString();
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("Menu audit returned no data");
        return JsonSerializer.Deserialize<List<MenuCapture>>(raw,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
    }

    private const string Script = """
        const done = arguments[arguments.length - 1];
        (async () => {
          const sleep = ms => new Promise(r => setTimeout(r, ms));
          const clean = t => (t || '').replace(/\s+/g, ' ').trim();
          const shown = el => !!el && !el.hidden && getComputedStyle(el).display !== 'none' &&
            getComputedStyle(el).visibility !== 'hidden' && el.getClientRects().length > 0;
          const triggers = [...document.querySelectorAll('.ui-dropdown__trigger[aria-haspopup="true"]')]
            .filter(t => !t.closest('[data-athena-component="LanguageSelector"]'));
          const menus = [];
          for (let i = 0; i < triggers.length; i++) {
            const trigger = triggers[i];
            const root = trigger.closest('.ui-dropdown') || trigger.parentElement;
            const list = root.querySelector('.ui-dropdown__list');
            let opened = false, closed = false, reason = '';
            trigger.click();
            for (let t = 0; t < 40 && !opened; t++) {
              opened = trigger.getAttribute('aria-expanded') === 'true' && shown(list);
              if (!opened) await sleep(50);
            }
            if (!opened) reason = 'Menu did not open (aria-expanded/visibility unchanged)';
            const items = [...(list ? list.querySelectorAll('li') : [])].map((li, index) => {
              const a = li.querySelector('a[href]');
              return { Index: index, Text: clean(a ? a.textContent : li.textContent),
                Href: a ? a.href : '', RawHref: a ? a.getAttribute('href') : '',
                Type: li.getAttribute('data-type') || '' };
            });
            if (opened) {
              trigger.click();
              for (let t = 0; t < 40 && !closed; t++) {
                closed = trigger.getAttribute('aria-expanded') !== 'true' && !shown(list);
                if (!closed) await sleep(50);
              }
              if (!closed) {
                document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
                await sleep(200);
                closed = trigger.getAttribute('aria-expanded') !== 'true' && !shown(list);
              }
              if (!closed) reason = 'Menu did not close again';
            }
            menus.push({ Index: i, Label: clean(trigger.textContent), Opened: opened, Closed: closed,
              Reason: reason || 'Opened and closed', Items: items });
          }
          done(JSON.stringify(menus));
        })().catch(e => done(JSON.stringify([{ Index: -1, Label: 'Menu audit error', Opened: false,
          Closed: false, Reason: String(e && e.stack || e), Items: [] }])));
        """;

    public static List<MenuIssue> Compare(IReadOnlyList<MenuCapture> english, IReadOnlyList<MenuCapture> german,
        string sourceCode = "ENU", string targetCode = "DEU")
    {
        var issues = new List<MenuIssue>();
        for (int m = 0; m < Math.Max(english.Count, german.Count); m++)
        {
            var en = m < english.Count ? english[m] : null;
            var de = m < german.Count ? german[m] : null;
            var name = $"{en?.Label ?? "?"} / {de?.Label ?? "?"}";
            if (en == null || de == null)
            {
                issues.Add(new(name, -1, en?.Label ?? "", de?.Label ?? "", "", "", "FAIL", "MISSING_MENU",
                    "Menu exists in only one language"));
                continue;
            }
            foreach (var (capture, lang) in new[] { (en, sourceCode), (de, targetCode) })
                if (!capture.Opened || !capture.Closed)
                    issues.Add(new(name, -1, en.Label, de.Label, "", "", "FAIL", "MENU_INTERACTION",
                        $"{lang}: {capture.Reason}"));
            if (string.IsNullOrWhiteSpace(de.Label))
                issues.Add(new(name, -1, en.Label, de.Label, "", "", "FAIL", "MISSING_LABEL", $"{targetCode} menu label is empty"));
            if (en.Items.Count != de.Items.Count)
                issues.Add(new(name, -1, en.Label, de.Label, "", "", "FAIL", "ITEM_COUNT",
                    $"{sourceCode} has {en.Items.Count} items, {targetCode} has {de.Items.Count}"));
            for (int i = 0; i < Math.Max(en.Items.Count, de.Items.Count); i++)
            {
                var a = i < en.Items.Count ? en.Items[i] : null;
                var b = i < de.Items.Count ? de.Items[i] : null;
                if (a == null || b == null)
                {
                    issues.Add(new(name, i, a?.Text ?? "", b?.Text ?? "", a?.Href ?? "", b?.Href ?? "", "FAIL",
                        "MISSING_ITEM", "Menu item exists in only one language"));
                    continue;
                }
                // Item links are locale-independent (?contextId=..., ?page=...); the locale comes from the page base.
                string status = "PASS", category = "MATCHED", reason = "Label present and target matches";
                if (string.IsNullOrWhiteSpace(b.Text))
                { status = "FAIL"; category = "MISSING_LABEL"; reason = $"{targetCode} menu item has no label"; }
                else if (!string.Equals(a.RawHref, b.RawHref, StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(LanguageSettings.Localize(a.Href, sourceCode, targetCode), b.Href, StringComparison.OrdinalIgnoreCase))
                { status = "FAIL"; category = "DIFFERENT_TARGET"; reason = $"{targetCode} item points somewhere else than the {sourceCode} item"; }
                else if (string.Equals(a.Text, b.Text, StringComparison.Ordinal))
                { status = "REVIEW"; category = "SAME_TEXT"; reason = $"{targetCode} label equals {sourceCode} (brand name or untranslated?)"; }
                issues.Add(new(name, i, a.Text, b.Text, a.Href, b.Href, status, category, reason));
            }
        }
        return issues;
    }
}
