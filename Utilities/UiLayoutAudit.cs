using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public sealed class UiLayoutOptions
{
    public double AlignmentTolerancePx { get; set; } = 4;
    public double OverlapTolerancePx { get; set; } = 3;
    public double MinimumGapPx { get; set; } = 3.5;
    public double MinimumPaddingPx { get; set; } = 2;
    public double SpacingPrecisionPx { get; set; } = 0.15; // CSS fractional-pixel rounding
    public bool AllowTouchingListItems { get; set; } = true; // Existing Autodesk navigation/footer design
    public double ClippingTolerancePx { get; set; } = 2;
    public double GridTolerancePx { get; set; } = 5;
    public double GridSizePx { get; set; } = 0; // 0 disables optional grid alignment
    public int MaxElements { get; set; } = 800;
    public int MaxIssues { get; set; } = 150;
    public bool CheckAlignment { get; set; } = true;
    public bool CheckOverlap { get; set; } = true;
    public bool CheckClipping { get; set; } = true;
    public bool CheckSpacing { get; set; } = true;
    public bool CheckGrid { get; set; } = false;
    public bool HighlightScreenshot { get; set; } = true;
    public string Selector { get; set; } = "h1,h2,h3,h4,p,li,a,button,label,input,select,textarea,span,[role='button'],[role='dialog']";
    public string IgnoreSelector { get; set; } = "script,style,[aria-hidden='true'],[data-layout-ignore],.allure-layout-overlay";

    /// <summary>Reads ui-layout-config.json content, then applies per-language overrides (same property names).</summary>
    public static UiLayoutOptions FromJson(string json, IReadOnlyDictionary<string, JsonElement>? overrides = null)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json)!.AsObject();
        foreach (var (key, value) in overrides ?? new Dictionary<string, JsonElement>())
        {
            if (typeof(UiLayoutOptions).GetProperty(key, System.Reflection.BindingFlags.IgnoreCase | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance) == null)
                throw new InvalidOperationException($"Unknown UiLayout override '{key}' in languages.json");
            var existing = node.Select(kv => kv.Key).FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (existing != null) node.Remove(existing);
            node[key] = System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText());
        }
        return node.Deserialize<UiLayoutOptions>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new UiLayoutOptions();
    }
}

public sealed record UiBox(double X, double Y, double Width, double Height);
public sealed record UiLayoutIssue(string Screen, string Language, string Type,
    string Element, string RelatedElement, UiBox Box, UiBox? RelatedBox,
    string Details, string Severity, string Path = "", string RelatedPath = "");
public sealed record UiLayoutResult(string Screen, string Language, string Url,
    int InspectedElements, bool Complete, string Reason, List<UiLayoutIssue> Issues,
    string? HighlightedScreenshot);

