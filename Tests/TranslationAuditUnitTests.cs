using System.Text.Json;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

[TestFixture]
public sealed class TranslationAuditUnitTests
{
    private static JsonElement Snapshot(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Test]
    public void NavigationMatchesByStableIdEvenWhenPathsAndLabelsDiffer()
    {
        var en = Snapshot("""{"strings":[{"text":"Release Notes","path":"en/path","kind":"navigation","key":"nav:123"}]}""");
        var de = Snapshot("""{"strings":[{"text":"Versionshinweise","path":"de/path","kind":"navigation","key":"nav:123"}]}""");
        var result = TranslationAudit.Compare(en, de, new() { ["Release Notes"] = "Versionshinweise" });
        Assert.That(result, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(result[0].ActualTranslation, Is.EqualTo("Versionshinweise"));
            Assert.That(result[0].MatchMethod, Is.EqualTo("NAVIGATION_ID"));
            Assert.That(result[0].Status, Is.EqualTo("PASS_EXACT"));
        });
    }

    [Test]
    public void MissingNavigationIdDoesNotStealIdenticalContentText()
    {
        var en = Snapshot("""{"strings":[{"text":"Installation","path":"en/path","kind":"navigation","key":"nav:123"}]}""");
        var de = Snapshot("""{"strings":[{"text":"Installation","path":"de/path","kind":"content"}]}""");
        var result = TranslationAudit.Compare(en, de, new());
        Assert.That(result, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(result[0].ActualTranslation, Is.Empty);
            Assert.That(result[0].Status, Is.EqualTo("EXTRACTION_MISSING_REVIEW"));
            Assert.That(result[1].Status, Is.EqualTo("UNMATCHED_TARGET_REVIEW"));
        });
    }

    [Test]
    public void DuplicateNavigationIdsAreReportedAsAmbiguous()
    {
        var en = Snapshot("""{"strings":[{"text":"Help","kind":"navigation","key":"nav:123"}]}""");
        var de = Snapshot("""{"strings":[{"text":"Hilfe","kind":"navigation","key":"nav:123"},{"text":"Hilfe 2","kind":"navigation","key":"nav:123"}]}""");
        var result = TranslationAudit.Compare(en, de, new());
        Assert.That(result, Is.Not.Empty);
        Assert.That(result[0].Status, Is.EqualTo("EXTRACTION_MISSING_REVIEW"));
        Assert.That(result[0].Diagnostic, Does.Contain("Duplicate navigation ID"));
    }

    [TestCase("https://help.autodesk.com/view/ACD/2027/ENU/?guid=GUID-ABC", "https://help.autodesk.com/view/ACD/2027/DEU/?guid=GUID-ABC", true)]
    [TestCase("/view/ACD/2027/ENU/?guid=GUID-ABC&p=x", "/view/ACD/2027/DEU/?guid=GUID-ABC", true)]
    [TestCase("https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD/files/a.htm", "https://help.autodesk.com/cloudhelp/2027/DEU/AutoCAD/files/a.htm", true)]
    [TestCase("https://help.autodesk.com/view/ACD/2027/ENU/?guid=GUID-ABC", "https://help.autodesk.com/view/ACD/2027/DEU/?guid=GUID-XYZ", false)]
    public void NormalizeHrefTreatsLocaleAsEquivalentButKeepsTopicGuid(string english, string german, bool equal)
    {
        var a = TranslationAudit.NormalizeHref(english);
        var b = TranslationAudit.NormalizeHref(german);
        Assert.That(a == b, Is.EqualTo(equal), $"{a} vs {b}");
    }

    [Test]
    public void ContentLinksMatchByNormalizedHrefWhenPathsDiffer()
    {
        var en = Snapshot("""{"strings":[{"text":"What's New","path":"body>div:nth-of-type(1)>a","kind":"content","href":"/view/ACD/2027/ENU/?guid=GUID-1"},{"text":"Install","path":"body>div:nth-of-type(2)>a","kind":"content","href":"/view/ACD/2027/ENU/?guid=GUID-2"}]}""");
        var de = Snapshot("""{"strings":[{"text":"Installieren","path":"body>div:nth-of-type(9)>a","kind":"content","href":"/view/ACD/2027/DEU/?guid=GUID-2"},{"text":"Neuerungen","path":"body>div:nth-of-type(8)>a","kind":"content","href":"/view/ACD/2027/DEU/?guid=GUID-1"}]}""");
        var result = TranslationAudit.Compare(en, de, new());
        Assert.That(result, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(result[0].ActualTranslation, Is.EqualTo("Neuerungen"));
            Assert.That(result[0].MatchMethod, Is.EqualTo("NORMALIZED_HREF"));
            Assert.That(result[1].ActualTranslation, Is.EqualTo("Installieren"));
        });
    }
}
