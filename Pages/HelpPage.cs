
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using AutodeskLocalizationPilot.Utilities;

namespace AutodeskLocalizationPilot.Pages;

public sealed class HelpPage
{
    private readonly IWebDriver driver;
    private readonly LanguageSettings settings;

    public HelpPage(IWebDriver driver) : this(driver, LanguageSettings.Default) { }

    public HelpPage(IWebDriver driver, LanguageSettings settings)
    {
        this.driver = driver;
        this.settings = settings;
    }

    /// <summary>English homepage of the configured product/year (kept for the German-only callers).</summary>
    public const string EnglishUrl =
        "https://help.autodesk.com/view/ACD/2027/ENU/";

    // ==========================================
    // 1. Open the source-language Help Page
    // ==========================================

    public void OpenSource()
    {
        driver.Navigate().GoToUrl(settings.HomeUrl(settings.Source));
        WaitReady();
    }

    [Obsolete("Use OpenSource(); kept for backward compatibility.")]
    public void OpenEnglish() => OpenSource();

    public void WaitReady()
    {
        var wait = NewWait(TimeSpan.FromSeconds(30));

        wait.Until(d =>
        {
            var readyState = Script(d, "return document.readyState");
            if (readyState != "complete")
                return false;
            var bodyText = Script(d, "return document.body ? document.body.innerText : '';");
            return !string.IsNullOrWhiteSpace(bodyText);
        });
    }

    // ==========================================
    // 2. Switch to a target language using the site's own language selector
    // ==========================================

    [Obsolete("Use SwitchTo(locale); kept for backward compatibility.")]
    public void SwitchToGerman() =>
        SwitchTo(settings.Targets.FirstOrDefault(t => t.Code == "DEU") ?? LanguageSettings.Default.Targets[0]);

    public void SwitchTo(LocaleInfo target)
    {
        var wait = NewWait(TimeSpan.FromSeconds(30));

        // Remember something from the source page so we can tell when it has really
        // been replaced. A URL change alone is not enough: a single-page app can update
        // the address before it swaps the content.
        var sourceLang = Script(driver, "return document.documentElement.lang || ''") ?? "";
        var sourceMarker = driver.FindElements(By.CssSelector(TreeAnchorSelector))
            .FirstOrDefault();
        var sourceMarkerText = sourceMarker == null ? "" : SafeText(sourceMarker);
        // Navigation labels, not the whole body: the header label and opened dropdown
        // change body text immediately on click, before the content is actually swapped.
        var sourceToc = TocLabels(driver);

        // Open the language selector (its label is the current language's native name).
        wait.Message = $"Language control showing '{settings.Source.NativeName}' not found.";
        var languageControl = wait.Until(d =>
        {
            var trigger = d.FindElements(By.CssSelector("[data-athena-component='LanguageSelector'] .ui-dropdown__trigger"))
                .Where(e => e.Displayed && e.Enabled).ToList();
            if (trigger.Count > 0) return trigger[0];
            // Original German-pilot lookup: the element showing the source language's name.
            return d.FindElements(By.XPath(
                    "//*[self::div or self::button or self::a or self::span]" +
                    $"[normalize-space(.)={XPathLiteral(settings.Source.NativeName)}]"))
                .Where(e => e.Displayed && e.Enabled)
                .OrderBy(e => e.FindElements(By.XPath(".//*")).Count)
                .FirstOrDefault();
        })!;

        Click(languageControl);

        // Pick the option by the site's locale code (data-item-value="ITA"); fall back to its native name.
        wait.Message = $"{target.Name} option ({target.Code} / '{target.NativeName}') not found after opening the language menu.";
        var option = wait.Until(d =>
        {
            // Preferred: the option carrying the site's locale code. Fallback: any element containing the native name.
            var byCode = d.FindElements(By.CssSelector($"[data-athena-component='LanguageSelector'] [data-item-value='{target.Code}']"))
                .Where(e => e.Displayed && e.Enabled).ToList();
            if (byCode.Count > 0) return byCode[0];
            return d.FindElements(By.XPath(
                    "//*[self::a or self::button or self::div or self::span or self::li]" +
                    $"[contains(normalize-space(.),{XPathLiteral(target.NativeName)}) or contains(normalize-space(.),{XPathLiteral(target.Name)})]"))
                .Where(e => e.Displayed && e.Enabled)
                .OrderBy(e => e.FindElements(By.XPath(".//*")).Count)
                .FirstOrDefault();
        })!;

        Click(option);

        // Confirm the target URL.
        var segment = $"/{settings.Product}/{settings.Year}/{target.Code}/";
        wait.Message = $"URL did not switch to {segment}.";
        wait.Until(d => d.Url.Contains(segment, StringComparison.OrdinalIgnoreCase));

        // Confirm the target content, not just the target URL.
        var contentWait = NewWait(TimeSpan.FromSeconds(40));
        contentWait.Message = $"URL switched to {target.Code} but the {settings.Source.Name} page content was never replaced " +
            $"(html lang did not become '{target.Culture}', the navigation stayed attached and unchanged, " +
            "and the navigation labels did not change).";
        contentWait.Until(d =>
        {
            var lang = Script(d, "return document.documentElement.lang || ''") ?? "";
            if (lang.StartsWith(target.Culture, StringComparison.OrdinalIgnoreCase) &&
                !sourceLang.StartsWith(target.Culture, StringComparison.OrdinalIgnoreCase))
                return true;
            // The site may not localize the lang attribute: fall back to evidence that
            // the source DOM was replaced or its text changed.
            if (sourceMarker != null && IsStale(sourceMarker))
                return true;
            if (sourceMarker != null && !string.IsNullOrWhiteSpace(sourceMarkerText) &&
                SafeText(sourceMarker) != sourceMarkerText)
                return true;
            var toc = TocLabels(d);
            return sourceToc.Length > 0 && toc.Length > 0 && toc != sourceToc;
        });

        WaitReady();
    }

