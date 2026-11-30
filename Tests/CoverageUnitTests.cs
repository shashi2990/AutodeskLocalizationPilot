using System.Text.Json;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>Browser-free tests for menu, navigation-link and page-pair logic.</summary>
[TestFixture]
public sealed class CoverageUnitTests
{
    private const string Origin = "https://help.autodesk.com/";

    private static MenuCapture Menu(string label, params (string Text, string Raw)[] items) =>
        new(0, label, true, true, "Opened and closed",
            items.Select((x, i) => new MenuItem(i, x.Text, "https://help.autodesk.com/view/ACD/2027/XXX/" + x.Raw, x.Raw, "page")).ToList());

    [Test]
    public void MenusMatchItemByItem()
    {
        var en = new List<MenuCapture> { Menu("Quick References", ("Commands", "?page=commands"), ("AutoCAD Foundations", "?contextId=F")) };
        var de = new List<MenuCapture> { Menu("Schnellreferenzen", ("Befehle", "?page=commands"), ("AutoCAD Foundations", "?contextId=F")) };
        var issues = HomepageMenuAudit.Compare(en, de);
        Assert.Multiple(() =>
        {
            Assert.That(issues.Count(i => i.Status == "FAIL"), Is.Zero);
            Assert.That(issues.Single(i => i.ItemIndex == 1).Category, Is.EqualTo("SAME_TEXT"));
        });
    }

    [Test]
    public void MissingOrRedirectedMenuItemsFail()
    {
        var en = new List<MenuCapture> { Menu("Quick References", ("Commands", "?page=commands"), ("System Variables", "?page=sysvars")) };
        var de = new List<MenuCapture> { Menu("Schnellreferenzen", ("Befehle", "?page=other")) };
        var categories = HomepageMenuAudit.Compare(en, de).Where(i => i.Status == "FAIL").Select(i => i.Category).ToList();
        Assert.That(categories, Is.EqualTo(new[] { "ITEM_COUNT", "DIFFERENT_TARGET", "MISSING_ITEM" }));
    }

    [Test]
    public void MenuThatDoesNotOpenFails()
    {
        var en = new List<MenuCapture> { Menu("Quick References") };
        var de = new List<MenuCapture> { new(0, "Schnellreferenzen", false, false, "Menu did not open", new()) };
        Assert.That(HomepageMenuAudit.Compare(en, de).Single().Category, Is.EqualTo("MENU_INTERACTION"));
    }

    private static NavigationItem Node(string id, string url) => new(id, "", id, url, false, "SKIP", "SKIP", "");

    private static HyperlinkCheck Http(string url, int code) =>
        new(url, code < 400 ? "PASS" : "FAIL", code, url, "");

    [Test]
    public void NavigationLinksAreCheckedInBothLanguages()
    {
        var en = new[] { Node("ok", "/cloudhelp/2027/ENU/B/files/ok.htm"), Node("de404", "/cloudhelp/2027/ENU/B/files/x.htm"),
                         Node("wrong", "/cloudhelp/2027/ENU/B/files/w.htm") };
        var de = new[] { Node("ok", "/cloudhelp/2027/DEU/B/files/ok.htm"), Node("de404", "/cloudhelp/2027/DEU/B/files/x.htm"),
                         Node("wrong", "/cloudhelp/2027/ENU/B/files/w.htm") };
        var checks = new[]
        {
            Http(Origin + "cloudhelp/2027/ENU/B/files/ok.htm", 200), Http(Origin + "cloudhelp/2027/DEU/B/files/ok.htm", 200),
            Http(Origin + "cloudhelp/2027/ENU/B/files/x.htm", 200), Http(Origin + "cloudhelp/2027/DEU/B/files/x.htm", 404),
            Http(Origin + "cloudhelp/2027/ENU/B/files/w.htm", 200),
        }.ToDictionary(c => c.Url);
        var results = NavigationAudit.CompareLinks(en, de, Origin, checks).ToDictionary(r => r.Id, r => r.Category);
        Assert.Multiple(() =>
        {
            Assert.That(results["ok"], Is.EqualTo("LINK_OK"));
            Assert.That(results["de404"], Is.EqualTo("LINK_BROKEN_IN_TARGET"));
            Assert.That(results["wrong"], Is.EqualTo("LINK_WRONG_LOCALE"));
        });
    }

    [Test]
    public void TopicTargetsUseGermanTreeUrlAndSkipDuplicates()
    {
        var en = new[] { Node("a", "/cloudhelp/2027/ENU/B/files/a.htm"), Node("a2", "/cloudhelp/2027/ENU/B/files/a.htm"),
                         Node("folder", ""), Node("b", "/cloudhelp/2027/ENU/B/files/b.htm") };
        var de = new[] { Node("a", "/cloudhelp/2027/DEU/B/files/a.htm") };
        var targets = PagePairAudit.TopicTargets(en, de, Origin);
        Assert.That(targets.Select(t => t.TargetUrl), Is.EqualTo(new[]
        {
            "https://help.autodesk.com/cloudhelp/2027/DEU/B/files/a.htm",
            "https://help.autodesk.com/cloudhelp/2027/DEU/B/files/b.htm" // localized fallback
        }));
    }

