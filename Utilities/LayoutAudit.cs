using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record LayoutElement(
    string Path, string Text, double X, double Y, double Width, double Height,
    string TextAlign, string VerticalAlign, string FontSize, string FontWeight,
    string FontFamily, string WhiteSpace, double ScrollWidth, double ClientWidth,
    double ScrollHeight, double ClientHeight, bool IsClipped, int EstimatedLines,
    double ParentX = 0, double ParentWidth = 0, string ParentDisplay = "",
    string PositionMode = "", string ParentTextAlign = "");

public sealed record LayoutSnapshot(
    string Url, int ViewportWidth, double DocumentWidth, List<LayoutElement> Elements);

public sealed record LayoutIssue(
    string EnglishPath, string EnglishText, string TargetText,
    string Check, string Status, string Details);

public sealed class LayoutSettings
{
    public double PositionTolerancePx { get; init; } = 12;
    public double FontSizeTolerancePx { get; init; } = 1;
    public double OverflowTolerancePx { get; init; } = 2;
    public bool RequireSameFontWeight { get; init; } = true;
    public bool RequireSameTextAlignment { get; init; } = true;
    public bool RequireSameVerticalAlignment { get; init; } = false;
    public bool FlagAdditionalWrappingForReview { get; init; } = true;
    public int ScrollbarTolerancePx { get; init; } = 20;
    /// <summary>
    /// Inline text (links, buttons, labels) narrower than this fraction of the source width is flagged for review:
    /// much shorter translations (e.g. Chinese) can leave buttons, tabs and centred labels misaligned. 0 = off.
    /// </summary>
    public double ShrinkRatioForReview { get; init; }
}

