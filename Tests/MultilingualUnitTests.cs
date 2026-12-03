using System.Text.Json;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>Browser-free tests for language configuration and the language-neutral comparison logic.</summary>
[TestFixture]
public sealed class MultilingualUnitTests
{
    private const string Origin = "https://help.autodesk.com/";

    private static LanguageSettings TwoLanguages() => new()
    {
        Targets =
        {
            new LocaleInfo("DEU", "de", "German", "Deutsch", "de", "TestData/de-DE.json"),
            new LocaleInfo("ITA", "it", "Italian", "Italiano", "it", "TestData/it-IT.json"),
            new LocaleInfo("FRA", "fr", "French", "Français", "fr", Enabled: false)
        }
    };

    [TestCase(null, new[] { "DEU", "ITA" })]
    [TestCase("", new[] { "DEU", "ITA" })]
    [TestCase("ITA", new[] { "ITA" })]
    [TestCase("ita, deu", new[] { "DEU", "ITA" })]
    [TestCase("all", new[] { "DEU", "ITA", "FRA" })]
    public void LanguagesFilterSelectsTargets(string? filter, string[] expected) =>
        Assert.That(TwoLanguages().Selected(filter).Select(t => t.Code), Is.EqualTo(expected));

    [Test]
    public void UnknownLanguageCodeIsAnError()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TwoLanguages().Selected("DEU,XYZ"));
        Assert.That(ex!.Message, Does.Contain("XYZ"));
    }

    [Test]
    public void MissingLanguagesFileFallsBackToGermanOnly()
    {
        var settings = LanguageSettings.Load("does-not-exist.json");
        Assert.That(settings.Selected(null).Select(t => t.Code), Is.EqualTo(new[] { "DEU" }));
        Assert.That(settings.HomeUrl(settings.Source), Is.EqualTo("https://help.autodesk.com/view/ACD/2027/ENU/"));
    }

    [Test]
    public void ShippedLanguagesFileHasGermanItalianAndChinese()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "languages.json");
        if (!File.Exists(path)) path = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "languages.json");
        var settings = LanguageSettings.Load(path);
        Assert.That(settings.Targets.Select(t => t.Code), Is.EqualTo(new[] { "DEU", "ITA", "CHS" }));
        Assert.That(settings.Targets[1].FilePrefix, Is.EqualTo("italian"));
    }

    [TestCase("https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD-Core/files/a.htm", "https://help.autodesk.com/cloudhelp/2027/ITA/AutoCAD-Core/files/a.htm")]
    [TestCase("https://help.autodesk.com/view/ACD/2027/ENU/?guid=X", "https://help.autodesk.com/view/ACD/2027/ITA/?guid=X")]
    [TestCase("https://help.autodesk.com/view/ACD/2027/ENU", "https://help.autodesk.com/view/ACD/2027/ITA")]
    public void LocalizeSwapsOnlyTheLocaleSegment(string english, string italian) =>
        Assert.That(LanguageSettings.Localize(english, "ENU", "ITA"), Is.EqualTo(italian));

    [Test]
    public void LocalizeDoesNotTouchWordsContainingTheCode() =>
        Assert.That(LanguageSettings.Localize("https://x/MENUS/ENU/a", "ENU", "ITA"), Is.EqualTo("https://x/MENUS/ITA/a"));

    [Test]
    public void ItalianHelpLinksMatchTheirEnglishTopic() =>
        Assert.That(TranslationAudit.NormalizeHref("/view/ACD/2027/ITA/?guid=GUID-1"),
            Is.EqualTo(TranslationAudit.NormalizeHref("https://help.autodesk.com/view/ACD/2027/ENU/?guid=GUID-1")));

    private static NavigationItem Node(string id, string url) => new(id, "", id, url, false, "SKIP", "SKIP", "");

    [Test]
    public void ItalianNavigationPointingToEnglishIsWrongLocale()
    {
        var en = new[] { Node("a", "/cloudhelp/2027/ENU/AutoCAD-Core/files/a.htm"), Node("b", "/cloudhelp/2027/ENU/AutoCAD-Core/files/b.htm") };
        var it = new[] { Node("a", "/cloudhelp/2027/ITA/AutoCAD-Core/files/a.htm"), Node("b", "/cloudhelp/2027/ENU/AutoCAD-Core/files/b.htm") };
        var checks = new[] { "ENU/AutoCAD-Core/files/a.htm", "ITA/AutoCAD-Core/files/a.htm", "ENU/AutoCAD-Core/files/b.htm" }
            .Select(u => new HyperlinkCheck(Origin + "cloudhelp/2027/" + u, "PASS", 200, "", "")).ToDictionary(c => c.Url);
        var results = NavigationAudit.CompareLinks(en, it, Origin, checks, null, "ENU", "ITA").ToDictionary(r => r.Id, r => r.Category);
        Assert.Multiple(() =>
        {
            Assert.That(results["a"], Is.EqualTo("LINK_OK"));
            Assert.That(results["b"], Is.EqualTo("LINK_WRONG_LOCALE"));
        });
    }

    [Test]
    public void ItalianTopicTargetsFallBackToLocalizedUrl()
    {
        var targets = PagePairAudit.TopicTargets(new[] { Node("a", "/cloudhelp/2027/ENU/B/files/a.htm") }, Array.Empty<NavigationItem>(),
            Origin, null, "ENU", "ITA");
        Assert.Multiple(() =>
        {
            Assert.That(targets.Single().TargetUrl, Is.EqualTo("https://help.autodesk.com/cloudhelp/2027/ITA/B/files/a.htm"));
            Assert.That(targets.Single().TargetCode, Is.EqualTo("ITA"));
        });
    }

    private static JsonElement Page(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Test]
    public void ApprovedTranslationsDetectMissingAndIncorrect()
    {
        var en = Page("""{"strings":[{"text":"Installation","path":"a"},{"text":"Resources","path":"b"},{"text":"Downloads","path":"c"},{"text":"Other","path":"d"}]}""");
        var it = Page("""{"strings":[{"text":"Installazione","path":"a"},{"text":"Resources","path":"b"},{"text":"Scaricamenti","path":"c"},{"text":"Altro","path":"d"}]}""");
        var approved = new Dictionary<string, string> { ["Installation"] = "Installazione", ["Resources"] = "Risorse", ["Downloads"] = "Download" };
        var results = TranslationAudit.Compare(en, it, new(), approved).ToDictionary(r => r.English, r => r.Status);
        Assert.Multiple(() =>
        {
            Assert.That(results["Installation"], Is.EqualTo("APPROVED_MATCH"));
            Assert.That(results["Resources"], Is.EqualTo("MISSING_TRANSLATION"));
            Assert.That(results["Downloads"], Is.EqualTo("INCORRECT_TRANSLATION"));
            Assert.That(results["Other"], Is.EqualTo("NO_REFERENCE_REVIEW")); // not approved: review only
        });
    }

    [Test]
    public void ApprovedStringIsFoundByTextWhenPositionsShift()
    {
        // The target page has an extra element first, so DOM paths no longer line up.
        var en = Page("""{"strings":[{"text":"Resources","path":"body>p:nth-of-type(1)"},{"text":"Downloads","path":"body>p:nth-of-type(2)"}]}""");
        var it = Page("""{"strings":[{"text":"Nuovo","path":"body>p:nth-of-type(1)"},{"text":"Risorse","path":"body>p:nth-of-type(2)"},{"text":"Download","path":"body>p:nth-of-type(3)"}]}""");
        var approved = new Dictionary<string, string> { ["Resources"] = "Risorse", ["Downloads"] = "Download" };
        var results = TranslationAudit.Compare(en, it, new(), approved).Where(r => r.English.Length > 0).ToDictionary(r => r.English, r => r.Status);
        Assert.Multiple(() =>
        {
            Assert.That(results["Resources"], Is.EqualTo("APPROVED_MATCH"));
            Assert.That(results["Downloads"], Is.EqualTo("APPROVED_MATCH"));
        });
    }

    [Test]
    public void ApprovedStringMissingFromPageIsReview()
    {
        var en = Page("""{"strings":[{"text":"Resources","path":"a"}]}""");
        var it = Page("""{"strings":[{"text":"Altro","path":"z"}]}""");
        var result = TranslationAudit.Compare(en, it, new(), new Dictionary<string, string> { ["Resources"] = "Risorse" }).First();
        Assert.That(result.Status, Is.EqualTo("APPROVED_NOT_FOUND_REVIEW"));
        Assert.That(TranslationAudit.IsFailure(result), Is.False);
    }

    [Test]
    public void ApprovedComparisonIsCaseSensitive()
    {
        var en = Page("""{"strings":[{"text":"Downloads","path":"a"}]}""");
        var it = Page("""{"strings":[{"text":"download","path":"a"}]}""");
        var result = TranslationAudit.Compare(en, it, new(), new Dictionary<string, string> { ["Downloads"] = "Download" }).Single();
        Assert.That(result.Status, Is.EqualTo("INCORRECT_TRANSLATION"));
    }

    [Test]
    public void NonLocaleThreeLetterSegmentIsNotTreatedAsLocale() =>
        Assert.That(TranslationAudit.NormalizeHref("/view/ACD/sdk/a"), Is.EqualTo("/VIEW/ACD/SDK/A"));

    [Test]
    public void FilePrefixIsSafeForFileNames()
    {
        Assert.That(new LocaleInfo("CHS", "zh", "Chinese (Simplified)", "简体中文", "zh-Hans").FilePrefix, Is.EqualTo("chinese-simplified"));
        Assert.That(new LocaleInfo("DEU", "de", "German", "Deutsch", "de").FilePrefix, Is.EqualTo("german"));
    }

    [Test]
    public void ExtraImageDoesNotShiftLaterImages()
    {
        // Italian page has an extra banner first; later images keep their pairs by file name.
        var en = new[] { Img(0, "https://x/ENU/a.png", "Ribbon panel"), Img(1, "https://x/ENU/b.png", "Command line") };
        var it = new[] { new ImageItem(0, "body>div>img", "https://x/ITA/banner.png", "", "", 100, 50, 100, true, true),
                         new ImageItem(1, "body>p>img:nth-of-type(1)", "https://x/ITA/a.png", "Pannello", "", 100, 50, 100, true, true),
                         new ImageItem(2, "body>p>img:nth-of-type(2)", "https://x/ITA/b.png", "Riga di comando", "", 100, 50, 100, true, true) };
        var results = ImageAudit.Compare(en, it, "ENU", "ITA");
        Assert.That(results.Count(r => r.Status == "FAIL"), Is.Zero);
        Assert.That(results.Single(r => r.TargetSrc.EndsWith("a.png")).SourceAlt, Is.EqualTo("Ribbon panel"));
    }

    [Test]
    public void BrokenImageWithoutCounterpartOrHiddenIsReview()
    {
        var en = new[] { Img(0, "https://x/ENU/a.png", "A") };
        var it = new[] { new ImageItem(0, "body>x>img", "https://x/ITA/new.png", "", "", 0, 0, 0, true, true),
                         new ImageItem(1, "body>img:nth-of-type(1)", "https://x/ITA/a.png", "A it", "", 0, 0, 0, true, false) };
        var categories = ImageAudit.Compare(en, it, "ENU", "ITA").Where(r => r.TargetSrc.Length > 0).Select(r => r.Category).ToList();
        Assert.That(categories, Is.EqualTo(new[] { "BROKEN_TARGET_ONLY_IMAGE", "BROKEN_HIDDEN_IMAGE" }));
    }

    [Test]
    public void ApprovedTranslationThatEqualsEnglishIsNotMissing()
    {
        // "Installation" is the same word in German: identical text is correct when the approved text says so.
        var en = Page("""{"strings":[{"text":"Installation","path":"a"}]}""");
        var de = Page("""{"strings":[{"text":"Installation","path":"a"}]}""");
        var result = TranslationAudit.Compare(en, de, new(), new Dictionary<string, string> { ["Installation"] = "Installation" }).Single();
        Assert.That(result.Status, Is.EqualTo("APPROVED_MATCH"));
    }

    [Test]
    public void ShippedApprovedFilesLoadAndIgnoreComments()
    {
        var dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData");
        if (!Directory.Exists(dir)) dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "TestData");
        var german = TranslationAudit.LoadApproved(Path.Combine(dir, "de-DE.json"));
        var italian = TranslationAudit.LoadApproved(Path.Combine(dir, "it-IT.json"));
        Assert.Multiple(() =>
        {
            Assert.That(german["Getting Started"], Is.EqualTo("Erste Schritte"));
            Assert.That(italian["Quick References"], Is.EqualTo("Riferimenti rapidi"));
            Assert.That(italian.Keys.Any(k => k.StartsWith('_')), Is.False);
        });
    }

    private static ImageItem Img(int i, string src, string alt, int natural = 100, bool complete = true) =>
        new(i, $"body>img:nth-of-type({i + 1})", src, alt, "", 100, 50, natural, complete, true);

    [Test]
    public void ImagesAreCheckedForLoadingAndAltText()
    {
        var en = new[] { Img(0, "https://x/ENU/a.png", "Ribbon panel"), Img(1, "https://x/ENU/b.png", "Command line"),
                         Img(2, "https://x/ENU/c.png", "Status bar"), Img(3, "https://x/shared/d.png", "Layout tabs"), Img(4, "https://x/ENU/e.png", "") };
        var it = new[] { Img(0, "https://x/ITA/a.png", "Pannello della barra multifunzione"), Img(1, "https://x/ITA/b.png", ""),
                         Img(2, "https://x/ITA/c.png", "Status bar"), Img(3, "https://x/shared/d.png", "Schede di layout", natural: 0),
                         Img(4, "https://x/ENU/e.png", "") };
        var results = ImageAudit.Compare(en, it, "ENU", "ITA").Select(r => r.Category).ToList();
        Assert.That(results, Is.EqualTo(new[] { "OK", "MISSING_ALT_TEXT", "UNTRANSLATED_ALT_TEXT", "BROKEN_IMAGE", "SOURCE_LANGUAGE_IMAGE" }));
    }

    [Test]
    public void LazyImageNotYetLoadedIsNotBroken() =>
        Assert.That(ImageAudit.IsBroken(Img(0, "https://x/a.png", "", natural: 0, complete: false)), Is.False);

    [Test]
    public void ItalianMenuItemsAreComparedWithItalianCodes()
    {
        MenuCapture Menu(string label, string lang, params string[] texts) => new(0, label, true, true, "Opened and closed",
            texts.Select((t, i) => new MenuItem(i, t, $"https://help.autodesk.com/view/ACD/2027/{lang}/?page=p{i}", $"?page=p{i}", "page")).ToList());
        var issues = HomepageMenuAudit.Compare(new[] { Menu("Quick References", "ENU", "Commands") },
            new[] { Menu("Riferimenti rapidi", "ITA", "Comandi") }, "ENU", "ITA");
        Assert.That(issues.Single().Status, Is.EqualTo("PASS"));
    }
}