    [Test]
    public void SampleSpreadsAcrossTheTree()
    {
        var targets = Enumerable.Range(0, 100).Select(i => new PageTarget(i.ToString(), "", "Topic", "", "")).ToList();
        Assert.That(PagePairAudit.Sample(targets, 4).Select(t => t.Id), Is.EqualTo(new[] { "0", "25", "50", "75" }));
        Assert.That(PagePairAudit.Sample(targets, 0), Has.Count.EqualTo(100));
    }

    private static PageCapture Loaded(string url, string json = """{"strings":[{"text":"Hello","path":"p"}],"clipped":[],"viewport":1000,"clientWidth":1000,"documentWidth":1000}""")
    {
        using var doc = JsonDocument.Parse(json);
        return new PageCapture { Url = url, FinalUrl = url, HttpStatus = 200, Title = "Topic", Page = doc.RootElement.Clone() };
    }

    private static readonly PageTarget Target = new("t", "Topic", "Topic", "https://x/ENU/a.htm", "https://x/DEU/a.htm");

    [Test]
    public void GermanPageMissingFailsAvailability()
    {
        var de = new PageCapture { Url = Target.TargetUrl, FinalUrl = Target.TargetUrl, HttpStatus = 404, Title = "404 Not Found" };
        var result = PagePairAudit.Compare(Target, Loaded(Target.EnglishUrl), de);
        Assert.Multiple(() =>
        {
            Assert.That(result.Availability, Is.EqualTo("FAIL"));
            Assert.That(result.AvailabilityCategory, Is.EqualTo("LOCALIZATION_PAGE_MISSING"));
            Assert.That(result.Compared, Is.False);
        });
    }

    [Test]
    public void GermanPageRedirectedToEnglishFails()
    {
        var de = Loaded(Target.TargetUrl);
        de.FinalUrl = Target.EnglishUrl;
        Assert.That(PagePairAudit.Compare(Target, Loaded(Target.EnglishUrl), de).AvailabilityCategory, Is.EqualTo("WRONG_LOCALE_REDIRECT"));
    }

    [Test]
    public void LoadedPagesAreComparedForClippingAndUntranslatedText()
    {
        var de = Loaded(Target.TargetUrl, """{"strings":[{"text":"Hello","path":"p"}],"clipped":[{"path":"body>h1"}],"viewport":1000,"clientWidth":1000,"documentWidth":1000}""");
        var result = PagePairAudit.Compare(Target, Loaded(Target.EnglishUrl), de);
        Assert.Multiple(() =>
        {
            Assert.That(result.Availability, Is.EqualTo("PASS"));
            Assert.That(result.NewlyClipped, Is.EqualTo(new[] { "body>h1" })); // no text captured, so the path is shown
            Assert.That(result.SameAsEnglish, Is.EqualTo(new[] { "Hello" }));
            Assert.That(PagePairAudit.HasLayoutProblem(result), Is.True);
        });
    }

    [Test]
    public void DefinitiveHelp404NeedsNoBrowser()
    {
        HyperlinkResult R(string url, string code) => new("a", "b", "https://help.autodesk.com/cloudhelp/2027/ENU/x.htm", url, "DEU",
            "200", code, "FAIL", "LOCALIZATION_BROKEN_LINK", "", "", "");
        Assert.Multiple(() =>
        {
            Assert.That(HyperlinkAudit.IsDefinitiveHelp404(R("https://help.autodesk.com/cloudhelp/2027/DEU/x.htm", "404")), Is.True);
            Assert.That(HyperlinkAudit.IsDefinitiveHelp404(R("https://www.autodesk.com/x", "404")), Is.False);
            Assert.That(HyperlinkAudit.IsDefinitiveHelp404(R("https://help.autodesk.com/cloudhelp/2027/DEU/x.htm", "500")), Is.False);
        });
    }

    private static readonly LocalizationScope Scope = new() { EnglishOnlyBooks = { "AutoCAD-AutoLISP" } };