public static class LayoutAudit
{
    private const string CaptureScript = """
        const norm = s => (s || '').replace(/\s+/g, ' ').trim();
        const pathOf = el => {
          const parts = [];
          for (let node = el; node && node.nodeType === 1; node = node.parentElement) {
            const tag = node.tagName.toLowerCase();
            let index = 1;
            for (let sib = node.previousElementSibling; sib; sib = sib.previousElementSibling)
              if (sib.tagName === node.tagName) index++;
            parts.unshift(`${tag}:nth-of-type(${index})`);
            if (tag === 'body') break;
          }
          return parts.join('>');
        };
        const visible = el => {
          const s = getComputedStyle(el);
          const r = el.getBoundingClientRect();
          return s.display !== 'none' && s.visibility !== 'hidden' &&
            Number(s.opacity) !== 0 && r.width > 0 && r.height > 0;
        };
        const elements = [];
        const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
        const seen = new Set();
        let node;
        while ((node = walker.nextNode())) {
          const text = norm(node.textContent);
          if (!text || !/[\p{L}\p{N}]/u.test(text)) continue;
          const el = node.parentElement;
          if (!el || !visible(el)) continue;
          const path = pathOf(el);
          if (seen.has(path)) continue;
          seen.add(path);
          const style = getComputedStyle(el);
          const r = el.getBoundingClientRect();
          const lineHeight = parseFloat(style.lineHeight) || parseFloat(style.fontSize) * 1.2 || 16;
          const overflowX = ['hidden', 'clip'].includes(style.overflowX);
          const overflowY = ['hidden', 'clip'].includes(style.overflowY);
          const clipped = (overflowX && el.scrollWidth > el.clientWidth + 2) ||
                          (overflowY && el.scrollHeight > el.clientHeight + 2);
          elements.push({
            path, text, x: r.left + scrollX, y: r.top + scrollY,
            width: r.width, height: r.height,
            textAlign: style.textAlign, verticalAlign: style.verticalAlign,
            fontSize: style.fontSize, fontWeight: style.fontWeight,
            fontFamily: style.fontFamily, whiteSpace: style.whiteSpace,
            scrollWidth: el.scrollWidth, clientWidth: el.clientWidth,
            scrollHeight: el.scrollHeight, clientHeight: el.clientHeight,
            isClipped: clipped,
            estimatedLines: Math.max(1, Math.round(r.height / lineHeight)),
            parentX: el.parentElement?.getBoundingClientRect().left ?? r.left,
            parentWidth: el.parentElement?.getBoundingClientRect().width ?? r.width,
            parentDisplay: el.parentElement ? getComputedStyle(el.parentElement).display : '',
            positionMode: style.display,
            parentTextAlign: el.parentElement ? getComputedStyle(el.parentElement).textAlign : '' 
          });
        }
        return JSON.stringify({
          url: location.href,
          viewportWidth: document.documentElement.clientWidth,
          documentWidth: document.documentElement.scrollWidth,
          elements
        });
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static LayoutSnapshot Capture(IWebDriver driver)
    {
        var json = ((IJavaScriptExecutor)driver).ExecuteScript(CaptureScript)?.ToString();
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Layout capture returned no data.");
        return JsonSerializer.Deserialize<LayoutSnapshot>(json, JsonOptions)
               ?? throw new InvalidOperationException("Could not deserialize layout snapshot.");
    }

    public static List<LayoutIssue> Compare(
        LayoutSnapshot english, LayoutSnapshot german, LayoutSettings? settings = null,
        string sourceCode = "ENU", string targetCode = "DEU")
    {
        settings ??= new LayoutSettings();
        var issues = new List<LayoutIssue>();
        if (english.ViewportWidth != german.ViewportWidth)
        {
            // A vertical scrollbar on only one page changes clientWidth by roughly 15-20 px;
            // that is a content-length effect, not a broken layout.
            var delta = Math.Abs(english.ViewportWidth - german.ViewportWidth);
            issues.Add(new LayoutIssue("", "", "", "VIEWPORT_WIDTH",
                delta <= settings.ScrollbarTolerancePx ? "REVIEW" : "FAIL",
                $"{sourceCode}={english.ViewportWidth}, {targetCode}={german.ViewportWidth}, delta={delta}px"));
        }
        if (german.DocumentWidth > german.ViewportWidth + settings.OverflowTolerancePx)
            issues.Add(new LayoutIssue("", "", "", "DOCUMENT_HORIZONTAL_OVERFLOW", "FAIL",
                $"{targetCode} document width={german.DocumentWidth}, viewport={german.ViewportWidth}"));

        // Exact DOM paths provide high-confidence element correspondence.
        // Unmatched paths are reported for review rather than guessed from text similarity.
        var germanByPath = german.Elements
            .GroupBy(x => x.Path, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var en in english.Elements)
        {
            if (!germanByPath.TryGetValue(en.Path, out var de))
            {
                issues.Add(new LayoutIssue(en.Path, en.Text, "", "ELEMENT_MAPPING", "REVIEW",
                    $"No {targetCode} element at the same DOM path. Verify page structure before judging alignment."));
                continue;
            }
            matched.Add(de.Path);
            void Check(string check, bool ok, string details, string status = "FAIL")
            {
                issues.Add(new LayoutIssue(en.Path, en.Text, de.Text, check,
                    ok ? "PASS" : status, details));
            }
            if (settings.RequireSameTextAlignment)
                Check("TEXT_ALIGN", en.TextAlign == de.TextAlign,
                    $"{sourceCode}={en.TextAlign}; {targetCode}={de.TextAlign}");
            if (settings.RequireSameVerticalAlignment)
                Check("VERTICAL_ALIGN", en.VerticalAlign == de.VerticalAlign,
                    $"{sourceCode}={en.VerticalAlign}; {targetCode}={de.VerticalAlign}");
            if (settings.RequireSameFontWeight)
                Check("FONT_WEIGHT", en.FontWeight == de.FontWeight,
                    $"{sourceCode}={en.FontWeight}; {targetCode}={de.FontWeight}");
            var fontDelta = Math.Abs(ParsePixels(en.FontSize) - ParsePixels(de.FontSize));
            Check("FONT_SIZE", fontDelta <= settings.FontSizeTolerancePx,
                $"{sourceCode}={en.FontSize}; {targetCode}={de.FontSize}; delta={fontDelta:F1}px");
            // Inline-flow positions move when preceding translated text changes width.
            // A position shift alone is not a defect: validate the containing layout
            // and actual glyph overlap separately in UiLayoutAudit.
            var inlineFlow = en.PositionMode.StartsWith("inline", StringComparison.OrdinalIgnoreCase)
                || de.PositionMode.StartsWith("inline", StringComparison.OrdinalIgnoreCase);
            var enInset = en.X - en.ParentX;
            var deInset = de.X - de.ParentX;
            var enRightInset = en.ParentX + en.ParentWidth - (en.X + en.Width);
            var deRightInset = de.ParentX + de.ParentWidth - (de.X + de.Width);
            var rightAligned = en.ParentTextAlign is "right" or "end"
                && de.ParentTextAlign is "right" or "end";
            var relativeDelta = rightAligned
                ? Math.Abs(enRightInset - deRightInset)
                : Math.Abs(enInset - deInset);
            if (inlineFlow)
                Check("HORIZONTAL_POSITION", true,
                    $"Inline flow: {sourceCode}={en.X:F1}px; {targetCode}={de.X:F1}px; " +
                    $"position shift is content-dependent; inspect overlap/overflow separately.");
            else
                Check("HORIZONTAL_POSITION", relativeDelta <= settings.PositionTolerancePx,
                    $"Parent-relative {(rightAligned ? "right" : "left")} inset: " +
                    $"{sourceCode}={(rightAligned ? enRightInset : enInset):F1}px; " +
                    $"{targetCode}={(rightAligned ? deRightInset : deInset):F1}px; delta={relativeDelta:F1}px");
            // Y coordinates may legitimately shift due to preceding translated text wrapping.
            var yDelta = Math.Abs(en.Y - de.Y);
            Check("VERTICAL_POSITION", yDelta <= settings.PositionTolerancePx,
                $"{sourceCode}={en.Y:F1}px; {targetCode}={de.Y:F1}px; delta={yDelta:F1}px", "REVIEW");
            // Only clipping introduced by the target page is a localization defect.
            Check("TEXT_CLIPPING", !(de.IsClipped && !en.IsClipped),
                $"{sourceCode} clipped={en.IsClipped}; {targetCode} clipped={de.IsClipped}; scroll={de.ScrollWidth}x{de.ScrollHeight}; " +
                $"client={de.ClientWidth}x{de.ClientHeight}");
            if (settings.ShrinkRatioForReview > 0 && inlineFlow && en.Width >= 40 && de.Width > 0)
            {
                var ratio = de.Width / en.Width;
                Check("TEXT_MUCH_SHORTER", ratio >= settings.ShrinkRatioForReview,
                    $"{sourceCode} width={en.Width:F0}px; {targetCode} width={de.Width:F0}px; ratio={ratio:P0} " +
                    $"(review below {settings.ShrinkRatioForReview:P0}: check alignment of the surrounding layout)", "REVIEW");
            }
            if (settings.FlagAdditionalWrappingForReview)
                Check("TEXT_WRAPPING", de.EstimatedLines <= en.EstimatedLines,
                    $"{sourceCode} estimated lines={en.EstimatedLines}; {targetCode}={de.EstimatedLines}", "REVIEW");
        }
        foreach (var de in german.Elements.Where(x => !matched.Contains(x.Path)))
            issues.Add(new LayoutIssue("", "", de.Text, "EXTRA_TARGET_ELEMENT", "REVIEW",
                $"{targetCode} DOM path={de.Path} has no matching {sourceCode} path."));
        return issues;
    }

    private static double ParsePixels(string value) =>
        double.TryParse(value.Replace("px", "", StringComparison.OrdinalIgnoreCase),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : 0;

    public static void SaveJson<T>(string path, T value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));

    public static void WriteCsv(string path, IEnumerable<LayoutIssue> issues)
    {
        static string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("EnglishPath,EnglishText,TargetText,Check,Status,Details");
        foreach (var issue in issues)
            writer.WriteLine(string.Join(",", Esc(issue.EnglishPath), Esc(issue.EnglishText),
                Esc(issue.TargetText), Esc(issue.Check), Esc(issue.Status), Esc(issue.Details)));
    }
}
