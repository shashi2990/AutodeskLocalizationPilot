using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record GlyphIssue(string Type, string Character, string CodePoint, string Font, string Path,
    string Text, UiBox Box);

public sealed record GlyphCapture(string Lang, string Charset, int CheckedCharacters, bool Complete,
    List<string> FontsForNonLatin, List<GlyphIssue> Issues);

/// <summary>
/// Rendering and encoding checks for non-Latin text (used for CHS, configurable per language):
/// <list type="bullet">
/// <item>MISSING_GLYPH: a character draws the same as the font's "tofu" box (reference rare/unassigned code points, or several characters drawing identically);</item>
/// <item>REPLACEMENT_CHARACTER: U+FFFD in the page (bytes lost while decoding);</item>
/// <item>MOJIBAKE: UTF-8 read as Latin-1 ("å¸®åŠ©" instead of "帮助") or "???" runs.</item>
/// </list>
/// The glyph check draws each distinct character once per font on a canvas, so it uses the same
/// fonts and system fallback as the page. Results depend on the fonts installed on the test machine.
/// </summary>
public static class GlyphAudit
{
    public static GlyphCapture Capture(IWebDriver driver, int maxCharacters = 4000)
    {
        var raw = ((IJavaScriptExecutor)driver).ExecuteScript(Script, maxCharacters)?.ToString();
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException("Glyph audit returned no data");
        return JsonSerializer.Deserialize<GlyphCapture>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Cannot parse glyph audit");
    }

    private const string Script = """
        const max = arguments[0] === undefined || arguments[0] === null ? 4000 : Number(arguments[0]);
        const path = e => { const p = []; for (let n = e; n && n.nodeType === 1 && n !== document.documentElement; n = n.parentElement) {
          let i = 1; for (let s = n.previousElementSibling; s; s = s.previousElementSibling) if (s.tagName === n.tagName) i++;
          p.unshift(n.tagName.toLowerCase() + ':nth-of-type(' + i + ')'); } return p.join('>'); };
        const visible = e => { for (let p = e; p && p.nodeType === 1; p = p.parentElement) { const s = getComputedStyle(p);
          if (s.display === 'none' || s.visibility === 'hidden') return false; } const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
        const round = n => Math.round(n * 10) / 10;
        const canvas = document.createElement('canvas'); canvas.width = 40; canvas.height = 40;
        const g = canvas.getContext('2d', { willReadFrequently: true });
        // Signature of one character in one font: pixel hash + advance width, plus how many pixels are inked.
        const sig = (ch, font) => { g.clearRect(0, 0, 40, 40); g.font = '28px ' + font; g.textBaseline = 'top'; g.fillText(ch, 4, 4);
          const d = g.getImageData(0, 0, 40, 40).data; let h = 0, ink = 0; for (let i = 3; i < d.length; i += 4) { h = (h * 31 + d[i]) | 0; if (d[i]) ink++; }
          return { key: h + ':' + g.measureText(ch).width.toFixed(2), ink }; };
        // Reference "missing" renderings: rarely covered CJK Extension G/H ideographs and unassigned code points.
        const tofuCache = new Map();
        const tofu = font => { if (!tofuCache.has(font))
          tofuCache.set(font, ['\u{3134A}', '\u{31350}', '\u{323AF}', '͸', '԰'].map(c => sig(c, font)).filter(r => r.ink > 0).map(r => r.key));
          return tofuCache.get(font); };
        // Different characters only render pixel-identical in one font when both are the missing-glyph box.
        const byFont = new Map();
        const issues = [], seen = new Set(), fonts = new Set(); let checked = 0, complete = true;
        const add = (type, ch, font, el, text) => { if (issues.length >= 300) return; const r = el.getBoundingClientRect();
          issues.push({ Type: type, Character: ch, CodePoint: ch ? 'U+' + ch.codePointAt(0).toString(16).toUpperCase().padStart(4, '0') : '',
            Font: font, Path: path(el), Text: text.slice(0, 80), Box: { X: round(r.left), Y: round(r.top), Width: round(r.width), Height: round(r.height) } }); };
        const mojibake = /â€|Ã[\u0080-¿ -¿]|ï»¿|[ä-é][\u0080-¿]{2}/;
        // "???" only means lost characters on a page that otherwise carries non-ASCII text.
        const pageHasNonAscii = /[^\x00-\x7F]/.test((document.body.innerText || '').slice(0, 5000));
        const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
        let node;
        while ((node = walker.nextNode())) {
          const text = (node.textContent || '').trim();
          if (!text) continue;
          const el = node.parentElement;
          if (!el || el.closest('script,style,noscript,svg,template') || !visible(el)) continue;
          if (text.includes('�')) add('REPLACEMENT_CHARACTER', '�', '', el, text);
          if (mojibake.test(text)) add('MOJIBAKE', '', '', el, text);
          else if (pageHasNonAscii && /\?{3,}/.test(text)) add('MOJIBAKE', '?', '', el, text);
          const s = getComputedStyle(el);
          const font = `${s.fontStyle} ${s.fontWeight} ${s.fontFamily}`.trim();
          for (const ch of text) {
            const cp = ch.codePointAt(0);
            if (cp < 0x2E80 || cp === 0xFFFD) continue;          // check CJK and later blocks (Latin text is covered by the page font)
            const key = font + '|' + ch;
            if (seen.has(key)) continue;
            if (seen.size >= max) { complete = false; break; }
            seen.add(key); checked++; fonts.add(s.fontFamily);
            const r = sig(ch, font);
            if (r.ink === 0) continue;                              // blank glyphs (ideographic space, selectors)
            if (tofu(font).includes(r.key)) { add('MISSING_GLYPH', ch, s.fontFamily, el, text); continue; }
            if (!byFont.has(font)) byFont.set(font, new Map());
            const groups = byFont.get(font);
            if (!groups.has(r.key)) groups.set(r.key, []);
            groups.get(r.key).push({ ch, el, text, family: s.fontFamily });
          }
        }
        for (const groups of byFont.values())
          for (const list of groups.values())
            if (list.length >= 2) for (const x of list) add('MISSING_GLYPH', x.ch, x.family, x.el, x.text);
        return JSON.stringify({ Lang: document.documentElement.lang || '', Charset: document.characterSet || '',
          CheckedCharacters: checked, Complete: complete, FontsForNonLatin: [...fonts].slice(0, 20), Issues: issues });
        """;

    /// <summary>Glyph and encoding problems on the target page that the source page does not have (by type and character).</summary>
    public static List<GlyphIssue> NewInTarget(GlyphCapture? source, GlyphCapture target)
    {
        var baseline = new HashSet<string>((source?.Issues ?? new()).Select(i => i.Type + "|" + i.Character), StringComparer.Ordinal);
        return target.Issues.Where(i => !baseline.Contains(i.Type + "|" + i.Character)).ToList();
    }

    /// <summary>Encoding declared by the page: anything but UTF-8 is a problem for CJK content.</summary>
    public static bool IsUtf8(GlyphCapture capture) =>
        capture.Charset.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) || capture.Charset.Length == 0;

    /// <summary>Boxes to highlight on the screenshot, in the UI layout audit's format.</summary>
    public static List<UiLayoutIssue> AsMarks(IEnumerable<GlyphIssue> issues, string language) =>
        issues.Select(i => new UiLayoutIssue("Glyphs", language, i.Type, $"{i.Character} {i.CodePoint}", "", i.Box, null,
            i.Text, "FAIL", i.Path)).ToList();
}
