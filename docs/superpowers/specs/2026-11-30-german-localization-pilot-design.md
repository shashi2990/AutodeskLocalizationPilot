# German Localization Pilot for AutoCAD 2027 Help — Design

**Status:** Built and running against the live site (as of 2026-11-30). This document records what was built and why, and the work still open.
**Owner:** Shashikant More
**Code:** `AutodeskLocalizationPilot` (C#, .NET 10, NUnit 4, Selenium 4, Allure)

## 1. Intent

Autodesk ships the AutoCAD 2027 help in many languages. Checking each localized version by hand is slow. It is also easy to miss broken links, untranslated pages and German text that no longer fits the layout.

This pilot checks the **German** help against the **English** help automatically. It covers the whole site: the homepage, header menus, every navigation node and every topic page. It reports each area as its own pass/fail result, so a reviewer sees exactly where the German version is broken.

German is the pilot language. The goal is a design that extends to other languages without being rewritten.

## 2. Goals

- Every link, tab/menu and page reachable from the help homepage is checked in English and German.
- Each validation area appears as its own test result in `dotnet test` and Allure. A failure in one area does not hide the others.
- A failure always points at the evidence: page, element, URL and HTTP status, with highlighted screenshots where it helps.
- Only problems caused by localization fail the run. Problems the English site has as well are reported, but do not fail a localization test.
- The run is repeatable from the command line and from CI.

## 3. Non-goals

- Judging translation quality. A machine-translation reference (Azure Translator) can show where German differs or is missing. It cannot prove German is wrong, so translation results are review-only.
- Testing the AutoCAD product itself. Only the help website is in scope.
- Other products and years. Only `ACD/2027` is covered for now.
- iframes, shadow DOM, CSS pseudo-elements and text inside images (OCR).

## 4. Anti-goals (what would make this a failure even if it "works")

- **A permanently red build.** If everything always fails, nobody reads the results. Earlier versions failed on every heuristic finding, including English-site issues; that was fixed.
- **Recording English content as German.** The language switch must be confirmed before anything is captured.
- **Counting one defect many times.** Example: a broken footer link reported once per page, or one clipped card reported by three detectors.
- **Silent passes.** For example, a "Page Not Found" page treated as loaded because it returned HTTP 200.

## 5. Constraints

- The live site is a single-page help viewer. URLs can change before the content does, menus are lazy-loaded, and `toc_N` node IDs are regenerated on each load.
- A full crawl covers about 2,900 topic pages per language. It takes hours, so it needs parallel browsers and a sampling mode for quick runs.
- Selenium's default command timeout is 60 s; the navigation traversal needs up to about 3 minutes.
- Some help books are published in English only by design (the AutoLISP books).
- Windows, Chrome and .NET 10 locally. The Azure Translator key comes only from environment variables and is never committed.

## 6. Approaches considered

| Approach | Trade-off | Decision |
|---|---|---|
| **A. One big test** with one pass/fail | Simple, but one failure (e.g. a single broken link) hides everything else | Rejected. This was the original pilot |
| **B. Separate test per area, one shared capture** (`[OneTimeSetUp]` captures once, 15 section tests assert) | Per-area results, no extra browser time; the sections depend on one capture | **Chosen** |
| C. Separate test per page (`TestCaseSource`) | Most granular, but ~3,000 tests, and the page list would have to exist before discovery | Rejected for now |

| Page-opening approach | Trade-off | Decision |
|---|---|---|
| Click through the navigation tree like a user | Most realistic, but very slow per page, and fragile because tree IDs change | Rejected |
| **Open each topic's own URL** (`/cloudhelp/2027/<locale>/…/*.htm`, the URL the tree uses), which redirects into the viewer | Fast, parallelisable, the same path as shared links | **Chosen** |

| Layout gate | Trade-off | Decision |
|---|---|---|
| Fail on every heuristic finding (ENU + DEU) | Always red; English-site issues fail a German test | Rejected (still available as `STRICT_UI_LAYOUT=true`) |
| **Fail only on findings new in German** compared with the English page, matched by DOM path | Signal stays meaningful; positional paths can produce false failures if German adds an element | **Chosen** |

## 7. Design

### 7.1 Flow

1. Start Chrome (command timeout 5 min). Open the English homepage and wait for the navigation tree.
2. Capture the English page: text, layout, UI layout, navigation tree (every node expanded and collapsed), footer, links, header menus and screenshot.
3. Switch to German through the real language picker. Confirm the switch with any one of: `html lang="de"`, the old English element being replaced, or the navigation labels changing. A URL change alone is not accepted.
4. Capture the same data for German.
5. Compare the two languages area by area (see 7.2).
6. HTTP-check every navigation topic link in both languages (about 5,800 URLs, 12 at a time).
7. Crawl the pages: every menu page plus every topic page (or a sample, `TOPIC_PAGE_LIMIT`), with `PAGE_WORKERS` parallel headless browsers. Each page is opened in English, then in German, and compared.
8. HTTP-check every link found on the crawled pages, once per unique URL (`#fragment` ignored). Failures are re-checked in a browser (budget of 30), except help-server 404s, which are definitive.
9. Each section test then asserts its own checks and attaches its own evidence.

### 7.2 Test sections

| # | Test | Fails when |
|---|---|---|
| 1 | `Page_Content_And_Overflow` | No German text captured; German page wider than the viewport |
| 2 | `Navigation_Menu` | Tree capture incomplete; node missing, wrong parent, expand/collapse broken or label empty; a German node links to `/ENU/` (outside English-only books); a German topic fails while the English one works |
| 3 | `Footer` | Footer missing; an English footer link has no German counterpart (matched by URL, then title, then position) |
| 4 | `Cross_Language_Layout` | Alignment, font or parent-relative position differs |
| 5 | `UI_Layout` | Scan incomplete; overlap, spacing, padding or alignment finding new in German |
| 6 | `Text_Clipping` | Clipping on the German homepage that English does not have |
| 7 | `Hyperlinks` | Homepage link in German points to English, or is broken (confirmed in a browser) |
| 8 | `Translation_Review` | Never fails (review report) |
| 9 | `Header_Tabs_And_Menus` | A menu does not open/close; items, labels or targets differ; a menu page does not load |
| 10 | `Pages_Availability` | A page could not be checked; German page broken while English loads; broken in both; German redirected to English |
| 11 | `Pages_Cross_Language_Layout` | Layout failure on any page (clipping excluded, see 13) |
| 12 | `Pages_UI_Layout` | UI scan incomplete; UI finding new in German on any page (clipping excluded) |
| 13 | `Pages_Clipping_And_Overflow` | Text cut off with no "…" that English does not have; horizontal overflow |
| 14 | `Pages_Hyperlinks` | Wrong-locale link; help-server 404; browser-confirmed broken link (each URL reported once, with the pages it appears on) |
| 15 | `Pages_Translation_Review` | Never fails (strings identical to English) |

### 7.3 Rules decided during the pilot

- **Baseline is English.** Clipping and UI findings fail only if they are new in German. English-site defects are listed as review items.
- **English-only books.** `localization-scope.json` lists `AutoCAD-AutoLISP`, `AutoCAD-AutoLISP-Reference` and `AutoCAD-AutoLISP-Tutorials`. In these books a German node opening the English topic passes ("English only by design"). Their pages are opened once and not compared across languages. This was decided because all 1,233 German nodes in these three books point to English and no node elsewhere does. *To be confirmed with the localization lead.*
- **Shortened by design is not clipping.** Text shortened with CSS `line-clamp` or `text-overflow: ellipsis` ends in "…" and is a review item, because English is shortened the same way (10 of 16 English cards and 11 of 16 German on What's New). Text cut off with no "…" fails.
- **Each defect once.** One clipped element is reported once, in the clipping section. One broken URL is reported once, with the list of pages it appears on.
- **"Page Not Found" counts as broken** even with HTTP 200 (detected from the page title).
- **Translation never fails CI.**

### 7.4 Components

| File | Responsibility |
|---|---|
| `Tests/GermanPilotTests.cs` | Shared capture (`[OneTimeSetUp]`), 15 section tests, per-section Allure attachments, summary |
| `Pages/HelpPage.cs` | Open English, switch to German through the UI, confirm the switch |
| `Utilities/NavigationAudit.cs` | In-browser traversal of every tree node; structure compare; topic link compare |
| `Utilities/HomepageMenuAudit.cs` | Open/read/close header menus; compare items |
| `Utilities/PagePairAudit.cs` | Page targets and sampling; capture one page; compare ENU/DEU; parallel crawl |
| `Utilities/PageAudit.cs`, `LayoutAudit.cs`, `UiLayoutAudit.cs` | Text and clipping capture; cross-language layout; UI geometry heuristics with English baseline |
| `Utilities/HyperlinkAudit.cs`, `BrowserLinkVerifier.cs` | Link capture, HTTP checks, classification, browser re-check |
| `Utilities/FooterAudit.cs` | Footer capture and URL-based matching |
| `Utilities/TranslationAudit.cs`, `TranslationService.cs` | String matching; optional Azure reference |
| `Utilities/LocalizationScope.cs` + `localization-scope.json` | English-only books |
| `Tests/*UnitTests.cs` | 49 browser-free unit tests for all comparison and policy logic (`TestCategory!=Live`) |

### 7.5 Configuration

| Variable | Default | Meaning |
|---|---|---|
| `TOPIC_PAGE_LIMIT` | `all` | Number of topic pages, spread across the tree; `all`/`0` = every page |
| `PAGE_WORKERS` | `4` | Parallel crawl browsers |
| `PAGE_WORKERS_HEADLESS` | `true` | `false` to watch the crawl |
| `HEADLESS` | `false` | Main browser headless |
| `STRICT_UI_LAYOUT` | `false` | Fail on every UI finding, English included |
| `AZURE_TRANSLATOR_KEY` / `_REGION` | unset | Optional machine-translation reference for the homepage |

### 7.6 Outputs

`LocalizationArtifacts/<yyyyMMdd-HHmmss>/`: `summary.txt`, `ci-failure-policy.json`, `page-results.csv`, `page-problems.json`, `page-link-results.csv`, `navigation-link-results.csv`, `menu-results.csv`, per-area JSON/CSV, `page-screenshots/` (up to 50 highlighted German pages). Allure results go to `allure-results/`.

## 8. Current findings on the live site (2026-11-26 runs)

| Defect | Type | Section |
|---|---|---|
| German footer "Rechtliche Hinweise und Marken" → `…/terms-of-use-german` returns 404 (English link works); on every German page | Localization defect | 7, 14 |
| Release Notes "Installation" page returns 404 in English and German | Common defect | 7 |
| "About Section Objects" and "To Locate Data Link Files" show "Page Not Found" in both languages | Common defect | 10 |
| About 48 English topics (Core, Customization, DXF) show "Page Not Found" when opened by link (`?guid=`), though the topic file exists; German opens | English-site defect (review) | 10 |
| AutoLISP topics opened by link show "Page Not Found" in the Developer Help viewer | English-site defect (review) | 10 |
| 11 German card texts shortened with "…" where English fits | Review (by design) | 13 |

## 9. Known limitations

- DOM paths are positional (`nth-of-type`). If German inserts an element, later siblings shift, and English-baseline findings can show up as new in German. This gives false failures, never false passes.
- Footer matching assumes German links differ from English only by a locale path segment on the same host.
- Content under an `aria-hidden` wrapper (for example while a consent dialog is open) is skipped by the UI scan.
- It has not been verified whether topics that fail by link also fail when clicked in the tree.
- Allure never clears `allure-results/`, so old runs pile up in the report unless the folder is deleted.

## 10. Left to the builder / open items

- Known-issues list so tracked defects stop failing CI until fixed (not yet decided).
- Confirm the English-only book list with the localization lead.
- First full run (`TOPIC_PAGE_LIMIT=all`): measure runtime and decide whether it runs nightly.
- Clear `allure-results/` automatically before each run.
- Extend to more languages (parameterise `DEU`).
- Optional: create Jira bugs from confirmed failures.
