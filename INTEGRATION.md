# Hyperlink validation integration

Add `Utilities/HyperlinkAudit.cs` to the existing C# project. It does not require an additional NuGet package.

1. After `var en = WaitForContent();` insert:

```csharp
var englishLinks = HyperlinkAudit.Capture(driver, "ENU");
```

2. After `var de = WaitForContent();` insert:

```csharp
var germanLinks = HyperlinkAudit.Capture(driver, "DEU");
```

3. After both language captures, before the final `Assert.Multiple` block, insert:

```csharp
var linkChecks = await HyperlinkAudit.CheckUrlsAsync(englishLinks.Concat(germanLinks));
var hyperlinkResults = HyperlinkAudit.Compare(englishLinks, germanLinks, linkChecks, "DEU");
var hyperlinkJson = Path.Combine(output, "hyperlink-results.json");
var hyperlinkCsv = Path.Combine(output, "hyperlink-results.csv");
HyperlinkAudit.SaveJson(hyperlinkJson, hyperlinkResults);
HyperlinkAudit.WriteCsv(hyperlinkCsv, hyperlinkResults);
AttachFile("Hyperlink Validation JSON", "application/json", hyperlinkJson);
AttachFile("Hyperlink Validation CSV", "text/csv", hyperlinkCsv);
AttachText("Hyperlink Validation Summary", string.Join("\n",
    hyperlinkResults.GroupBy(x => x.Status).Select(g => $"{g.Key}: {g.Count()}")));
```

4. For a separate, opt-in hard-fail policy, add this AFTER reports have been attached:

```csharp
var confirmedLocalizationLinkFailures = hyperlinkResults.Count(x =>
    x.Status == "FAIL" && x.Category == "LOCALIZATION_BROKEN_LINK");
Assert.That(confirmedLocalizationLinkFailures, Is.Zero,
    "Target-language hyperlinks failed while English equivalents worked.");
```

This strict assertion is optional. Avoid enabling it until path matching and locale-specific routing have been verified on real page data.

> Note: the integrated `GermanPilotTests.cs` already applies its own policy (see `STRICT_CI_POLICY.md`). Unmatched links are now `LOCALIZATION_MISSING_LINK_REVIEW` (status `SKIP`), not failures.

## Limitations

- Capture inspects anchors present in the current DOM. Lazy-loaded or hidden links, iframes and links injected on click need separate navigation/scroll handling.
- HTTP status checks do not validate JavaScript-only click behavior or authentication-required links. 401, 403 and 429 are SKIP, not definite broken links.
- HTTP checks follow redirects; unexpected but successful redirects need approved mapping or browser verification.
- Link mapping uses DOM path and URL heuristics. A matched DOM path alone is not proof of semantic equivalence; manually review uncertain results.
- This version does not capture a screenshot per failed link. Existing English and German screenshots remain available. For per-link screenshots, add a Selenium click/navigation step with safe browser state handling.
- For many locales, call `Capture` after switching each language, and call `Compare` with the appropriate locale codes. The current `GermanPilotTests.cs` is German-only.
