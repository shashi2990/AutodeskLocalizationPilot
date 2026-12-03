using System.Text.Json;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>Browser-free tests for Simplified Chinese (CHS) support and the settings it introduced.</summary>
[TestFixture]
public sealed class ChineseUnitTests
{
    private static readonly TextComparison ChineseComparison = new()
    { NormalizationForm = "NFKC", IgnoreSpacesAroundCjk = true, FoldCjkPunctuation = true };
    private static readonly TextNormalizer Chinese = new(ChineseComparison);

    private static JsonElement Page(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string ProjectFile(string relative)
    {
        var path = Path.Combine(AppContext.BaseDirectory, relative);
        return File.Exists(path) ? path : Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", relative);
    }

    // ---------------- Text normalization ----------------

    [TestCase("ＡｕｔｏＣＡＤ ２０２７", "AutoCAD 2027")]           // full-width Latin and digits
    [TestCase("自定义和  AutoLISP", "自定义和 AutoLISP")]           // double space as on the live site
    [TestCase("自定义和AutoLISP", "自定义和 AutoLISP")]             // no space next to CJK
    [TestCase("命令：LINE（直线）", "命令: LINE (直线)")]            // full-width punctuation
    [TestCase("安装。", "安装.")]                                    // ideographic full stop
    public void ChineseComparisonFoldsWidthSpacingAndPunctuation(string a, string b) =>
        Assert.That(Chinese.ExactEqual(a, b), Is.True, $"'{Chinese.Normalize(a)}' vs '{Chinese.Normalize(b)}'");

    [Test]
    public void ChineseComparisonStillSeesDifferentWords() =>
        Assert.That(Chinese.ExactEqual("下载", "下载内容"), Is.False);

    [Test]
    public void DefaultComparisonIsUnchangedForGermanAndItalian()
    {
        // NFC only, whitespace collapsed, case-sensitive: exactly the pre-CHS rule.
        Assert.Multiple(() =>
        {
            Assert.That(TextNormalizer.Default.ExactEqual("Erste  Schritte", "Erste Schritte"), Is.True);
            Assert.That(TextNormalizer.Default.ExactEqual("ＡＢＣ", "ABC"), Is.False);
            Assert.That(TextNormalizer.Default.ExactEqual("download", "Download"), Is.False);
            Assert.That(TextNormalizer.Default.LooseEqual("download", "Download"), Is.True);
        });
    }

    [TestCase("Downloads", "Han", true)]
    [TestCase("AutoCAD 用户手册", "Han", false)]
    [TestCase("2027", "Han", false)]          // no letters: not "left in English"
    [TestCase("Downloads", "", false)]        // no script requirement (DEU, ITA)
    public void UntranslatedIsDetectedByScript(string text, string script, bool expected) =>
        Assert.That(TextNormalizer.LooksUntranslated(text, script), Is.EqualTo(expected));

    [Test]
    public void UnknownScriptIsAConfigurationError() =>
        Assert.Throws<InvalidOperationException>(() => TextNormalizer.ContainsScript("x", "Klingon"));

    // ---------------- Translation validation ----------------

    [Test]
    public void ChineseApprovedTranslationsAreMatchedIncorrectOrMissing()
    {
        var en = Page("""{"strings":[{"text":"Downloads","path":"a"},{"text":"Resources","path":"b"},{"text":"Installation","path":"c"},{"text":"Customization and AutoLISP","path":"d"},{"text":"Quick References","path":"e"}]}""");
        var zh = Page("""{"strings":[{"text":"Downloads","path":"a"},{"text":"资源库","path":"b"},{"text":"安装","path":"c"},{"text":"自定义和  AutoLISP","path":"d"},{"text":"Quick Refs","path":"e"}]}""");
        var approved = new Dictionary<string, string>
        {
            ["Downloads"] = "下载", ["Resources"] = "资源", ["Installation"] = "安装",
            ["Customization and AutoLISP"] = "自定义和 AutoLISP", ["Quick References"] = "快速参考",
        };
        var r = TranslationAudit.Compare(en, zh, new(), approved, Chinese, "Han").Where(x => x.English.Length > 0)
            .ToDictionary(x => x.English, x => x.Status);
        Assert.Multiple(() =>
        {
            Assert.That(r["Downloads"], Is.EqualTo("MISSING_TRANSLATION"));                 // identical to English
            Assert.That(r["Quick References"], Is.EqualTo("MISSING_TRANSLATION"));          // English text, not identical
            Assert.That(r["Resources"], Is.EqualTo("INCORRECT_TRANSLATION"));
            Assert.That(r["Installation"], Is.EqualTo("APPROVED_MATCH"));
            Assert.That(r["Customization and AutoLISP"], Is.EqualTo("APPROVED_MATCH"));      // double space ignored
        });
    }

    [Test]
    public void ShippedChineseExpectedFileLoadsAsUtf8()
    {
        var approved = TranslationAudit.LoadApproved(ProjectFile(Path.Combine("TestData", "zh-CN.json")));
        Assert.Multiple(() =>
        {
            Assert.That(approved["Getting Started"], Is.EqualTo("快速入门"));
            Assert.That(approved["Legal Notices & Trademarks"], Is.EqualTo("法律声明和商标"));
            Assert.That(approved.Keys.Any(k => k.StartsWith('_')), Is.False);
            Assert.That(approved.Values.All(v => TextNormalizer.ContainsScript(v, "Han")), Is.True);
        });
    }

    // ---------------- Configuration ----------------

    [Test]
    public void ShippedLanguagesFileConfiguresChinese()
    {
        var settings = LanguageSettings.Load(ProjectFile("languages.json"));
        var chs = settings.Targets.Single(t => t.Code == "CHS");
        Assert.Multiple(() =>
        {
            Assert.That(settings.Targets.Select(t => t.Code), Is.EqualTo(new[] { "DEU", "ITA", "CHS" }));
            Assert.That(chs.NativeName, Is.EqualTo("简体中文"));
            Assert.That(chs.Culture, Is.EqualTo("zh"));
            Assert.That(chs.ExpectedScript, Is.EqualTo("Han"));
            Assert.That(chs.CheckGlyphs, Is.True);
            Assert.That(chs.TextComparison!.NormalizationForm, Is.EqualTo("NFKC"));
            Assert.That(chs.Layout!.ShrinkRatioForReview, Is.EqualTo(0.35));
            Assert.That(chs.FilePrefix, Is.EqualTo("chinese-simplified"));
            Assert.That(chs.ApprovedTranslationsReviewed, Is.False);
            // German and Italian keep their previous behaviour: no new settings.
            Assert.That(settings.Targets.Where(t => t.Code != "CHS").All(t => !t.CheckGlyphs && t.TextComparison == null &&
                t.ExpectedScript == "" && t.Layout == null), Is.True);
        });
    }

    [Test]
    public void ChineseCanBeSelectedAloneAndLocalizesUrls()
    {
        var settings = LanguageSettings.Load(ProjectFile("languages.json"));
        Assert.That(settings.Selected("CHS").Select(t => t.Code), Is.EqualTo(new[] { "CHS" }));
        Assert.That(LanguageSettings.Localize("https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD-Core/files/a.htm", "ENU", "CHS"),
            Is.EqualTo("https://help.autodesk.com/cloudhelp/2027/CHS/AutoCAD-Core/files/a.htm"));
        Assert.That(TranslationAudit.NormalizeHref("/view/ACD/2027/CHS/?guid=G-1"), Is.EqualTo(TranslationAudit.NormalizeHref("/view/ACD/2027/ENU/?guid=G-1")));
    }

    [Test]
    public void LayoutTolerancesKeepDefaultsWhenUnset()
    {
        var s = new LayoutTolerances { ShrinkRatioForReview = 0.35 }.Apply();
        Assert.Multiple(() =>
        {
            Assert.That(s.ShrinkRatioForReview, Is.EqualTo(0.35));
            Assert.That(s.PositionTolerancePx, Is.EqualTo(new LayoutSettings().PositionTolerancePx));
            Assert.That(s.ScrollbarTolerancePx, Is.EqualTo(new LayoutSettings().ScrollbarTolerancePx));
        });
    }

    [Test]
    public void UiLayoutOverridesApplyPerLanguage()
    {
        using var doc = JsonDocument.Parse("""{"AlignmentTolerancePx": 6}""");
        var overrides = new Dictionary<string, JsonElement> { ["AlignmentTolerancePx"] = doc.RootElement.GetProperty("AlignmentTolerancePx").Clone() };
        var o = UiLayoutOptions.FromJson("""{"AlignmentTolerancePx": 4, "MaxElements": 800}""", overrides);
        Assert.That(o.AlignmentTolerancePx, Is.EqualTo(6));
        Assert.That(o.MaxElements, Is.EqualTo(800));
        Assert.Throws<InvalidOperationException>(() => UiLayoutOptions.FromJson("{}",
            new Dictionary<string, JsonElement> { ["NoSuchSetting"] = doc.RootElement.GetProperty("AlignmentTolerancePx").Clone() }));
    }

    // ---------------- Layout: much shorter text ----------------

    private static LayoutElement Inline(double width) =>
        new("body>a", "t", 0, 0, width, 20, "left", "baseline", "14px", "400", "Arial", "normal",
            width, width, 20, 20, false, 1, PositionMode: "inline-block");

    [Test]
    public void MuchShorterInlineTextIsReviewOnlyWhenEnabled()
    {
        LayoutSnapshot Snap(double w) => new("u", 1000, 1000, new() { Inline(w) });
        var enabled = LayoutAudit.Compare(Snap(200), Snap(50), new LayoutTolerances { ShrinkRatioForReview = 0.35 }.Apply(), "ENU", "CHS");
        var defaults = LayoutAudit.Compare(Snap(200), Snap(50));
        Assert.Multiple(() =>
        {
            Assert.That(enabled.Single(i => i.Check == "TEXT_MUCH_SHORTER").Status, Is.EqualTo("REVIEW"));
            Assert.That(defaults.Any(i => i.Check == "TEXT_MUCH_SHORTER"), Is.False); // DEU/ITA unchanged
        });
    }

    // ---------------- Glyphs and encoding ----------------

    private static GlyphCapture Glyphs(params (string Type, string Ch)[] issues) =>
        new("zh-Hans", "UTF-8", 100, true, new() { "Arial" },
            issues.Select(i => new GlyphIssue(i.Type, i.Ch, "U+0000", "Arial", "body>p", "text", new UiBox(0, 0, 10, 10))).ToList());

    [Test]
    public void GlyphProblemsAlreadyOnEnglishPageAreBaseline()
    {
        var fresh = GlyphAudit.NewInTarget(Glyphs(("MOJIBAKE", "?")), Glyphs(("MOJIBAKE", "?"), ("MISSING_GLYPH", "龘")));
        Assert.That(fresh.Select(i => i.Type + i.Character), Is.EqualTo(new[] { "MISSING_GLYPH龘" }));
    }

    [Test]
    public void NonUtf8CharsetIsDetected()
    {
        Assert.That(GlyphAudit.IsUtf8(Glyphs()), Is.True);
        Assert.That(GlyphAudit.IsUtf8(Glyphs() with { Charset = "GB2312" }), Is.False);
    }

    [Test]
    public void ChinesePageWithoutHanCharactersAndMissingGlyphIsReported()
    {
        var target = new PageTarget("t", "Topic", "Topic", "https://x/ENU/a.htm", "https://x/CHS/a.htm", false, "ENU", "CHS");
        PageCapture Cap(string url, string text, GlyphCapture? g)
        {
            using var doc = JsonDocument.Parse($$"""{"strings":[{"text":"{{text}}","path":"p"}],"clipped":[],"viewport":1000,"clientWidth":1000,"documentWidth":1000}""");
            return new PageCapture { Url = url, FinalUrl = url, HttpStatus = 200, Title = "t", Page = doc.RootElement.Clone(), Glyphs = g };
        }
        var result = PagePairAudit.Compare(target, Cap(target.EnglishUrl, "Draw a line", Glyphs()),
            Cap(target.TargetUrl, "Draw a line now", Glyphs(("MISSING_GLYPH", "线"))), null,
            new PageCompareOptions(null, Chinese, "Han", true));
        Assert.Multiple(() =>
        {
            Assert.That(result.WithoutTargetScript, Is.EqualTo(new[] { "Draw a line now" }));
            Assert.That(result.GlyphIssues.Single().Character, Is.EqualTo("线"));
            Assert.That(result.Marks.Any(m => m.Type == "MISSING_GLYPH"), Is.True);
        });
    }

    // ---------------- UTF-8 output ----------------

    [Test]
    public void JsonResultsKeepChineseReadable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"chs-{Guid.NewGuid():N}.json");
        JsonOutput.Write(path, new { Title = "帮助", Text = "Größe" });
        var bytes = File.ReadAllBytes(path);
        var text = File.ReadAllText(path);
        File.Delete(path);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("帮助"));
            Assert.That(text, Does.Contain("Größe"));
            Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), Is.False); // UTF-8 without BOM for JSON
        });
    }

    [Test]
    public void ChineseFooterUrlsMatchTheirEnglishCounterparts()
    {
        FooterAudit.AddLocaleSegments(new LocaleInfo("CHS", "zh", "Chinese (Simplified)", "简体中文", "zh-Hans") { UrlLocaleSegments = new[] { "zh-cn" } });
        Assert.That(FooterAudit.NormalizeUrl("https://www.autodesk.com/zh-cn/company/privacy"),
            Is.EqualTo(FooterAudit.NormalizeUrl("https://www.autodesk.com/company/privacy")));
    }
}
