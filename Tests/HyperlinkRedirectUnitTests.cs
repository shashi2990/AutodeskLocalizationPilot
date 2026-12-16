using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

[TestFixture]
public sealed class HyperlinkRedirectUnitTests
{
    [TestCase("ENU", "FAIL", "LOCALIZATION_WRONG_LOCALE")]
    [TestCase("DEU", "PASS", "MATCHED")]
    public void RedirectToSourceLocaleIsDetected(string finalLocale, string status, string category)
    {
        const string en = "https://help.autodesk.com/cloudhelp/2027/ENU/a.htm";
        const string de = "https://help.autodesk.com/cloudhelp/2027/DEU/a.htm";
        var english = new List<HyperlinkItem> { new("Help", "", "a", en, en, en, "ENU", 0) };
        var target = new List<HyperlinkItem> { new("Hilfe", "", "a", de, de, de, "DEU", 0) };
        var checks = new Dictionary<string, HyperlinkCheck>
        {
            [en] = new(en, "PASS", 200, en, "HTTP success"),
            [de] = new(de, "PASS", 200, $"https://help.autodesk.com/cloudhelp/2027/{finalLocale}/a.htm", "HTTP success")
        };
        var result = HyperlinkAudit.Compare(english, target, checks, "DEU").Single();
        Assert.That(result.Status, Is.EqualTo(status));
        Assert.That(result.Category, Is.EqualTo(category));
    }
}
