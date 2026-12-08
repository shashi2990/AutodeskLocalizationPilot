using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using AutodeskLocalizationPilot.Pages;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Support.UI;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>
/// Localization pilot: validates one target language against the source language (English).
/// The fixture runs once per language in languages.json (filter with LANGUAGES=DEU,ITA).
/// The browser capture runs once in <see cref="CaptureBothLanguages"/>; each validation area is then
/// reported as its own test, so a failing area (e.g. hyperlinks) shows as failed on its own while
/// the other areas still show as passed.
/// </summary>
[TestFixtureSource(typeof(LanguageMatrix), nameof(LanguageMatrix.Fixtures))]
[AllureNUnit]
[Category("Live")]
public sealed class LocalizationPilotTests
{
    private readonly LocaleInfo target;
    private readonly LanguageSettings settings = LanguageMatrix.Settings;
    private LocaleInfo source => settings.Source;

    public LocalizationPilotTests(LocaleInfo target) => this.target = target;

    private const string PageSection = "Page content";
    private const string NavigationSection = "Navigation";
    private const string FooterSection = "Footer";
    private const string LayoutSection = "Cross-language layout";
    private const string UiLayoutSection = "UI layout";
    private const string ClippingSection = "Text clipping";
    private const string HyperlinkSection = "Hyperlinks";
    private const string TranslationSection = "Translation";
    private const string MenuSection = "Header tabs and menus";
    private const string PageAvailabilitySection = "Pages: availability";
    private const string PageLayoutSection = "Pages: cross-language layout";
    private const string PageUiSection = "Pages: UI layout";
    private const string PageClippingSection = "Pages: clipping and overflow";
    private const string PageLinkSection = "Pages: hyperlinks";
    private const string PageTranslationSection = "Pages: translation review";
    private const string ImageSection = "Images";
    private const string PageImageSection = "Pages: images";
    private const string GlyphSection = "Fonts and encoding";
    private const string PageGlyphSection = "Pages: fonts and encoding";
    private string HelpOrigin => settings.BaseUrl;
    private const string SetupSection = "Setup";

    private IWebDriver driver = null!;
    private string output = null!;
    private Exception? captureError;

    // Results per section, filled once by the capture and read by the section tests.
    private readonly Dictionary<string, List<CiCheck>> checks = new();
    private readonly Dictionary<string, List<(string Name, string Mime, string? Path, string? Text)>> attachments = new();

    private sealed record CiCheck(string Section, string Name, bool Failed, string Detail);
    private sealed record PageImageRow(string Page, string TargetPageUrl, string Status, string Category,
        string TargetSrc, string TargetAlt, string SourceAlt, string Reason);
    private sealed record PageLinkVerdict(string Page, string TargetPageUrl, string EnglishText, string TargetText,
        string EnglishUrl, string TargetUrl, string EnglishHttpStatus, string TargetHttpStatus,
        string HttpStatusVerdict, string FinalStatus, string Category, string Reason);

    // ------------------------------------------------------------------
    // Section tests (run in this order; each reports only its own area)
    // ------------------------------------------------------------------

    [Test, Order(1), Description("Target-language text was captured and the page does not overflow horizontally")]
    public void Page_Content_And_Overflow() => AssertSection(PageSection);

    [Test, Order(2), Description("Navigation tree captured completely; structure and expand/collapse match")]
    public void Navigation_Menu() => AssertSection(NavigationSection);

    [Test, Order(3), Description("Footer present; every source footer link has a target-language counterpart")]
    public void Footer() => AssertSection(FooterSection);

    [Test, Order(4), Description("Alignment, font and position of matching elements are consistent across languages")]
    public void Cross_Language_Layout() => AssertSection(LayoutSection);

    [Test, Order(5), Description("No UI layout findings on the target page that are not also on the source page")]
    public void UI_Layout() => AssertSection(UiLayoutSection);

    [Test, Order(6), Description("No text clipping introduced by the target language")]
    public void Text_Clipping() => AssertSection(ClippingSection);

    [Test, Order(7), Description("No target links pointing at the source locale and no browser-confirmed broken links")]
    public void Hyperlinks() => AssertSection(HyperlinkSection);

    [Test, Order(8), Description("Approved translations match exactly; machine-translation comparison is review only")]
    public void Translation_Review() => AssertSection(TranslationSection);

    [Test, Order(9), Description("Every header tab/dropdown opens and closes; items match between languages")]
    public void Header_Tabs_And_Menus() => AssertSection(MenuSection);

    [Test, Order(10), Description("Every topic page and menu page loads in the source and target language")]
    public void Pages_Availability() => AssertSection(PageAvailabilitySection);

    [Test, Order(11), Description("Cross-language layout on every page")]
    public void Pages_Cross_Language_Layout() => AssertSection(PageLayoutSection);

    [Test, Order(12), Description("No UI layout findings new in the target language on any page")]
    public void Pages_UI_Layout() => AssertSection(PageUiSection);

    [Test, Order(13), Description("No clipping or horizontal overflow introduced by the target language on any page")]
    public void Pages_Clipping_And_Overflow() => AssertSection(PageClippingSection);

    [Test, Order(14), Description("Every link on every page works in the target language and points to its locale")]
    public void Pages_Hyperlinks() => AssertSection(PageLinkSection);

    [Test, Order(15), Description("Strings left in English on target pages (review only; never fails)")]
    public void Pages_Translation_Review() => AssertSection(PageTranslationSection);

    [Test, Order(16), Description("Homepage images load in the target language and have localized alt text")]
    public void Images() => AssertSection(ImageSection);

    [Test, Order(17), Description("Images on every page load in the target language and have localized alt text")]
    public void Pages_Images() => AssertSection(PageImageSection);

    [Test, Order(18), Description("UTF-8, html lang, no missing glyphs (tofu), no U+FFFD or mojibake on the homepage")]
    public void Fonts_And_Encoding() => AssertSection(GlyphSection);

    [Test, Order(19), Description("No missing glyphs, U+FFFD or mojibake on any page (languages with CheckGlyphs)")]
    public void Pages_Fonts_And_Encoding() => AssertSection(PageGlyphSection);

    private void AssertSection(string section)
    {
        // Tag the Allure result with the language being tested.
        try
        {
            // "locale", not "language": Allure already uses "language" for the programming language (C#).
            // Grouping by language comes from the fixture name, e.g. LocalizationPilotTests(ITA).
            AllureApi.AddLabel("locale", $"{target.Code} ({target.Name})");
            // Filterable in the report: tag "CHS" (search box / Suites filter) and feature "Chinese (Simplified) (CHS)" (Behaviors tab).
            AllureApi.AddLabel("tag", target.Code);
            AllureApi.AddLabel("feature", $"{target.Name} ({target.Code})");
        }
        catch (Exception ex) { TestContext.Out.WriteLine("Allure label skipped: " + ex.Message); }
        AttachSection(section);
        if (captureError != null)
        {
            AttachSection(SetupSection);
            Assert.Fail($"Browser capture did not finish, so '{section}' could not be validated: " +
                $"{captureError.GetType().Name}: {captureError.Message}");
        }
        var sectionChecks = checks.TryGetValue(section, out var list) ? list : new List<CiCheck>();
        foreach (var check in sectionChecks)
            TestContext.Out.WriteLine($"{(check.Failed ? "FAIL" : "PASS")}  {check.Name}: {check.Detail}");
        Assert.Multiple(() =>
        {
            foreach (var check in sectionChecks)
                Assert.That(check.Failed, Is.False, $"{check.Name}: {check.Detail}");
        });
    }

    // ------------------------------------------------------------------
    // One shared browser capture
    // ------------------------------------------------------------------

    [OneTimeSetUp]
    public async Task CaptureBothLanguages()
    {
        // LOCALIZATION_ARTIFACTS_DIR (optional) moves the root, e.g. "results" → results/<run>/CHS/. Default as before.
        var root = Environment.GetEnvironmentVariable("LOCALIZATION_ARTIFACTS_DIR");
        root = string.IsNullOrWhiteSpace(root)
            ? Path.Combine(TestContext.CurrentContext.WorkDirectory, "LocalizationArtifacts")
            : Path.GetFullPath(root, TestContext.CurrentContext.WorkDirectory);
        output = Path.Combine(root, LanguageMatrix.RunStamp, target.Code);
        Directory.CreateDirectory(output);
        // Chinese progress messages must not turn into "???" in the Windows console.
        try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
        try
        {
            StartBrowser();
            await RunCaptureAndValidation();
        }
        catch (Exception ex)
        {
            captureError = ex;
            SaveFailureState(ex);
        }
    }