    [Test]
    public void EnglishOnlyBookLinksPassByDesign()
    {
        var en = new[] { Node("lisp", "/cloudhelp/2027/ENU/AutoCAD-AutoLISP/files/a.htm"), Node("core", "/cloudhelp/2027/ENU/AutoCAD-Core/files/b.htm") };
        var de = new[] { Node("lisp", "/cloudhelp/2027/ENU/AutoCAD-AutoLISP/files/a.htm"), Node("core", "/cloudhelp/2027/ENU/AutoCAD-Core/files/b.htm") };
        var checks = new[] { Http(Origin + "cloudhelp/2027/ENU/AutoCAD-AutoLISP/files/a.htm", 200), Http(Origin + "cloudhelp/2027/ENU/AutoCAD-Core/files/b.htm", 200) }
            .ToDictionary(c => c.Url);
        var results = NavigationAudit.CompareLinks(en, de, Origin, checks, Scope).ToDictionary(r => r.Id, r => r.Category);
        Assert.Multiple(() =>
        {
            Assert.That(results["lisp"], Is.EqualTo("ENGLISH_ONLY_BY_DESIGN"));
            Assert.That(results["core"], Is.EqualTo("LINK_WRONG_LOCALE")); // outside the English-only list it still fails
        });
    }

    [Test]
    public void EnglishOnlyPagesAreNotComparedAndBrokenOnesAreReview()
    {
        var target = new PageTarget("l", "apply", "Topic (English only)", "https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD-AutoLISP/files/a.htm",
            "https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD-AutoLISP/files/a.htm", true);
        var ok = PagePairAudit.Compare(target, Loaded(target.EnglishUrl), Loaded(target.EnglishUrl));
        var notFound = new PageCapture { Url = target.EnglishUrl, FinalUrl = target.EnglishUrl, HttpStatus = 200,
            Title = "AutoCAD 2027 Developer and ObjectARX Help | Page Not Found | Autodesk" };
        var broken = PagePairAudit.Compare(target, notFound, notFound);
        Assert.Multiple(() =>
        {
            Assert.That(ok.AvailabilityCategory, Is.EqualTo("ENGLISH_ONLY_BY_DESIGN"));
            Assert.That(ok.Compared, Is.False);
            Assert.That(broken.Availability, Is.EqualTo("REVIEW"));
            Assert.That(broken.AvailabilityCategory, Is.EqualTo("ENGLISH_ONLY_PAGE_BROKEN"));
        });
    }

    [Test]
    public void ScopeReadsBookFromTopicUrl() =>
        Assert.That(LocalizationScope.Book("https://help.autodesk.com/cloudhelp/2027/DEU/AutoCAD-AutoLISP-Reference/files/x.htm"),
            Is.EqualTo("AutoCAD-AutoLISP-Reference"));

    [Test]
    public void ClippingFromDifferentDetectorsIsReportedOnce()
    {
        var en = Loaded(Target.EnglishUrl);
        var de = Loaded(Target.TargetUrl, """{"strings":[{"text":"Hallo","path":"p"}],"clipped":[{"path":"body>div:nth-of-type(1)>p:nth-of-type(1)","text":"Werkzeugpaletten und Erstellungspalettendateien"}],"viewport":1000,"clientWidth":1000,"documentWidth":1000}""");
        UiLayoutResult Ui(params UiLayoutIssue[] issues) => new("s", "x", "u", 10, true, "Scan completed", issues.ToList(), null);
        var clip = new UiLayoutIssue("s", "DEU", "TEXT_CLIPPING", "p.card", "", new UiBox(0, 0, 1, 1), null, "", "REVIEW",
            "body:nth-of-type(1)>div:nth-of-type(1)>p:nth-of-type(1)");
        var overlap = clip with { Type = "TEXT_OVERLAP", Path = "body:nth-of-type(1)>h2:nth-of-type(1)" };
        en.Ui = Ui(); de.Ui = Ui(clip, overlap);
        var result = PagePairAudit.Compare(Target, en, de);
        Assert.Multiple(() =>
        {
            Assert.That(result.NewlyClipped, Has.Count.EqualTo(1));
            Assert.That(result.NewlyClipped[0], Does.Contain("Werkzeugpaletten"));
            Assert.That(result.NewUiIssues.Select(i => i.Type), Is.EqualTo(new[] { "TEXT_OVERLAP" }));
            Assert.That(result.Marks, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void LineClampedTextIsReviewNotFailure()
    {
        var de = Loaded(Target.TargetUrl, """{"strings":[{"text":"Hallo","path":"p"}],"clipped":[{"path":"body>p:nth-of-type(1)","text":"Karte gekürzt","byDesign":true},{"path":"body>p:nth-of-type(2)","text":"Hart abgeschnitten","byDesign":false}],"viewport":1000,"clientWidth":1000,"documentWidth":1000}""");
        var result = PagePairAudit.Compare(Target, Loaded(Target.EnglishUrl), de);
        Assert.Multiple(() =>
        {
            Assert.That(result.NewlyClipped, Is.EqualTo(new[] { "\"Hart abgeschnitten\"" }));
            Assert.That(result.TruncatedByDesign, Is.EqualTo(new[] { "\"Karte gekürzt\"" }));
        });
    }

    [Test]
    public void UrlFragmentsShareOneRequest() =>
        Assert.That(HyperlinkAudit.WithoutFragment("https://h/a.htm#sec2"), Is.EqualTo("https://h/a.htm"));
}
