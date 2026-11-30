using System.Text.Json;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>Browser-free tests for the comparison and CI-decision logic.</summary>
[TestFixture]
public sealed class AuditPolicyUnitTests
{
    private const string En = "https://help.autodesk.com/view/ACD/2027/ENU/?guid=GUID-1";
    private const string De = "https://help.autodesk.com/view/ACD/2027/DEU/?guid=GUID-1";

    private static HyperlinkItem Link(string href, string path, int index, string lang) =>
        new("text", "", path, href, href, "", lang, index);

    private static Dictionary<string, HyperlinkCheck> Checks(params (string Url, string Status)[] items) =>
        items.ToDictionary(x => x.Url, x => new HyperlinkCheck(x.Url, x.Status, x.Status == "PASS" ? 200 : 404, x.Url, ""));

    [Test]
    public void GermanLinkStillPointingAtEnglishIsWrongLocaleAndNotSentToBrowser()
    {
        var result = HyperlinkAudit.Compare(
            new() { Link(En, "p", 0, "ENU") }, new() { Link(En, "p", 0, "DEU") },
            Checks((En, "PASS")), "DEU").Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.Category, Is.EqualTo("LOCALIZATION_WRONG_LOCALE"));
            Assert.That(HyperlinkAudit.IsConfirmedWithoutBrowser(result), Is.True);
            Assert.That(HyperlinkAudit.NeedsBrowserVerification(result), Is.False);
        });
    }

    [Test]
    public void UnmatchedEnglishLinkIsReviewNotFailure()
    {
        var results = HyperlinkAudit.Compare(
            new() { Link(En, "a", 0, "ENU") }, new() { Link("https://example.com/other", "b", 0, "DEU") },
            Checks((En, "PASS"), ("https://example.com/other", "PASS")), "DEU");
        var english = results.Single(r => r.EnglishUrl == En);
        Assert.Multiple(() =>
        {
            Assert.That(english.Status, Is.EqualTo("SKIP"));
            Assert.That(english.Category, Is.EqualTo("LOCALIZATION_MISSING_LINK_REVIEW"));
            Assert.That(HyperlinkAudit.IsConfirmedWithoutBrowser(english), Is.False);
        });
    }

    [Test]
    public void BrokenGermanLinkGoesToBrowserVerification()
    {
        var result = HyperlinkAudit.Compare(
            new() { Link(En, "p", 0, "ENU") }, new() { Link(De, "p", 0, "DEU") },
            Checks((En, "PASS"), (De, "FAIL")), "DEU").Single();
        Assert.That(result.Category, Is.EqualTo("LOCALIZATION_BROKEN_LINK"));
        Assert.That(HyperlinkAudit.NeedsBrowserVerification(result), Is.True);
    }

    [TestCase("PASS", "PASS", "PASS")]
    [TestCase("PASS", "FAIL", "FAIL")]
    [TestCase("FAIL", "FAIL", "FAIL")]
    [TestCase("FAIL", "PASS", "SKIP")]
    [TestCase("PASS", "REVIEW", "SKIP")]
    public void BrowserVerdictsCombine(string english, string target, string expected) =>
        Assert.That(HyperlinkAudit.CombineBrowser(english, target).Status, Is.EqualTo(expected));

    [TestCase("unknown error: net::ERR_NAME_NOT_RESOLVED", true)]
    [TestCase("unknown error: net::ERR_CONNECTION_REFUSED", true)]
    [TestCase("unknown error: net::ERR_ABORTED", false)]
    [TestCase("no such element", false)]
    public void NetworkErrorsAreRecognised(string message, bool expected) =>
        Assert.That(BrowserLinkVerifier.IsNetworkError(message), Is.EqualTo(expected));

    [Test]
    public void ExtraGermanFooterLinkDoesNotShiftLaterLinks()
    {
        var english = new FooterSnapshot("ENU", "", "© Autodesk", new List<FooterLink>
        {
            new(0, "Privacy", "https://www.autodesk.com/en-us/company/legal-notices-trademarks/privacy-statement", ""),
            new(1, "Terms", "https://www.autodesk.com/en-us/company/terms-of-use", ""),
        }, true);
        var german = new FooterSnapshot("DEU", "", "© Autodesk", new List<FooterLink>
        {
            new(0, "Impressum", "https://www.autodesk.com/de-de/company/impressum", ""),
            new(1, "Datenschutz", "https://www.autodesk.com/de-de/company/legal-notices-trademarks/privacy-statement", ""),
            new(2, "Nutzungsbedingungen", "https://www.autodesk.com/de-de/company/terms-of-use", ""),
        }, true);
        var results = FooterAudit.Compare(english, german);
        Assert.Multiple(() =>
        {
            Assert.That(results.Count(r => r.Status == "FAIL"), Is.Zero);
            Assert.That(results.Single(r => r.EnglishText == "Terms").TargetText, Is.EqualTo("Nutzungsbedingungen"));
            Assert.That(results.Single(r => r.Category == "TARGET_ONLY_LINK").TargetText, Is.EqualTo("Impressum"));
        });
    }

    [Test]
    public void MissingGermanFooterLinkFails()
    {
        var english = new FooterSnapshot("ENU", "", "©", new List<FooterLink>
        {
            new(0, "Privacy", "https://www.autodesk.com/en-us/privacy", ""),
            new(1, "Terms", "https://www.autodesk.com/en-us/terms", ""),
        }, true);
        var german = new FooterSnapshot("DEU", "", "©", new List<FooterLink>
        {
            new(0, "Datenschutz", "https://www.autodesk.com/de-de/privacy", ""),
        }, true);
        var failures = FooterAudit.Compare(english, german).Where(r => r.Status == "FAIL").ToList();
        Assert.That(failures, Has.Count.EqualTo(1));
        Assert.That(failures[0].EnglishText, Is.EqualTo("Terms"));
    }

    [Test]
    public void NavigationCompareFlagsMissingAndPassesMatchingNodes()
    {
        NavigationItem Node(string id, string text) => new(id, "", text, "/x", false, "SKIP", "SKIP", "Leaf node");
        var results = NavigationAudit.Compare(
            new[] { Node("1", "Getting Started"), Node("2", "Install") },
            new[] { Node("1", "Erste Schritte") });
        Assert.Multiple(() =>
        {
            Assert.That(results.Single(r => r.Id == "1").Status, Is.EqualTo("PASS"));
            Assert.That(results.Single(r => r.Id == "2").Category, Is.EqualTo("MISSING_MENU"));
        });
    }

    private static LayoutElement Element(bool clipped) =>
        new("body>p", "t", 0, 0, 100, 20, "left", "baseline", "14px", "400", "Arial", "normal",
            100, 100, 20, 20, clipped, 1, PositionMode: "block");

    [TestCase(true, true, "PASS")]
    [TestCase(false, true, "FAIL")]
    [TestCase(true, false, "PASS")]
    public void LayoutClippingOnlyFailsWhenIntroducedByGerman(bool englishClipped, bool germanClipped, string expected)
    {
        var issues = LayoutAudit.Compare(
            new LayoutSnapshot("en", 1000, 1000, new() { Element(englishClipped) }),
            new LayoutSnapshot("de", 1000, 1000, new() { Element(germanClipped) }));
        Assert.That(issues.Single(i => i.Check == "TEXT_CLIPPING").Status, Is.EqualTo(expected));
    }

    [TestCase(1903, 1920, "REVIEW")]
    [TestCase(1600, 1920, "FAIL")]
    public void ViewportWidthDifferenceFromScrollbarIsReview(int english, int german, string expected)
    {
        var issues = LayoutAudit.Compare(
            new LayoutSnapshot("en", english, english, new()),
            new LayoutSnapshot("de", german, german, new()));
        Assert.That(issues.Single(i => i.Check == "VIEWPORT_WIDTH").Status, Is.EqualTo(expected));
    }

    private static UiLayoutIssue Ui(string lang, string type, string path, string text) =>
        new("Home", lang, type, $"a [{text}]", "", new UiBox(0, 0, 1, 1), null, "", "REVIEW", path);

    [Test]
    public void UiLayoutFindingsAlreadyOnEnglishPageAreBaseline()
    {
        var english = new[] { Ui("ENU", "ALIGNMENT", "body>ul>li:nth-of-type(2)", "Install") };
        var german = new[]
        {
            Ui("DEU", "ALIGNMENT", "body>ul>li:nth-of-type(2)", "Installation"),
            Ui("DEU", "TEXT_OVERLAP", "body>ul>li:nth-of-type(3)", "Tasten für temporäre Überschreibung"),
        };
        var fresh = UiLayoutAudit.NewInTarget(english, german);
        Assert.That(fresh.Select(i => i.Type), Is.EqualTo(new[] { "TEXT_OVERLAP" }));
    }

    private static JsonElement Page(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Test]
    public void PageClippingComparedAgainstEnglish()
    {
        var en = Page("""{"clipped":[{"path":"body>div:nth-of-type(1)"}]}""");
        var de = Page("""{"clipped":[{"path":"body>div:nth-of-type(1)"},{"path":"body>nav>a"}]}""");
        Assert.That(PageAudit.NewlyClipped(en, de), Is.EqualTo(new[] { "body>nav>a" }));
    }

    [TestCase(1920, 1903, 1903, false)]
    [TestCase(1920, 1903, 1910, true)]
    public void OverflowIgnoresScrollbarWidth(int viewport, int client, int document, bool expected) =>
        Assert.That(PageAudit.HasHorizontalOverflow(
            Page($$"""{"viewport":{{viewport}},"clientWidth":{{client}},"documentWidth":{{document}}}""")),
            Is.EqualTo(expected));

    [Test]
    public void TranslatorBatchesRespectCountAndCharacterLimits()
    {
        var many = Enumerable.Range(0, 120).Select(i => "s" + i).ToList();
        Assert.That(TranslationService.Batches(many).Select(b => b.Length), Is.EqualTo(new[] { 50, 50, 20 }));

        var big = new List<string> { new('a', 30_000), new('b', 30_000), "c" };
        Assert.That(TranslationService.Batches(big).Select(b => b.Length), Is.EqualTo(new[] { 1, 2 }));
    }
}