    [OneTimeTearDown]
    public void CloseBrowser()
    {
        try { driver?.Quit(); } catch (WebDriverException) { }
        driver?.Dispose();
    }

    private void StartBrowser()
    {
        var options = new ChromeOptions();
        bool headless = string.Equals(Environment.GetEnvironmentVariable("HEADLESS"),
            "true", StringComparison.OrdinalIgnoreCase);
        if (headless)
        {
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1920,1080");
        }
        else options.AddArgument("--start-maximized");
        // The WebDriver HTTP command timeout defaults to 60 s, which would cut off the
        // long-running navigation traversal script; keep it above that script's budget.
        driver = new ChromeDriver(ChromeDriverService.CreateDefaultService(), options,
            NavigationAudit.RequiredCommandTimeout);
        if (!headless) driver.Manage().Window.Maximize();
        driver.Manage().Timeouts().PageLoad = TimeSpan.FromSeconds(60);
        driver.Manage().Timeouts().AsynchronousJavaScript = TimeSpan.FromMinutes(4);
    }

    private async Task RunCaptureAndValidation()
    {
        // ---------------- Source language (English) ----------------
        foreach (var locale in settings.Targets) FooterAudit.AddLocaleSegments(locale);
        var page = new HelpPage(driver, settings);
        page.OpenSource();
        WaitForNavigation();
        var en = WaitForContent();
        if (!LanguageSettings.HasLocale(driver.Url, source.Code))
            throw new InvalidOperationException($"Expected a {source.Name} (/{source.Code}/) URL but got {driver.Url}");
        var enLayout = LayoutAudit.Capture(driver);
        var uiOptions = LoadUiLayoutOptions();
        var enUiLayout = UiLayoutAudit.Capture(driver, "AutoCAD Help Home", source.Code, output, uiOptions);
        SaveJson(UiLayoutSection, $"{source.Code} UI Layout Issues", $"{source.FilePrefix}-ui-layout-issues.json", enUiLayout);
        if (enUiLayout.HighlightedScreenshot is { } enMarked) AttachFile(UiLayoutSection, $"{source.Code} highlighted layout", "image/png", enMarked);
        var enCapture = NavigationAudit.CaptureDetailed(driver, id => CaptureMenuFailure(source.Code, id));
        var enNavigation = enCapture.Items;
        SaveJson(NavigationSection, $"{source.Name} Navigation Capture Status", $"{source.FilePrefix}-navigation-status.json", enCapture);
        var enFooter = FooterAudit.Capture(driver, source.Code);
        var enLinks = HyperlinkAudit.Capture(driver, source.Code);
        var enImages = CaptureImages(source);
        var enGlyphs = CaptureGlyphs(source);
        var enMenus = HomepageMenuAudit.Capture(driver);
        SaveJson(MenuSection, $"{source.Name} header menus", $"{source.FilePrefix}-menus.json", enMenus);
        SaveJson(ImageSection, $"{source.Name} images", $"{source.FilePrefix}-images.json", enImages);
        var enShot = Screenshot($"{source.FilePrefix}.png");
        SavePage(source.Name, $"{source.FilePrefix}.json", en, enShot);
        SaveJson(LayoutSection, $"{source.Name} Layout", $"{source.FilePrefix}-layout.json", enLayout);
        SaveJson(NavigationSection, $"{source.Name} Navigation", $"{source.FilePrefix}-navigation.json", enNavigation);
        SaveJson(FooterSection, $"{source.Name} Footer", $"{source.FilePrefix}-footer.json", enFooter);

        var englishStrings = en.GetProperty("strings").EnumerateArray()
            .Select(x => x.GetProperty("text").GetString() ?? "")
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        var translator = new TranslationService(target.TranslatorCode, source.TranslatorCode);
        var translated = new Dictionary<string, string>();
        bool translatorException = false;
        if (!translator.IsConfigured)
            AttachText(TranslationSection, "Translator not configured",
                "AZURE_TRANSLATOR_KEY / AZURE_TRANSLATOR_REGION not set; translation results are review-only unless required.");
        else
        {
            try { translated = await translator.TranslateAllAsync(englishStrings); }
            catch (Exception)
            {
                translatorException = true;
                AttachText(TranslationSection, "Translator error", "Translation request or response processing failed; see sanitized coverage status.");
            }
            if (translator.Errors.Count > 0)
                AttachText(TranslationSection, "Translator batch errors", string.Join("\n", translator.Errors));
        }
        int translatedCount = translated.Count(x => !string.IsNullOrWhiteSpace(x.Value));
        bool complete = translator.IsConfigured && !translatorException && translator.Errors.Count == 0
            && englishStrings.Count > 0 && translatedCount == englishStrings.Count;
        string coverageStatus = complete ? "COMPLETE" : TranslationService.IsRequired ? "FAILED" : "REVIEW";
        AddCheck(TranslationSection, "Azure machine-translation coverage", TranslationService.IsRequired && !complete,
            $"{coverageStatus}: {translatedCount}/{englishStrings.Count} strings; configured={translator.IsConfigured}; batch errors={translator.Errors.Count}");
        SaveJson(TranslationSection, "Azure translation coverage", "azure-translation-coverage.json", new
        {
            Status = coverageStatus, Required = TranslationService.IsRequired, Configured = translator.IsConfigured,
            Requested = englishStrings.Count, Translated = translatedCount, Errors = translator.Errors.Count
        });
        SaveJson(TranslationSection, $"Generated {target.Name} translations", $"generated-translations-{target.Culture}.json", translated);

        // ---------------- Target language ----------------
        page.SwitchTo(target);
        WaitForNavigation();
        var de = WaitForContent();
        if (!LanguageSettings.HasLocale(driver.Url, target.Code))
            throw new InvalidOperationException($"Expected a {target.Name} (/{target.Code}/) URL but got {driver.Url}");
        var deLayout = LayoutAudit.Capture(driver);
        var deUiLayout = UiLayoutAudit.Capture(driver, "AutoCAD Help Home", target.Code, output, uiOptions);
        SaveJson(UiLayoutSection, $"{target.Code} UI Layout Issues", $"{target.FilePrefix}-ui-layout-issues.json", deUiLayout);
        if (deUiLayout.HighlightedScreenshot is { } deMarked) AttachFile(UiLayoutSection, $"{target.Code} highlighted layout", "image/png", deMarked);
        var deCapture = NavigationAudit.CaptureDetailed(driver, id => CaptureMenuFailure(target.Code, id));
        var deNavigation = deCapture.Items;
        SaveJson(NavigationSection, $"{target.Name} Navigation Capture Status", $"{target.FilePrefix}-navigation-status.json", deCapture);
        var deFooter = FooterAudit.Capture(driver, target.Code);
        var deLinks = HyperlinkAudit.Capture(driver, target.Code);
        var deImages = CaptureImages(target);
        var deGlyphs = CaptureGlyphs(target);
        if (deGlyphs != null) SaveJson(GlyphSection, $"{target.Name} glyph and encoding check", $"{target.FilePrefix}-glyphs.json", deGlyphs);
        var newGlyphIssues = deGlyphs == null ? new List<GlyphIssue>() : GlyphAudit.NewInTarget(enGlyphs, deGlyphs);
        if (newGlyphIssues.Count > 0)
        {
            var glyphShot = Path.Combine(output, $"{target.FilePrefix}-glyph-issues.png");
            if (UiLayoutAudit.HighlightAndScreenshot(driver, GlyphAudit.AsMarks(newGlyphIssues, target.Code), glyphShot))
                AttachFile(GlyphSection, $"{target.Code} missing glyphs / encoding problems highlighted", "image/png", glyphShot);
        }
        var deMenus = HomepageMenuAudit.Capture(driver);
        SaveJson(MenuSection, $"{target.Name} header menus", $"{target.FilePrefix}-menus.json", deMenus);
        SaveJson(ImageSection, $"{target.Name} images", $"{target.FilePrefix}-images.json", deImages);
        var deShot = Screenshot($"{target.FilePrefix}.png");
        SavePage(target.Name, $"{target.FilePrefix}.json", de, deShot);
        SaveJson(LayoutSection, $"{target.Name} Layout", $"{target.FilePrefix}-layout.json", deLayout);
        SaveJson(NavigationSection, $"{target.Name} Navigation", $"{target.FilePrefix}-navigation.json", deNavigation);
        SaveJson(FooterSection, $"{target.Name} Footer", $"{target.FilePrefix}-footer.json", deFooter);

        // ---------------- Page content and overflow ----------------
        int germanStrings = de.GetProperty("strings").GetArrayLength();
        bool overflow = PageAudit.HasHorizontalOverflow(de);
        var diff = Path.Combine(output, "visual-diff.png");
        var ratio = VisualDiff.SaveDifference(enShot, deShot, diff);
        AttachFile(PageSection, "Raw visual diff (diagnostic only)", "image/png", diff);
        AddCheck(PageSection, $"{target.Name} strings extracted", germanStrings == 0,
            $"{englishStrings.Count} {source.Name} / {germanStrings} {target.Name} strings");
        AddCheck(PageSection, $"{target.Name} horizontal overflow", overflow,
            overflow ? "Document wider than viewport" : $"No overflow; pixel difference {ratio:P2} (diagnostic)");

        // ---------------- Translation ----------------
        var (approved, approvedProblem) = LoadApprovedTranslations();
        var normalizer = target.Normalizer;
        var translations = TranslationAudit.Compare(en, de, translated, approved, normalizer, target.ExpectedScript);
        var translationsCsv = Path.Combine(output, "translation-results.csv");
        TranslationAudit.WriteCsv(translationsCsv, translations);
        AttachFile(TranslationSection, $"Every {source.Name} string validation", "text/csv", translationsCsv);
        SaveJson(TranslationSection, "Translation Validation JSON", "translation-results.json", translations);
        var wrongTranslations = translations.Where(TranslationAudit.IsFailure).ToList();
        if (approvedProblem != null)
            AddCheck(TranslationSection, "Approved translations file readable", target.ApprovedTranslationsReviewed, approvedProblem);
        // Until a linguist has signed off the TestData file (ApprovedTranslationsReviewed in languages.json),
        // mismatches are listed but do not fail the run.
        var reviewedLabel = target.ApprovedTranslationsReviewed ? "" : " (file not yet signed off by a linguist: review only)";
        AddCheck(TranslationSection, $"Approved {target.Name} translations match ({Path.GetFileName(target.ExpectedTranslations)}){reviewedLabel}",
            target.ApprovedTranslationsReviewed && wrongTranslations.Count > 0,
            $"{approved.Count} approved strings; matched {translations.Count(x => x.Status == "APPROVED_MATCH")}, " +
            $"missing {translations.Count(x => x.Status == "MISSING_TRANSLATION")}, incorrect {translations.Count(x => x.Status == "INCORRECT_TRANSLATION")}, " +
            $"not found on page {translations.Count(x => x.Status == "APPROVED_NOT_FOUND_REVIEW")}" +
            Examples(wrongTranslations.Select(x => $"{x.Status} '{x.English}': actual '{x.ActualTranslation}', expected '{x.ExpectedTranslation}'"), 10));
        // Requirement view of the approved strings: Matched / Incorrect / Missing (still in English, empty or absent).
        var approvedRows = translations.Where(x => x.Status is "APPROVED_MATCH" or "INCORRECT_TRANSLATION" or "MISSING_TRANSLATION" or "APPROVED_NOT_FOUND_REVIEW").ToList();
        object Row(TranslationResult x) => new { Source = x.English, Expected = x.ExpectedTranslation, Actual = x.ActualTranslation, x.Status, x.Diagnostic };
        SaveJson(TranslationSection, $"{target.Name} translation summary (matched / incorrect / missing)", "translation-summary.json", new
        {
            Language = target.Code,
            ExpectedFile = target.ExpectedTranslations,
            Enforced = target.ApprovedTranslationsReviewed,
            Matched = approvedRows.Where(x => x.Status == "APPROVED_MATCH").Select(Row).ToList(),
            Incorrect = approvedRows.Where(x => x.Status == "INCORRECT_TRANSLATION").Select(Row).ToList(),
            Missing = approvedRows.Where(x => x.Status is "MISSING_TRANSLATION" or "APPROVED_NOT_FOUND_REVIEW").Select(Row).ToList(),
        });
        if (!string.IsNullOrWhiteSpace(target.ExpectedScript))
        {
            var noScript = translations.Where(x => x.English.Length > 0 && TextNormalizer.LooksUntranslated(x.ActualTranslation, target.ExpectedScript))
                .Select(x => x.ActualTranslation).Distinct().ToList();
            AddCheck(TranslationSection, $"Homepage strings without {target.ExpectedScript} characters (review)", false,
                $"{noScript.Count} strings (brand, product and command names are expected here)" + Examples(noScript, 10));
        }
        AddCheck(TranslationSection, "Translation statuses (machine-translation comparison is review only)", false,
            string.Join(", ", translations.GroupBy(x => x.Status).Select(g => $"{g.Key}={g.Count()}")));

        // ---------------- Cross-language layout ----------------
        var layoutSettings = target.Layout?.Apply() ?? new LayoutSettings();
        var layouts = LayoutAudit.Compare(enLayout, deLayout, layoutSettings, source.Code, target.Code);
        var layoutsCsv = Path.Combine(output, "layout-results.csv");
        LayoutAudit.WriteCsv(layoutsCsv, layouts);
        AttachFile(LayoutSection, "Layout Validation CSV", "text/csv", layoutsCsv);
        SaveJson(LayoutSection, "Layout Validation JSON", "layout-results.json", layouts);
        var layoutFailures = layouts.Where(x => x.Status == "FAIL").ToList();
        if (layoutFailures.Count > 0)
            SaveJson(LayoutSection, "Layout Failures", "layout-failures.json", layoutFailures);
        AddCheck(LayoutSection, "Cross-language layout", layoutFailures.Count > 0,
            $"PASS {layouts.Count(x => x.Status == "PASS")}, FAIL {layoutFailures.Count}, REVIEW {layouts.Count(x => x.Status == "REVIEW")}" +
            Examples(layoutFailures.Select(x => $"{x.Check} '{x.EnglishText}': {x.Details}")));

        // ---------------- UI layout ----------------
        var uiIssues = enUiLayout.Issues.Concat(deUiLayout.Issues).ToList();
        // Findings already present on the English page are a baseline trait of the site, not
        // localization defects. Set STRICT_UI_LAYOUT=true to fail on every finding instead.
        var newTargetUiIssues = UiLayoutAudit.NewInTarget(enUiLayout.Issues, deUiLayout.Issues);
        bool strictUiLayout = string.Equals(Environment.GetEnvironmentVariable("STRICT_UI_LAYOUT"),
            "true", StringComparison.OrdinalIgnoreCase);
        SaveJson(UiLayoutSection, "UI Layout Issues Combined", "ui-layout-issues.json", uiIssues);
        SaveCsv(UiLayoutSection, "UI Layout Issues CSV", "ui-layout-issues.csv", uiIssues);
        SaveJson(UiLayoutSection, $"UI Layout Issues New In {target.Name}", $"ui-layout-new-in-{target.FilePrefix}.json", newTargetUiIssues);
        var failingUi = strictUiLayout ? uiIssues : newTargetUiIssues;
        AddCheck(UiLayoutSection, "UI layout scan complete", !(enUiLayout.Complete && deUiLayout.Complete),
            $"{source.Code}: {enUiLayout.Reason} ({enUiLayout.InspectedElements} elements); {target.Code}: {deUiLayout.Reason} ({deUiLayout.InspectedElements} elements)");
        AddCheck(UiLayoutSection, strictUiLayout ? $"UI layout findings (all {source.Code}+{target.Code}, strict)" : $"UI layout findings new in {target.Code}",
            failingUi.Count > 0,
            $"{source.Code} {enUiLayout.Issues.Count}, {target.Code} {deUiLayout.Issues.Count}, new in {target.Code} {newTargetUiIssues.Count}" +
            Examples(failingUi.Select(x => $"{x.Language} {x.Type} {x.Element}")));

        // ---------------- Text clipping ----------------
        var newlyClipped = PageAudit.NewlyClipped(en, de);
        if (newlyClipped.Count > 0)
            SaveJson(ClippingSection, $"Clipping New In {target.Name}", $"clipping-new-in-{target.FilePrefix}.json", newlyClipped);
        AddCheck(ClippingSection, $"Text clipping new in {target.Name}", newlyClipped.Count > 0,
            $"{newlyClipped.Count} elements" + Examples(newlyClipped));

        // ---------------- Navigation ----------------
        bool navigationComplete = enCapture.Complete && deCapture.Complete;
        var navigation = navigationComplete
            ? NavigationAudit.Compare(enNavigation, deNavigation, source.Code, target.Code)
            : new List<NavigationIssue>();
        SaveJson(NavigationSection, "Navigation Validation JSON", "navigation-results.json", navigation);
        SaveCsv(NavigationSection, "Navigation Validation CSV", "navigation-results.csv", navigation);
        var navigationFailures = navigation.Where(x => x.Status == "FAIL").ToList();
        AddCheck(NavigationSection, "Navigation capture complete", !navigationComplete,
            $"{source.Code}: {enCapture.Reason} ({enNavigation.Count} nodes); {target.Code}: {deCapture.Reason} ({deNavigation.Count} nodes)");
        AddCheck(NavigationSection, "Navigation structure/interaction", navigationComplete && navigationFailures.Count > 0,
            $"{navigationFailures.Count} FAIL of {navigation.Count}" +
            Examples(navigationFailures.Select(x => $"{x.Category} '{x.EnglishText}' / '{x.TargetText}'")));

        // ---------------- Footer ----------------
        var footer = FooterAudit.Compare(enFooter, deFooter);
        SaveJson(FooterSection, "Footer Validation JSON", "footer-results.json", footer);
        SaveCsv(FooterSection, "Footer Validation CSV", "footer-results.csv", footer);
        var footerFailures = footer.Where(x => x.Status == "FAIL").ToList();
        AddCheck(FooterSection, "Footer structure", footerFailures.Count > 0,
            $"Links {source.Code}/{target.Code} {enFooter.Links.Count}/{deFooter.Links.Count}; {footerFailures.Count} FAIL" +
            Examples(footerFailures.Select(x => $"{x.Category} '{x.EnglishText}'")));

        // ---------------- Hyperlinks ----------------
        await ValidateHyperlinks(enLinks, deLinks);

        // ---------------- Images ----------------
        var imageResults = ImageAudit.Compare(enImages, deImages, source.Code, target.Code);
        SaveCsv(ImageSection, "Image validation CSV", "image-results.csv", imageResults);
        var imageFailures = imageResults.Where(x => x.Status == "FAIL").ToList();
        var imageReviews = imageResults.Where(x => x.Status == "REVIEW").ToList();
        AddCheck(ImageSection, "Images load and keep alt text", imageFailures.Count > 0,
            $"{deImages.Count} {target.Code} images: PASS {imageResults.Count(x => x.Status == "PASS")}, FAIL {imageFailures.Count}" +
            Examples(imageFailures.Select(x => $"{x.Category}: {x.Reason}")));
        AddCheck(ImageSection, "Images to review (alt text identical to source, source-language image)", false,
            $"{imageReviews.Count} images" + Examples(imageReviews.Select(x => $"{x.Category}: {x.Reason}")));

        // ---------------- Fonts and encoding ----------------
        if (deGlyphs != null)
        {
            // For languages without CheckGlyphs (DEU, ITA) these are informational, so their results stay as before.
            bool enforce = target.CheckGlyphs;
            AddCheck(GlyphSection, "Page encoding is UTF-8", enforce && !GlyphAudit.IsUtf8(deGlyphs), $"Declared charset: {deGlyphs.Charset}");
            AddCheck(GlyphSection, $"html lang is '{target.Culture}…'", enforce && !deGlyphs.Lang.StartsWith(target.Culture, StringComparison.OrdinalIgnoreCase),
                $"html lang=\"{deGlyphs.Lang}\"");
            AddCheck(GlyphSection, enforce ? "No missing glyphs, U+FFFD or mojibake" : "Encoding problems (informational for this language)",
                enforce && newGlyphIssues.Count > 0,
                (target.CheckGlyphs ? $"{deGlyphs.CheckedCharacters} distinct characters rendered and checked" + (deGlyphs.Complete ? "" : " (cap reached)") +
                    $"; fonts used: {string.Join(" | ", deGlyphs.FontsForNonLatin.Take(3))}; " : "Glyph rendering not checked (CheckGlyphs=false); ") +
                $"{newGlyphIssues.Count} problems" + Examples(newGlyphIssues.Select(i => $"{i.Type} {i.Character} {i.CodePoint} in '{i.Text}' (font {i.Font})"), 10));
        }

        // ---------------- Header tabs/menus ----------------
        var menuIssues = HomepageMenuAudit.Compare(enMenus, deMenus, source.Code, target.Code);
        SaveCsv(MenuSection, "Header menu validation CSV", "menu-results.csv", menuIssues);
        var menuFailures = menuIssues.Where(x => x.Status == "FAIL").ToList();
        AddCheck(MenuSection, "Header menus found", enMenus.Count == 0,
            $"{source.Code}: {string.Join(", ", enMenus.Select(m => $"{m.Label} ({m.Items.Count} items)"))}; " +
            $"{target.Code}: {string.Join(", ", deMenus.Select(m => $"{m.Label} ({m.Items.Count} items)"))}");
        AddCheck(MenuSection, "Menus open/close and items match", menuFailures.Count > 0,
            $"{menuIssues.Count(x => x.Status == "PASS")} items match, {menuFailures.Count} FAIL, " +
            $"{menuIssues.Count(x => x.Status == "REVIEW")} REVIEW (label same as {source.Name})" +
            Examples(menuFailures.Select(x => $"{x.Category} {x.Menu} #{x.ItemIndex} '{x.EnglishText}' / '{x.TargetText}': {x.Reason}")));

        // ---------------- Navigation topic links ----------------
        await ValidateNavigationLinks(enNavigation, deNavigation);

        // ---------------- Every page, both languages ----------------
        await ValidatePages(enNavigation, deNavigation, enMenus, deMenus, uiOptions);

        // ---------------- Overall summary (attached to every section) ----------------
        var all = checks.Values.SelectMany(x => x).ToList();
        SaveJson(PageSection, "CI Failure Policy", "ci-failure-policy.json", new
        {
            StrictUiLayout = strictUiLayout,
            MachineTranslationIsReviewOnly = true,
            ApprovedTranslationsFail = target.ApprovedTranslationsReviewed,
            Language = target.Code,
            Sections = checks.Select(kv => new { Section = kv.Key, Failed = kv.Value.Any(c => c.Failed), Checks = kv.Value })
        });
        var summary = string.Join("\n", checks.Select(kv =>
            $"{(kv.Value.Any(c => c.Failed) ? "FAIL" : "PASS")}  {kv.Key}\n" +
            string.Join("\n", kv.Value.Select(c => $"      {(c.Failed ? "x" : "-")} {c.Name}: {c.Detail}"))));
        File.WriteAllText(Path.Combine(output, "summary.txt"), summary);
        AttachText(PageSection, "Localization Validation Summary", summary);
        TestContext.Out.WriteLine(summary);
    }