public static class UiLayoutAudit
{
    public static UiLayoutResult Capture(IWebDriver driver, string screen, string language,
        string outputDirectory, UiLayoutOptions? options = null)
    {
        options ??= new UiLayoutOptions();
        Directory.CreateDirectory(outputDirectory);
        var js = (IJavaScriptExecutor)driver;
        string raw = js.ExecuteScript(ScanScript, screen, language,
            JsonSerializer.Serialize(options))?.ToString() ?? throw new InvalidOperationException("Layout scanner returned no data");
        var result = JsonSerializer.Deserialize<UiLayoutResult>(raw,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid layout scanner result");
        string? screenshot = null;
        if (options.HighlightScreenshot && result.Issues.Count > 0)
        {
            string safe = string.Concat((screen + "-" + language).Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
            var path = System.IO.Path.Combine(outputDirectory, safe + "-layout-highlight.png");
            if (HighlightAndScreenshot(driver, result.Issues, path)) screenshot = path;
        }
        return result with { HighlightedScreenshot = screenshot };
    }

    /// <summary>
    /// Draws red boxes around the given findings (if any) on the current page and saves a screenshot.
    /// Returns false if the screenshot could not be taken; never throws for browser or file errors.
    /// </summary>
    public static bool HighlightAndScreenshot(IWebDriver driver, IReadOnlyList<UiLayoutIssue> issues, string path)
    {
        var js = (IJavaScriptExecutor)driver;
        try
        {
            if (issues.Count > 0) js.ExecuteScript(HighlightScript, JsonSerializer.Serialize(issues));
            ((ITakesScreenshot)driver).GetScreenshot().SaveAsFile(path);
            return true;
        }
        catch (Exception ex) when (ex is WebDriverException or IOException)
        {
            // The highlight image is a convenience; never lose the scan result over it.
            Console.WriteLine($"Layout highlight screenshot failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { js.ExecuteScript("document.getElementById('__layout_audit_overlay__')?.remove();"); }
            catch (WebDriverException) { }
        }
    }

    /// <summary>
    /// Target-language findings that do not also occur on the source-language page.
    /// Findings are keyed by type and DOM path (not by text, which differs per language),
    /// so a heuristic finding that already exists in English is treated as a baseline trait.
    /// </summary>
    public static List<UiLayoutIssue> NewInTarget(IEnumerable<UiLayoutIssue> source, IEnumerable<UiLayoutIssue> target)
    {
        static string Key(UiLayoutIssue i) => i.Type + "|" + i.Path + "|" + i.RelatedPath;
        var baseline = new HashSet<string>(source.Select(Key), StringComparer.Ordinal);
        return target.Where(i => string.IsNullOrEmpty(i.Path) || !baseline.Contains(Key(i))).ToList();
    }

    private const string ScanScript = """
        const screen = arguments[0], language = arguments[1], o = JSON.parse(arguments[2]);
        const issues = [], nodes = [];
        const round = n => Math.round(n * 10) / 10;
        const box = r => ({X:round(r.left),Y:round(r.top),Width:round(r.width),Height:round(r.height)});
        const name = e => {
          const id = e.id ? '#' + e.id : '';
          const cls = String(e.className || '').trim().split(/\s+/).slice(0,2).filter(Boolean).map(x=>'.'+x).join('');
          return e.tagName.toLowerCase() + id + cls + ' [' + (e.getAttribute('aria-label') || e.innerText || e.value || '').trim().slice(0,55) + ']';
        };
        const pathOf = el => {
          const parts = [];
          for (let node = el; node && node.nodeType === 1 && node !== document.documentElement; node = node.parentElement) {
            let index = 1;
            for (let sib = node.previousElementSibling; sib; sib = sib.previousElementSibling)
              if (sib.tagName === node.tagName) index++;
            parts.unshift(node.tagName.toLowerCase() + ':nth-of-type(' + index + ')');
          }
          return parts.join('>');
        };
        const add = (type,a,b,details,severity='REVIEW') => {
          if (issues.length >= o.MaxIssues) return;
          issues.push({Screen:screen,Language:language,Type:type,Element:name(a.e),
            RelatedElement:b?name(b.e):'',Box:box(a.r),RelatedBox:b?box(b.r):null,Details:details,Severity:severity,
            Path:pathOf(a.e),RelatedPath:b?pathOf(b.e):''});
        };
        const visible = e => {
          const s=getComputedStyle(e),r=e.getBoundingClientRect();
          return s.display!=='none' && s.visibility!=='hidden' && +s.opacity>0 && r.width>1 && r.height>1;
        };
        const text = e => !!(e.innerText || e.value || '').trim();
        const all = [...document.querySelectorAll(o.Selector)];
        let truncated = false;
        for(const e of all) {
          // closest() also checks ancestors: content inside a hidden menu or overlay is ignored too.
          if(e.closest(o.IgnoreSelector)) continue;
          if(!visible(e)) continue;
          if(nodes.length>=o.MaxElements) { truncated = true; break; }
          const r=e.getBoundingClientRect(),s=getComputedStyle(e);
          nodes.push({e,r,s,t:text(e)});
        }
        // Adjacent list item boxes are allowed to touch when their content is padded
        // internally. This exception is deliberately restricted to LI siblings.
        const intentionalListContact = (a,b,gap) => o.AllowTouchingListItems &&
          a.e.tagName === 'LI' && b.e.tagName === 'LI' &&
          a.e.parentElement === b.e.parentElement &&
          Math.abs(gap) <= (o.SpacingPrecisionPx ?? 0.15);
        const insufficientGap = gap => gap >= 0 &&
          gap + (o.SpacingPrecisionPx ?? 0.15) < o.MinimumGapPx;
        const overlap = (a,b) => ({w:Math.min(a.right,b.right)-Math.max(a.left,b.left),
          h:Math.min(a.bottom,b.bottom)-Math.max(a.top,b.top)});
        // Element rectangles can overlap while their glyphs do not (inline wrapping).
        // Inspect individual rendered text fragments before reporting TEXT_OVERLAP.
        const textRects = e => {
          const result=[];
          const walker=document.createTreeWalker(e,NodeFilter.SHOW_TEXT);
          let n;
          while((n=walker.nextNode())) {
            if(!n.textContent.trim()) continue;
            const range=document.createRange();
            range.selectNodeContents(n);
            for(const r of range.getClientRects())
              if(r.width>0 && r.height>0) result.push(r);
          }
          return result;
        };
        const textIntersection = (a,b) => {
          let maxW=0,maxH=0;
          for(const ar of textRects(a.e)) for(const br of textRects(b.e)) {
            const v=overlap(ar,br);
            if(v.w>o.OverlapTolerancePx && v.h>o.OverlapTolerancePx) {
              maxW=Math.max(maxW,v.w);maxH=Math.max(maxH,v.h);
            }
          }
          return {w:maxW,h:maxH};
        };
        for(const a of nodes) {
          const e=a.e,r=a.r,s=a.s;
          if(o.CheckClipping && a.t) {
            if((e.scrollWidth-e.clientWidth)>o.ClippingTolerancePx && ['hidden','clip'].includes(s.overflowX))
              add('TEXT_CLIPPING',a,null,'Text/content scroll width exceeds visible width by '+round(e.scrollWidth-e.clientWidth)+'px');
            if((e.scrollHeight-e.clientHeight)>o.ClippingTolerancePx && ['hidden','clip'].includes(s.overflowY))
              add('TEXT_CLIPPING',a,null,'Text/content scroll height exceeds visible height by '+round(e.scrollHeight-e.clientHeight)+'px');
            let p=e.parentElement;
            while(p && p!==document.body) {
              const ps=getComputedStyle(p);
              if(['hidden','clip'].includes(ps.overflowX) || ['hidden','clip'].includes(ps.overflowY)) {
                const pr=p.getBoundingClientRect();
                if((['hidden','clip'].includes(ps.overflowX) && (r.left<pr.left-o.ClippingTolerancePx || r.right>pr.right+o.ClippingTolerancePx)) ||
                   (['hidden','clip'].includes(ps.overflowY) && (r.top<pr.top-o.ClippingTolerancePx || r.bottom>pr.bottom+o.ClippingTolerancePx)))
                  add('CONTAINER_CLIPPING',a,{e:p,r:pr},'Element extends beyond clipping ancestor');
                break;
              }
              p=p.parentElement;
            }
          }
          if(o.CheckGrid && o.GridSizePx>0) {
            const delta=Math.abs(r.left/o.GridSizePx-Math.round(r.left/o.GridSizePx))*o.GridSizePx;
            if(delta>o.GridTolerancePx) add('GRID_ALIGNMENT',a,null,'Left edge '+round(r.left)+'px differs from '+o.GridSizePx+'px grid');
          }
          if(o.CheckSpacing && a.t && e.parentElement) {
            const pr=e.parentElement.getBoundingClientRect(),ps=getComputedStyle(e.parentElement);
            const pl=parseFloat(ps.paddingLeft)||0,pt=parseFloat(ps.paddingTop)||0;
            if((pr.width-r.width)>1 && r.left-pr.left < Math.min(pl,o.MinimumPaddingPx)-o.AlignmentTolerancePx)
              add('PADDING',a,{e:e.parentElement,r:pr},'Insufficient left inset relative to container padding');
            if((pr.height-r.height)>1 && r.top-pr.top < Math.min(pt,o.MinimumPaddingPx)-o.AlignmentTolerancePx)
              add('PADDING',a,{e:e.parentElement,r:pr},'Insufficient top inset relative to container padding');
          }
        }
        // Compare siblings only; nested elements naturally overlap their containers.
        const groups=new Map();
        for(const n of nodes) { const p=n.e.parentElement; if(!groups.has(p)) groups.set(p,[]); groups.get(p).push(n); }
        for(const siblings of groups.values()) {
          for(let i=0;i<siblings.length;i++) for(let j=i+1;j<siblings.length;j++) {
            const a=siblings[i],b=siblings[j];
            if(!a.t || !b.t) continue;
            const intersection=overlap(a.r,b.r);
            if(o.CheckOverlap && intersection.w>o.OverlapTolerancePx && intersection.h>o.OverlapTolerancePx) {
              const glyphs=textIntersection(a,b);
              if(glyphs.w>o.OverlapTolerancePx && glyphs.h>o.OverlapTolerancePx)
                add('TEXT_OVERLAP',a,b,'Rendered text fragments intersect '+round(glyphs.w)+' x '+round(glyphs.h)+'px');
            }
            if(o.CheckSpacing && intersection.w>0 && intersection.h<=0) {
              const gap=Math.max(a.r.top,b.r.top)-Math.min(a.r.bottom,b.r.bottom);
              if(insufficientGap(gap) && !intentionalListContact(a,b,gap)) add('VERTICAL_SPACING',a,b,'Gap '+round(gap)+'px; minimum '+o.MinimumGapPx+'px');
            }
            if(o.CheckSpacing && intersection.h>0 && intersection.w<=0) {
              const gap=Math.max(a.r.left,b.r.left)-Math.min(a.r.right,b.r.right);
              if(insufficientGap(gap) && !intentionalListContact(a,b,gap)) add('HORIZONTAL_SPACING',a,b,'Gap '+round(gap)+'px; minimum '+o.MinimumGapPx+'px');
            }
          }
          if(o.CheckAlignment && siblings.length>=3) {
            const aligned=siblings.filter(n=>n.t && n.r.width>3);
            if(aligned.length>=3) {
              for(const edge of ['left','right']) {
                const values=aligned.map(n=>n.r[edge]);
                const median=[...values].sort((a,b)=>a-b)[Math.floor(values.length/2)];
                const near=values.filter(v=>Math.abs(v-median)<=o.AlignmentTolerancePx).length;
                if(near>=Math.max(2,Math.ceil(values.length*.65)))
                  aligned.forEach(n=>{if(Math.abs(n.r[edge]-median)>o.AlignmentTolerancePx)
                    add('ALIGNMENT',n,null,edge+' edge '+round(n.r[edge])+'px vs sibling median '+round(median)+'px');});
              }
            }
          }
        }
        return JSON.stringify({Screen:screen,Language:language,Url:location.href,
          InspectedElements:nodes.length,Complete:!truncated && issues.length<o.MaxIssues,
          Reason:truncated?'Element scan limit reached':issues.length>=o.MaxIssues?'Issue limit reached':'Scan completed',
          Issues:issues,HighlightedScreenshot:null});
        """;

    private const string HighlightScript = """
        const issues=JSON.parse(arguments[0]);
        document.getElementById('__layout_audit_overlay__')?.remove();
        const root=document.createElement('div');root.id='__layout_audit_overlay__';
        root.style.cssText='position:fixed;inset:0;pointer-events:none;z-index:2147483647;overflow:hidden';
        for(const issue of issues) {
          for(const b of [issue.Box,issue.RelatedBox]) {
            if(!b) continue;
            const d=document.createElement('div');
            d.style.cssText=`position:absolute;left:${b.X}px;top:${b.Y}px;width:${b.Width}px;height:${b.Height}px;border:2px solid #f00;box-sizing:border-box;background:rgba(255,0,0,.08)`;
            root.appendChild(d);
          }
        }
        document.body.appendChild(root);
        """;
}