    private static string XPathLiteral(string value) =>
        !value.Contains('\'') ? $"'{value}'" :
        !value.Contains('"') ? $"\"{value}\"" :
        "concat('" + value.Replace("'", "',\"'\",'") + "')";

    internal const string TreeAnchorSelector = "li.node-tree-item[role='treeitem'][data-id] > a";

    private WebDriverWait NewWait(TimeSpan timeout)
    {
        var wait = new WebDriverWait(driver, timeout)
        {
            PollingInterval = TimeSpan.FromMilliseconds(500)
        };
        // Menus and the TOC re-render while the page settles.
        wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException));
        return wait;
    }

    private void Click(IWebElement element)
    {
        try
        {
            element.Click();
        }
        catch (Exception ex) when (ex is ElementClickInterceptedException or ElementNotInteractableException)
        {
            ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", element);
        }
    }

    // First 25 navigation labels joined; WebDriverWait.Until keeps polling while null is returned,
    // so the "!" on the element waits above is safe.
    private static string TocLabels(IWebDriver d) => Script(d,
        "return Array.from(document.querySelectorAll(\"" + TreeAnchorSelector + "\"))" +
        ".slice(0, 25).map(a => (a.textContent || '').trim()).join('|')") ?? "";

    private static string? Script(IWebDriver d, string script) =>
        ((IJavaScriptExecutor)d).ExecuteScript(script)?.ToString();

    private static bool IsStale(IWebElement element)
    {
        try
        {
            _ = element.Enabled;
            return false;
        }
        catch (StaleElementReferenceException)
        {
            return true;
        }
    }

    private static string SafeText(IWebElement element)
    {
        try
        {
            return (element.GetDomProperty("textContent") ?? "").Trim();
        }
        catch (StaleElementReferenceException)
        {
            return "";
        }
    }

    // ==========================================
    // 3. Navigation Menu Discovery
    // ==========================================

    public IReadOnlyList<IWebElement> GetNavigationCandidates()
    {
        return driver.FindElements(
            By.CssSelector(
                "[role='tree'], " +
                "[role='treeitem'], " +
                "[aria-expanded], " +
                "nav, aside"));
    }

    public IReadOnlyList<IWebElement> GetExpandableControls()
    {
        return driver.FindElements(
            By.CssSelector(
                "[aria-expanded='true'], " +
                "[aria-expanded='false'], " +
                "[role='treeitem'][aria-expanded], " +
                "button[aria-controls]"));
    }

    // ==========================================
    // 4. Footer Discovery
    // ==========================================

    public IReadOnlyList<IWebElement> GetFooterElements()
    {
        return driver.FindElements(
            By.CssSelector(
                "footer, " +
                "[role='contentinfo'], " +
                "#footer, " +
                ".footer"));
    }

    // ==========================================
    // 5. Navigation Diagnostics
    // ==========================================

    public void DiagnoseNavigation()
    {
        var output = GetDiagnosticDirectory();

        var elements = driver.FindElements(
            By.CssSelector(
                "[role='treeitem'], " +
                "[aria-expanded], " +
                "nav li, aside li, " +
                "button, [role='button']"));

        var lines = new List<string>();

        foreach (var element in elements)
        {
            try
            {
                if (!element.Displayed)
                    continue;

                lines.Add(
                    $"Tag: {element.TagName}\n" +
                    $"Text: {element.Text.Trim()}\n" +
                    $"Class: {element.GetAttribute("class")}\n" +
                    $"Role: {element.GetAttribute("role")}\n" +
                    $"Expanded: {element.GetAttribute("aria-expanded")}\n" +
                    $"HTML: {element.GetAttribute("outerHTML")}\n" +
                    "----------------------------------------");
            }
            catch (StaleElementReferenceException)
            {
                continue;
            }
        }

        var file = Path.Combine(
            output,
            "navigation-controls.txt");

        File.WriteAllLines(file, lines);

        Console.WriteLine(
            $"Navigation diagnostics saved: {file}");

        Console.WriteLine(
            $"Navigation controls found: {lines.Count}");
    }

    // ==========================================
    // 6. Footer Diagnostics
    // ==========================================

    public void DiagnoseFooter()
    {
        var output = GetDiagnosticDirectory();

        var footers = GetFooterElements();

        var lines = new List<string>();

        foreach (var footer in footers)
        {
            try
            {
                lines.Add(
                    $"Tag: {footer.TagName}\n" +
                    $"Text: {footer.Text}\n" +
                    $"HTML: {footer.GetAttribute("outerHTML")}\n" +
                    "----------------------------------------");
            }
            catch (StaleElementReferenceException)
            {
                continue;
            }
        }

        var file = Path.Combine(
            output,
            "footer-controls.txt");

        File.WriteAllLines(file, lines);

        Console.WriteLine(
            $"Footer diagnostics saved: {file}");

        Console.WriteLine(
            $"Footer containers found: {lines.Count}");
    }

    // ==========================================
    // 7. Language Selector Diagnostics
    // ==========================================

    public void DiagnoseLanguageSelector()
    {
        var output = GetDiagnosticDirectory();

        Console.WriteLine(
            $"Current URL: {driver.Url}");

        Console.WriteLine(
            $"Page title: {driver.Title}");

        var screenshotPath = Path.Combine(
            output,
            "language-debug.png");

        var htmlPath = Path.Combine(
            output,
            "language-debug.html");

        var controlsPath = Path.Combine(
            output,
            "language-controls.txt");

        ((ITakesScreenshot)driver)
            .GetScreenshot()
            .SaveAsFile(screenshotPath);

        File.WriteAllText(
            htmlPath,
            driver.PageSource);

        var elements = driver.FindElements(
            By.XPath(
                "//*[self::button or self::a or " +
                "self::select or @role='button' " +
                "or @role='combobox' " +
                "or @aria-haspopup]"));

        var lines = new List<string>();

        foreach (var element in elements)
        {
            try
            {
                if (!element.Displayed)
                    continue;

                lines.Add(
                    $"Tag: {element.TagName} | " +
                    $"Text: {element.Text.Trim()} | " +
                    $"Aria: {element.GetAttribute("aria-label")} | " +
                    $"Title: {element.GetAttribute("title")} | " +
                    $"Href: {element.GetAttribute("href")}");
            }
            catch (StaleElementReferenceException)
            {
                continue;
            }
        }

        File.WriteAllLines(
            controlsPath,
            lines);

        Console.WriteLine(
            $"Language controls found: {lines.Count}");

        Console.WriteLine(
            $"Diagnostic output: {output}");
    }

    // ==========================================
    // 8. Diagnostic Directory
    // ==========================================

    private static string GetDiagnosticDirectory()
    {
        var output = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            "LocalizationArtifacts");

        Directory.CreateDirectory(output);

        Console.WriteLine(
            $"Diagnostic directory: {output}");

        return output;
    }
}