    private async Task ValidateHyperlinks(List<HyperlinkItem> enLinks, List<HyperlinkItem> deLinks)
    {
        var httpChecks = await HyperlinkAudit.CheckUrlsAsync(enLinks.Concat(deLinks));
        var hyperlinks = HyperlinkAudit.Compare(enLinks, deLinks, httpChecks, target.Code, source.Code, target.Code);
        var untranslatedLinkText = hyperlinks.Where(x => x.TargetText.Length > 0 && x.EnglishText.Length > 0 &&
            (TextNormalizer.LooksUntranslated(x.TargetText, target.ExpectedScript) ||
             (System.Text.RegularExpressions.Regex.IsMatch(x.EnglishText, @"\p{L}{3,}") && target.Normalizer.ExactEqual(x.EnglishText, x.TargetText))))
            .Select(x => $"'{x.TargetText}' -> {x.TargetUrl}").Distinct().ToList();
        AddCheck(HyperlinkSection, "Link text identical to English or without the target script (review)", false,
            $"{untranslatedLinkText.Count} links (brand and product names are expected here)" + Examples(untranslatedLinkText, 10));
        var hyperlinkCsv = Path.Combine(output, "hyperlink-results.csv");
        HyperlinkAudit.WriteCsv(hyperlinkCsv, hyperlinks);
        AttachFile(HyperlinkSection, "Hyperlink HTTP Validation CSV", "text/csv", hyperlinkCsv);
        SaveJson(HyperlinkSection, "Hyperlink HTTP Validation JSON", "hyperlink-results.json", hyperlinks);

        var browserCache = new Dictionary<string, BrowserLinkResult>(StringComparer.Ordinal);
        var browserResults = new List<object>();
        var confirmed = new List<string>();
        int screenshotIndex = 0;
        int budgetExhausted = 0;
        const int maxBrowserVerifications = 30; // each one launches a separate Chrome
        BrowserLinkResult VerifyCached(string url)
        {
            if (browserCache.TryGetValue(url, out var cached)) return cached;
            if (browserCache.Count >= maxBrowserVerifications)
            {
                budgetExhausted++;
                return new BrowserLinkResult(url, "REVIEW", "", "",
                    $"Browser verification budget ({maxBrowserVerifications} URLs) exhausted");
            }
            var screenshot = Path.Combine(output, $"hyperlink-browser-{++screenshotIndex}.png");
            var result = BrowserLinkVerifier.Verify(url, screenshot);
            browserCache[url] = result;
            if (File.Exists(screenshot))
                AttachFile(HyperlinkSection, $"Hyperlink browser {screenshotIndex}: {url}", "image/png", screenshot);
            return result;
        }
        foreach (var link in hyperlinks.Where(HyperlinkAudit.IsConfirmedWithoutBrowser))
        {
            // Reachability is not the problem (e.g. target link still points to /ENU/),
            // so a browser re-check cannot clear it.
            confirmed.Add($"{link.Category} '{link.TargetText}' -> {link.TargetUrl}");
            browserResults.Add(new
            {
                link.EnglishText,
                link.TargetText,
                link.EnglishUrl,
                link.TargetUrl,
                FinalStatus = "FAIL",
                Category = link.Category,
                Reason = link.Reason
            });
        }
        foreach (var link in hyperlinks.Where(HyperlinkAudit.NeedsBrowserVerification))
        {
            var englishBrowser = VerifyCached(link.EnglishUrl);
            var targetBrowser = VerifyCached(link.TargetUrl);
            var (status, category) = HyperlinkAudit.CombineBrowser(englishBrowser.Status, targetBrowser.Status);
            if (status == "FAIL")
                confirmed.Add($"{category} '{link.TargetText}' -> {link.TargetUrl} ({targetBrowser.Reason})");
            browserResults.Add(new
            {
                link.EnglishText,
                link.TargetText,
                link.EnglishUrl,
                link.TargetUrl,
                link.EnglishHttpStatus,
                link.TargetHttpStatus,
                EnglishBrowser = englishBrowser,
                TargetBrowser = targetBrowser,
                FinalStatus = status,
                Category = category
            });
        }
        SaveJson(HyperlinkSection, "Hyperlink Browser Verification", "hyperlink-browser-verification.json", browserResults);
        AddCheck(HyperlinkSection, "Confirmed hyperlink failures", confirmed.Count > 0,
            $"{hyperlinks.Count} links compared; HTTP FAIL {hyperlinks.Count(x => x.Status == "FAIL")}; " +
            $"confirmed {confirmed.Count}; not browser-checked (budget) {budgetExhausted}" + Examples(confirmed, 10));
    }

