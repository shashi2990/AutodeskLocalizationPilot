using System.Text.Json;
using OpenQA.Selenium;

namespace AutodeskLocalizationPilot.Utilities;

public static class PageAudit
{
    public static JsonElement Capture(IWebDriver driver)
    {
        const string js = """
        const path = e => {const a=[]; for(let x=e;x&&x!==document.body;x=x.parentElement){let n=1;for(let y=x.previousElementSibling;y;y=y.previousElementSibling)if(y.tagName===x.tagName)n++;a.unshift(x.tagName.toLowerCase()+':nth-of-type('+n+')');}return 'body>'+a.join('>');};
        const visible = e => {if(!e.isConnected)return false;for(let p=e;p&&p.nodeType===1;p=p.parentElement){const s=getComputedStyle(p);if(s.display==='none'||s.visibility==='hidden'||s.visibility==='collapse'||Number(s.opacity)===0)return false;}const r=e.getBoundingClientRect();return r.width>0&&r.height>0;};
        const ignored = e => !!e.closest('script,style,noscript,svg,template,[aria-hidden="true"]');
        const clean = t => (t||'').replace(/\s+/g,' ').trim();
        const nodes=[], clipped=[], landmarks=[];
        const treeSelector='li.node-tree-item[role="treeitem"][data-id]';
        const seenKeys=new Set();
        const push=(e,text,extra={})=>{const t=clean(text);if(!t)return;const r=e.getBoundingClientRect();const record={path:path(e),tag:e.tagName.toLowerCase(),text:t,x:r.x,y:r.y,w:r.width,h:r.height,...extra};const k=(extra.key||'')+'|'+record.path+'|'+t;if(seenKeys.has(k))return;seenKeys.add(k);nodes.push(record);};
        // Tree labels are meaningful even when a parent branch is collapsed.
        // Use the immediate anchor, not the LI innerText (which includes descendants).
        for(const li of document.querySelectorAll(treeSelector)){
          if(ignored(li))continue;
          const anchor=li.querySelector(':scope > a');
          if(!anchor)continue;
          const id=li.getAttribute('data-id')||'';
          if(!id)continue;
          const href=anchor.getAttribute('data-url')||anchor.getAttribute('href')||'';
          const text=clean(anchor.textContent)||clean(anchor.getAttribute('aria-label'))||clean(anchor.getAttribute('title'));
          push(anchor,text,{key:'nav:'+id,kind:'navigation',navigationId:id,href});
        }
        for(const e of document.querySelectorAll('body *')){
          if(ignored(e)||!visible(e))continue;
          // Avoid a second copy of navigation labels with a different identity.
          if(e.closest(treeSelector))continue;
          const r=e.getBoundingClientRect(),s=getComputedStyle(e);
          for(const n of e.childNodes){if(n.nodeType!==3)continue;const t=clean(n.textContent);if(t)push(e,t,{kind:'content',href:e.closest('a[href]')?.getAttribute('href')||''});}
          if(((s.overflowX==='hidden'||s.textOverflow==='ellipsis')&&e.scrollWidth>e.clientWidth+2)||
             (s.overflowY==='hidden'&&e.scrollHeight>e.clientHeight+2))
            // line-clamp / text-overflow:ellipsis shorten text on purpose and show "…"
            clipped.push({path:path(e),text:clean(e.innerText).slice(0,120),
              byDesign:s.textOverflow==='ellipsis'||(!!s.webkitLineClamp&&s.webkitLineClamp!=='none')});
          if(e.matches('header,nav,main,footer,h1,h2,button'))landmarks.push({path:path(e),tag:e.tagName.toLowerCase(),x:r.x,y:r.y,w:r.width,h:r.height});
        }
        return JSON.stringify({url:location.href,title:document.title,lang:document.documentElement.lang,
          bodyText:nodes.map(x=>x.text).join('\n'),viewport:innerWidth,clientWidth:document.documentElement.clientWidth,documentWidth:document.documentElement.scrollWidth,
          strings:nodes,clipped,landmarks,frameCount:document.querySelectorAll('iframe').length,
          navigationCount:nodes.filter(x=>x.kind==='navigation').length});
        """;
        var raw = ((IJavaScriptExecutor)driver).ExecuteScript(js)?.ToString();
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("Page text extraction returned no JSON.");
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Paths clipped on the target page but not on the source page. Clipping that exists in
    /// both languages (collapsed panels, carousels) is a page-design trait, not a localization defect.
    /// </summary>
    public static List<string> NewlyClipped(JsonElement source, JsonElement target)
    {
        static IEnumerable<string> Paths(JsonElement page) =>
            page.TryGetProperty("clipped", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(x => x.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "")
                : Enumerable.Empty<string>();
        var baseline = new HashSet<string>(Paths(source), StringComparer.Ordinal);
        return Paths(target).Where(p => !baseline.Contains(p)).Distinct().ToList();
    }

    /// <summary>Clipped paths on a page that are shortened on purpose (line-clamp or text-overflow: ellipsis).</summary>
    public static HashSet<string> TruncatedByDesign(JsonElement page)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (page.TryGetProperty("clipped", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var item in list.EnumerateArray())
                if (item.TryGetProperty("byDesign", out var d) && d.ValueKind == JsonValueKind.True &&
                    item.TryGetProperty("path", out var p))
                    set.Add(p.GetString() ?? "");
        return set;
    }

    /// <summary>True when the page is wider than its layout viewport (scrollbar excluded).</summary>
    public static bool HasHorizontalOverflow(JsonElement page, int tolerancePx = 2)
    {
        var documentWidth = page.GetProperty("documentWidth").GetDouble();
        var width = page.TryGetProperty("clientWidth", out var client) && client.ValueKind == JsonValueKind.Number
            ? client.GetDouble()
            : page.GetProperty("viewport").GetDouble();
        return documentWidth > width + tolerancePx;
    }

    public static void Save(JsonElement data, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
}