    private async Task ValidateNavigationLinks(List<NavigationItem> en, List<NavigationItem> de)
    {
        var urls = en.Concat(de).Where(x => !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => PagePairAudit.Absolute(HelpOrigin, x.Url)).Distinct().ToList();
        TestContext.Progress.WriteLine($"[{target.Code}] Checking {urls.Count} navigation topic links ({source.Code} + {target.Code})...");
        var httpChecks = await HyperlinkAudit.CheckUrlsAsync(urls, maxConcurrency: 12);
        var results = NavigationAudit.CompareLinks(en, de, HelpOrigin, httpChecks, LoadScope(), source.Code, target.Code);
        SaveCsv(NavigationSection, "Navigation topic link validation CSV", "navigation-link-results.csv", results);
        var failures = results.Where(x => x.Status == "FAIL").ToList();
        AddCheck(NavigationSection, "Navigation topic links work in both languages", failures.Count > 0,
            $"{results.Count} topics checked: PASS {results.Count(x => x.Status == "PASS")} " +
            $"(of which English-only by design {results.Count(x => x.Category == "ENGLISH_ONLY_BY_DESIGN")}), FAIL {failures.Count}, " +
            $"REVIEW {results.Count(x => x.Status == "REVIEW")}, SKIP {results.Count(x => x.Status == "SKIP")}" +
            Examples(failures.Select(x => $"{x.Category} '{x.TargetText}': {x.Reason}"), 10));
        var reviews = results.Where(x => x.Status == "REVIEW").ToList();
        AddCheck(NavigationSection, "Navigation topic links to review (not a failure)", false,
            $"{reviews.Count} topics" + Examples(reviews.Select(x => $"{x.Category} '{x.EnglishText}': {x.Reason}"), 10));
    }

    private async Task ValidatePages(List<NavigationItem> enNavigation, List<NavigationItem> deNavigation,
        List<MenuCapture> enMenus, List<MenuCapture> deMenus, UiLayoutOptions uiOptions)
    {
        // TOPIC_PAGE_LIMIT: 0 or "all" (default) = every topic page; N = N pages spread across the tree.
        var limitText = Environment.GetEnvironmentVariable("TOPIC_PAGE_LIMIT") ?? "all";
        int limit = int.TryParse(limitText, out var n) ? n : 0;
        int workers = int.TryParse(Environment.GetEnvironmentVariable("PAGE_WORKERS"), out var w) && w > 0 ? w : 4;
        var topics = PagePairAudit.TopicTargets(enNavigation, deNavigation, HelpOrigin, LoadScope(), source.Code, target.Code);
        var selected = PagePairAudit.Sample(topics, limit);
        var targets = PagePairAudit.MenuTargets(enMenus, deMenus, source.Code, target.Code).Concat(selected).ToList();
        TestContext.Progress.WriteLine($"[{target.Code}] Validating {targets.Count} pages in {source.Code} and {target.Code} " +
            $"({selected.Count} of {topics.Count} topics + menu pages) with {workers} browsers...");

        bool workerHeadless = !string.Equals(Environment.GetEnvironmentVariable("PAGE_WORKERS_HEADLESS"), "false",
            StringComparison.OrdinalIgnoreCase);
        var compareOptions = new PageCompareOptions(target.Layout?.Apply(), target.Normalizer, target.ExpectedScript, target.CheckGlyphs);
        var pages = PagePairAudit.Crawl(targets, workers, () => CreateDriver(workerHeadless), uiOptions, output,
            message => TestContext.Progress.WriteLine($"[{target.Code}] {message}"), 50, compareOptions);

        // Page summary (one row per page) and details for pages with problems.
        var rows = pages.Select(p => new
        {
            p.Target.Kind, Page = p.Target.Name, EnglishUrl = p.Target.EnglishUrl, TargetUrl = p.Target.TargetUrl,
            p.Availability, p.AvailabilityCategory, p.AvailabilityReason,
            p.EnglishHttpStatus, p.TargetHttpStatus, p.Overflow,
            NewClipping = p.NewlyClipped.Count, TruncatedByDesign = p.TruncatedByDesign.Count, LayoutFailures = p.LayoutFailures.Count,
            NewUiIssues = p.NewUiIssues.Count, p.UiComplete, SameAsEnglish = p.SameAsEnglish.Count,
            WithoutTargetScript = p.WithoutTargetScript.Count, GlyphIssues = p.GlyphIssues.Count,
            Screenshot = p.Screenshot ?? "", p.Errors
        }).ToList();
        var allSections = new[] { PageAvailabilitySection, PageLayoutSection, PageUiSection, PageClippingSection, PageLinkSection, PageTranslationSection, PageImageSection, PageGlyphSection };
        var csvPath = Path.Combine(output, "page-results.csv");
        WriteCsv(csvPath, rows);
        foreach (var section in allSections) AttachFile(section, "Every page: summary CSV", "text/csv", csvPath);
        SaveJson(PageAvailabilitySection, "Pages with problems (details)", "page-problems.json",
            pages.Where(p => p.Availability != "PASS" || PagePairAudit.HasLayoutProblem(p))
                .Select(p => new { p.Target, p.Availability, p.AvailabilityCategory, p.AvailabilityReason, p.Overflow,
                    p.NewlyClipped, p.LayoutFailures, p.NewUiIssues, p.UiReason, p.Errors, p.Screenshot }).ToList());

        string Label(PagePairResult p) => $"[{p.Target.Kind}] {p.Target.Name}";

        // Availability
        var notChecked = pages.Where(p => p.AvailabilityCategory == "CAPTURE_ERROR").ToList();
        var broken = pages.Where(p => p.Availability == "FAIL").ToList();
        AddCheck(PageAvailabilitySection, "Every page could be checked", notChecked.Count > 0,
            $"{pages.Count - notChecked.Count}/{pages.Count} pages captured" +
            Examples(notChecked.Select(p => $"{Label(p)}: {p.AvailabilityReason}")));
        AddCheck(PageAvailabilitySection, "Pages load in both languages", broken.Count > 0,
            $"PASS {pages.Count(p => p.Availability == "PASS")}, FAIL {broken.Count}, REVIEW {pages.Count(p => p.Availability == "REVIEW")}, " +
            $"English-only (not compared) {pages.Count(p => p.AvailabilityCategory == "ENGLISH_ONLY_BY_DESIGN")}" +
            Examples(broken.Select(p => $"{p.AvailabilityCategory} {Label(p)}: {p.AvailabilityReason}"), 10));
        var reviewPages = pages.Where(p => p.Availability == "REVIEW" && p.AvailabilityCategory != "CAPTURE_ERROR").ToList();
        AddCheck(PageAvailabilitySection, "English pages that do not load (review, not a localization failure)", false,
            $"{reviewPages.Count} pages" + Examples(reviewPages.Select(p => $"{p.AvailabilityCategory} {Label(p)}: {p.AvailabilityReason}"), 10));
        AddCheck(MenuSection, "Menu pages load in both languages",
            pages.Any(p => p.Target.Kind == "Menu page" && p.Availability == "FAIL"),
            $"{pages.Count(p => p.Target.Kind == "Menu page" && p.Availability == "PASS")}/{pages.Count(p => p.Target.Kind == "Menu page")} menu pages load" +
            Examples(pages.Where(p => p.Target.Kind == "Menu page" && p.Availability == "FAIL").Select(p => $"{Label(p)}: {p.AvailabilityReason}")));

        var compared = pages.Where(p => p.Compared).ToList();
        void AttachShots(string section, Func<PagePairResult, bool> relevant)
        {
            foreach (var p in compared.Where(p => p.Screenshot != null && relevant(p)))
                AttachFile(section, $"{target.Code}: {Label(p)}", "image/png", p.Screenshot!);
        }

        // Layout
        var layoutPages = compared.Where(p => p.LayoutFailures.Count > 0).ToList();
        AddCheck(PageLayoutSection, "Cross-language layout on every page", layoutPages.Count > 0,
            $"{compared.Count} pages compared; {layoutPages.Count} with layout FAIL" +
            Examples(layoutPages.Select(p => $"{Label(p)}: {p.LayoutFailures.Count} FAIL, e.g. {p.LayoutFailures[0].Check} '{p.LayoutFailures[0].EnglishText}' ({p.LayoutFailures[0].Details})"), 10));
        AttachShots(PageLayoutSection, p => p.LayoutFailures.Count > 0);

        // UI layout
        var incompleteUi = compared.Where(p => !p.UiComplete).ToList();
        var uiPages = compared.Where(p => p.NewUiIssues.Count > 0).ToList();
        AddCheck(PageUiSection, "UI layout scan complete on every page", incompleteUi.Count > 0,
            $"{compared.Count - incompleteUi.Count}/{compared.Count} complete" + Examples(incompleteUi.Select(p => $"{Label(p)}: {p.UiReason}")));
        AddCheck(PageUiSection, $"No UI layout findings new in {target.Name}", uiPages.Count > 0,
            $"{uiPages.Count} pages with {uiPages.Sum(p => p.NewUiIssues.Count)} new findings" +
            Examples(uiPages.Select(p => $"{Label(p)}: {string.Join(", ", p.NewUiIssues.Take(3).Select(i => $"{i.Type} {i.Element}"))}"), 10));
        AttachShots(PageUiSection, p => p.NewUiIssues.Count > 0);

        // Clipping and overflow
        var clippedPages = compared.Where(p => p.NewlyClipped.Count > 0).ToList();
        var overflowPages = compared.Where(p => p.Overflow).ToList();
        AddCheck(PageClippingSection, $"No text clipping new in {target.Name}", clippedPages.Count > 0,
            $"{clippedPages.Count} pages" + Examples(clippedPages.Select(p =>
                $"{Label(p)}: {p.NewlyClipped.Count} cut-off element(s): {string.Join(" | ", p.NewlyClipped.Take(4))}")));
        var truncatedPages = compared.Where(p => p.TruncatedByDesign.Count > 0).ToList();
        AddCheck(PageClippingSection, $"Text shortened with \"…\" by design, new in {target.Name} (review)", false,
            $"{truncatedPages.Count} pages, {truncatedPages.Sum(p => p.TruncatedByDesign.Count)} elements; the card layout limits lines " +
            $"on purpose, check that the shortened {target.Name} text still reads well" +
            Examples(truncatedPages.Select(p => $"{Label(p)}: {string.Join(" | ", p.TruncatedByDesign.Take(4))}")));
        AddCheck(PageClippingSection, $"No horizontal overflow on {target.Name} pages", overflowPages.Count > 0,
            $"{overflowPages.Count} pages" + Examples(overflowPages.Select(Label)));
        AttachShots(PageClippingSection, p => p.NewlyClipped.Count > 0 || p.Overflow);

        // Images (each broken image URL reported once, with its pages)
        var pageImages = compared.SelectMany(p => p.Images.Select(i => (Page: p, Image: i))).ToList();
        SaveCsv(PageImageSection, "Every image on every page CSV", "page-image-results.csv",
            pageImages.Select(x => new PageImageRow(x.Page.Target.Name, x.Page.Target.TargetUrl, x.Image.Status, x.Image.Category,
                x.Image.TargetSrc, x.Image.TargetAlt, x.Image.SourceAlt, x.Image.Reason)).ToList());
        string Group(IEnumerable<(PagePairResult Page, ImageIssue Image)> rows) => Examples(rows
            .GroupBy(x => (x.Image.Category, Src: x.Image.TargetSrc.Length > 0 ? x.Image.TargetSrc : x.Image.SourceSrc))
            .Select(g => $"{g.Key.Category} {g.Key.Src}, on {g.Select(x => x.Page.Target.Name).Distinct().Count()} page(s): " +
                string.Join(", ", g.Select(x => x.Page.Target.Name).Distinct().Take(3)) + $" ({g.First().Image.Reason})"), 10);
        var brokenImages = pageImages.Where(x => x.Image.Status == "FAIL").ToList();
        AddCheck(PageImageSection, "Images on pages load and keep alt text", brokenImages.Count > 0,
            $"{pageImages.Count} images on {compared.Count} pages; FAIL {brokenImages.Count}" + Group(brokenImages));
        AddCheck(PageImageSection, "Images to review (alt text identical to source, source-language image)", false,
            $"{pageImages.Count(x => x.Image.Status == "REVIEW")} images" + Group(pageImages.Where(x => x.Image.Status == "REVIEW")));

        // Translation (review only)
        var sameTextPages = compared.Where(p => p.SameAsEnglish.Count > 0).OrderByDescending(p => p.SameAsEnglish.Count).ToList();
        AddCheck(PageTranslationSection, "Strings identical to English (review only)", false,
            $"{sameTextPages.Count} of {compared.Count} pages contain {sameTextPages.Sum(p => p.SameAsEnglish.Count)} strings identical to English " +
            "(often command names, product names or code)" +
            Examples(sameTextPages.Select(p => $"{Label(p)}: {string.Join(" | ", p.SameAsEnglish.Take(3))}"), 10));

        if (!string.IsNullOrWhiteSpace(target.ExpectedScript))
        {
            var noScriptPages = compared.Where(p => p.WithoutTargetScript.Count > 0).OrderByDescending(p => p.WithoutTargetScript.Count).ToList();
            AddCheck(PageTranslationSection, $"Strings without {target.ExpectedScript} characters (review only)", false,
                $"{noScriptPages.Count} of {compared.Count} pages contain {noScriptPages.Sum(p => p.WithoutTargetScript.Count)} such strings " +
                "(left in English, or command/product names)" +
                Examples(noScriptPages.Select(p => $"{Label(p)}: {string.Join(" | ", p.WithoutTargetScript.Take(3))}"), 10));
        }

        // Fonts and encoding on every page
        if (target.CheckGlyphs)
        {
            var checkedPages = compared.Where(p => p.GlyphCharactersChecked >= 0).ToList();
            var glyphPages = compared.Where(p => p.GlyphIssues.Count > 0).ToList();
            AddCheck(PageGlyphSection, "No missing glyphs, U+FFFD, mojibake or non-UTF-8 pages", glyphPages.Count > 0,
                $"{checkedPages.Count} pages checked, {checkedPages.Sum(p => p.GlyphCharactersChecked)} characters; {glyphPages.Count} pages with problems" +
                Examples(glyphPages.Select(p => $"{Label(p)}: {string.Join(", ", p.GlyphIssues.Take(3).Select(i => $"{i.Type} {i.Character} {i.CodePoint}"))}"), 10));
            AttachShots(PageGlyphSection, p => p.GlyphIssues.Count > 0);
        }
        else
            AddCheck(PageGlyphSection, "Glyph check", false, "Not enabled for this language (CheckGlyphs=false in languages.json)");

        await ValidatePageLinks(pages);
    }

    private async Task ValidatePageLinks(List<PagePairResult> pages)
    {
        var urls = pages.SelectMany(p => p.EnglishLinks.Concat(p.TargetLinks)).Select(l => l.Href)
            .Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.Ordinal).ToList();
        TestContext.Progress.WriteLine($"Checking {urls.Count} links found on pages...");
        var httpChecks = await HyperlinkAudit.CheckUrlsAsync(urls, maxConcurrency: 12);
        var all = new List<(PagePairResult Page, HyperlinkResult Link)>();
        foreach (var page in pages.Where(p => p.Compared))
            foreach (var link in HyperlinkAudit.Compare(page.EnglishLinks, page.TargetLinks, httpChecks, target.Code, source.Code, target.Code))
                all.Add((page, link));

        var confirmed = new List<string>();
        var verdicts = new List<PageLinkVerdict>();
        var browserCache = new Dictionary<string, BrowserLinkResult>(StringComparer.Ordinal);
        int budgetExhausted = 0;
        const int maxBrowserVerifications = 30;
        BrowserLinkResult Verify(string url)
        {
            if (browserCache.TryGetValue(url, out var cached)) return cached;
            if (browserCache.Count >= maxBrowserVerifications)
            {
                budgetExhausted++;
                return new BrowserLinkResult(url, "REVIEW", "", "", "Browser verification budget exhausted");
            }
            var path = Path.Combine(output, $"page-link-browser-{browserCache.Count + 1}.png");
            var result = BrowserLinkVerifier.Verify(url, path);
            browserCache[url] = result;
            if (File.Exists(path)) AttachFile(PageLinkSection, $"Link check: {url}", "image/png", path);
            return result;
        }
        foreach (var (page, link) in all)
        {
            string final = link.Status, category = link.Category;
            if (HyperlinkAudit.IsConfirmedWithoutBrowser(link) || HyperlinkAudit.IsDefinitiveHelp404(link))
                final = "FAIL";
            else if (HyperlinkAudit.NeedsBrowserVerification(link))
                (final, category) = HyperlinkAudit.CombineBrowser(Verify(link.EnglishUrl).Status, Verify(link.TargetUrl).Status);
            else if (link.Status == "FAIL")
                final = "SKIP";
            if (final == "FAIL")
                confirmed.Add($"{category}|{link.TargetText}|{link.TargetUrl}|{link.TargetHttpStatus}|{page.Target.Name}");
            verdicts.Add(new PageLinkVerdict(page.Target.Name, page.Target.TargetUrl, link.EnglishText, link.TargetText,
                link.EnglishUrl, link.TargetUrl, link.EnglishHttpStatus, link.TargetHttpStatus,
                link.Status, final, category, link.Reason));
        }
        // English-only pages: links are checked once; broken ones are listed for review.
        var englishOnlyBroken = new List<string>();
        foreach (var page in pages.Where(p => p.Target.EnglishOnly))
            foreach (var link in page.EnglishLinks)
                if (httpChecks.TryGetValue(link.Href, out var c) && c.Status == "FAIL")
                {
                    englishOnlyBroken.Add($"'{page.Target.Name}': '{link.Text}' -> {link.Href} (HTTP {c.HttpStatus})");
                    verdicts.Add(new PageLinkVerdict(page.Target.Name, page.Target.EnglishUrl, link.Text, "", link.Href, "",
                        c.HttpStatus?.ToString() ?? "", "", "FAIL", "REVIEW", "ENGLISH_ONLY_LINK_BROKEN", c.Reason));
                }
        AddCheck(PageLinkSection, "Broken links on English-only pages (review, not a localization failure)", false,
            $"{englishOnlyBroken.Count} links" + Examples(englishOnlyBroken, 10));

        var csv = Path.Combine(output, "page-link-results.csv");
        WriteCsv(csv, verdicts);
        AttachFile(PageLinkSection, "Every link on every page CSV", "text/csv", csv);
        // The same broken link (e.g. in the shared footer) is reported once, with the pages it appears on.
        var brokenLinks = confirmed.Select(x => x.Split('|')).GroupBy(x => (x[0], x[2]))
            .Select(g => $"{g.Key.Item1} '{g.First()[1]}' -> {g.Key.Item2} (HTTP {g.First()[3]}), on {g.Count()} page(s): " +
                string.Join(", ", g.Select(x => x[4]).Distinct().Take(5)) + (g.Select(x => x[4]).Distinct().Count() > 5 ? ", …" : ""))
            .ToList();
        AddCheck(PageLinkSection, $"Links on pages work in {target.Name}", brokenLinks.Count > 0,
            $"{all.Count} link pairs on {pages.Count(p => p.Compared)} pages ({urls.Count} unique URLs); " +
            $"{brokenLinks.Count} broken link(s) found {confirmed.Count} time(s); not browser-checked (budget) {budgetExhausted}" +
            Examples(brokenLinks, 10));
    }

    /// <summary>English-only books: the shared list in localization-scope.json plus this language's own EnglishOnlyBooks.</summary>
    private LocalizationScope LoadScope()
    {
        var scope = LocalizationScope.Load(Path.Combine(TestContext.CurrentContext.TestDirectory, "localization-scope.json"));
        foreach (var book in target.EnglishOnlyBooks ?? Array.Empty<string>())
            if (!scope.EnglishOnlyBooks.Contains(book, StringComparer.OrdinalIgnoreCase)) scope.EnglishOnlyBooks.Add(book);
        return scope;
    }

    /// <summary>Image capture must never abort the run: a failure becomes a failed Images check.</summary>
    private List<ImageItem> CaptureImages(LocaleInfo locale)
    {
        try { return ImageAudit.Capture(driver); }
        catch (Exception ex) when (ex is WebDriverException or JsonException)
        {
            AddCheck(ImageSection, $"{locale.Code} images captured", true, $"{ex.GetType().Name}: {ex.Message}");
            return new List<ImageItem>();
        }
    }

    /// <summary>Loads TestData/&lt;culture&gt;.json; a missing or broken file is reported, not thrown.</summary>
    private (Dictionary<string, string> Approved, string? Problem) LoadApprovedTranslations()
    {
        if (string.IsNullOrWhiteSpace(target.ExpectedTranslations)) return (new(), null);
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, target.ExpectedTranslations);
        if (!File.Exists(path)) return (new(), $"Configured file {target.ExpectedTranslations} was not found next to the tests");
        try { return (TranslationAudit.LoadApproved(path), null); }
        catch (JsonException ex) { return (new(), $"{target.ExpectedTranslations} is not a valid {{ \"English\": \"translation\" }} JSON object: {ex.Message}"); }
    }

    private IWebDriver CreateDriver(bool headless)
    {
        var options = new ChromeOptions();
        options.AddArgument("--window-size=1920,1080");
        if (headless) options.AddArgument("--headless=new");
        var worker = new ChromeDriver(ChromeDriverService.CreateDefaultService(), options, TimeSpan.FromSeconds(120));
        worker.Manage().Timeouts().PageLoad = TimeSpan.FromSeconds(60);
        return worker;
    }

    private static void WriteCsv<T>(string path, IEnumerable<T> rows)
    {
        var props = typeof(T).GetProperties();
        static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(string.Join(",", props.Select(p => Quote(p.Name))));
        foreach (var row in rows)
            writer.WriteLine(string.Join(",", props.Select(p => Quote(p.GetValue(row)?.ToString() ?? ""))));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private void AddCheck(string section, string name, bool failed, string detail)
    {
        if (!checks.TryGetValue(section, out var list)) checks[section] = list = new List<CiCheck>();
        list.Add(new CiCheck(section, name, failed, detail));
    }

    private static string Examples(IEnumerable<string> items, int max = 5)
    {
        var list = items.ToList();
        if (list.Count == 0) return "";
        var shown = list.Take(max).Select(x => "\n        • " + x);
        return string.Concat(shown) + (list.Count > max ? $"\n        … and {list.Count - max} more (see attachments)" : "");
    }

    private void SaveFailureState(Exception ex)
    {
        AttachText(SetupSection, "Capture error", ex.ToString());
        try
        {
            AttachFile(SetupSection, "Failure screenshot", "image/png", Screenshot("failure.png"));
            AttachText(SetupSection, "Failure URL and title", $"{driver.Url}\n{driver.Title}");
            var path = Path.Combine(output, "failure-page.html");
            File.WriteAllText(path, driver.PageSource);
            AttachFile(SetupSection, "Failure HTML", "text/html", path);
        }
        catch (Exception inner) { TestContext.Out.WriteLine("Failure state unavailable: " + inner.Message); }
    }

    /// <summary>ui-layout-config.json, then this language's "UiLayout" overrides from languages.json.</summary>
    private UiLayoutOptions LoadUiLayoutOptions()
    {
        var configPath = Path.Combine(TestContext.CurrentContext.TestDirectory, "ui-layout-config.json");
        var json = File.Exists(configPath) ? File.ReadAllText(configPath) : "{}";
        return UiLayoutOptions.FromJson(json, target.UiLayout);
    }

    /// <summary>Glyph/encoding capture; never aborts the run. Languages without CheckGlyphs only get the encoding checks.</summary>
    private GlyphCapture? CaptureGlyphs(LocaleInfo locale)
    {
        try { return GlyphAudit.Capture(driver, target.CheckGlyphs ? 4000 : 0); }
        catch (Exception ex) when (ex is WebDriverException or JsonException or InvalidOperationException)
        {
            AddCheck(GlyphSection, $"{locale.Code} glyph check captured", target.CheckGlyphs, $"{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private void CaptureMenuFailure(string language, string id)
    {
        try
        {
            var safe = new string(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
            var path = Screenshot($"menu-failure-{language}-{safe}.png");
            AttachFile(NavigationSection, $"Menu failure {language} {id}", "image/png", path);
        }
        catch (WebDriverException ex)
        {
            TestContext.Out.WriteLine($"Screenshot unavailable for {language}/{id}: {ex.Message}");
        }
    }

    private WebDriverWait NewWait(TimeSpan timeout)
    {
        var wait = new WebDriverWait(driver, timeout) { PollingInterval = TimeSpan.FromMilliseconds(500) };
        // The TOC re-renders while loading; a stale element just means "not ready yet".
        wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException));
        return wait;
    }

    private void WaitForNavigation()
    {
        NewWait(TimeSpan.FromSeconds(40)).Until(d => d.FindElements(By.CssSelector(HelpPage.TreeAnchorSelector))
            .Any(a => !string.IsNullOrWhiteSpace(a.Text) || !string.IsNullOrWhiteSpace(a.GetDomProperty("textContent"))));
    }

    private JsonElement WaitForContent()
    {
        NewWait(TimeSpan.FromSeconds(40)).Until(d =>
        {
            var ready = ((IJavaScriptExecutor)d).ExecuteScript("return document.readyState")?.ToString();
            var text = ((IJavaScriptExecutor)d).ExecuteScript("return document.body?.innerText || ''")?.ToString();
            return ready == "complete" && !string.IsNullOrWhiteSpace(text);
        });
        return PageAudit.Capture(driver);
    }

    private void SavePage(string language, string name, JsonElement data, string screenshot)
    {
        var path = Path.Combine(output, name);
        PageAudit.Save(data, path);
        AttachFile(PageSection, language + " DOM strings", "application/json", path);
        AttachFile(PageSection, language + " screenshot", "image/png", screenshot);
    }

    private void SaveJson<T>(string section, string title, string filename, T data)
    {
        var path = Path.Combine(output, filename);
        JsonOutput.Write(path, data);
        AttachFile(section, title, "application/json", path);
    }

    private void SaveCsv<T>(string section, string title, string filename, IEnumerable<T> data)
    {
        var path = Path.Combine(output, filename);
        var props = typeof(T).GetProperties();
        static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        using (var writer = new StreamWriter(path, false, Encoding.UTF8))
        {
            writer.WriteLine(string.Join(",", props.Select(p => Quote(p.Name))));
            foreach (var item in data)
                writer.WriteLine(string.Join(",", props.Select(p => Quote(p.GetValue(item)?.ToString() ?? ""))));
        }
        AttachFile(section, title, "text/csv", path);
    }

    private string Screenshot(string name)
    {
        var path = Path.Combine(output, name);
        ((ITakesScreenshot)driver).GetScreenshot().SaveAsFile(path);
        return path;
    }

    // Attachments are collected during the shared capture and added to the Allure report
    // inside the section test they belong to, so each test shows only its own evidence.
    private void AttachFile(string section, string name, string mime, string path) => Pending(section).Add((name, mime, path, null));
    private void AttachText(string section, string name, string content) => Pending(section).Add((name, "text/plain", null, content));

    private List<(string Name, string Mime, string? Path, string? Text)> Pending(string section)
    {
        if (!attachments.TryGetValue(section, out var list)) attachments[section] = list = new();
        return list;
    }

    private void AttachSection(string section)
    {
        if (!attachments.TryGetValue(section, out var list)) return;
        foreach (var (name, mime, path, text) in list)
        {
            try
            {
                if (path != null && File.Exists(path)) AllureApi.AddAttachment(name, mime, path);
                else if (text != null) AllureApi.AddAttachment(name, mime, Encoding.UTF8.GetBytes(text));
            }
            catch (Exception ex) { TestContext.Out.WriteLine($"Attachment '{name}' skipped: {ex.Message}"); }
        }
        if (section != SetupSection && section != PageSection && attachments.ContainsKey(PageSection))
        {
            // The summary is useful context in every section.
            foreach (var (name, mime, _, text) in attachments[PageSection].Where(a => a.Name == "Localization Validation Summary"))
                try { AllureApi.AddAttachment(name, mime, Encoding.UTF8.GetBytes(text ?? "")); } catch (Exception) { }
        }
    }
}
