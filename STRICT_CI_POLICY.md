# CI failure policy

`LocalizationPilotTests` runs once per target language in `languages.json` (German and Italian; see `MULTILINGUAL.md`). For each language it captures the English and target pages **once** (in `[OneTimeSetUp]`), then reports each validation area as its own test. A failure in one area (for example Hyperlinks) shows only that test as failed; the other areas still show as passed. Each test carries its own evidence in Allure, plus the overall summary.

| Order | Test | Checks |
|---|---|---|
| 1 | `Page_Content_And_Overflow` | German strings extracted, horizontal overflow |
| 2 | `Navigation_Menu` | Navigation capture complete, structure/interaction |
| 3 | `Footer` | Footer structure |
| 4 | `Cross_Language_Layout` | Cross-language layout |
| 5 | `UI_Layout` | UI layout scan complete, findings new in DEU |
| 6 | `Text_Clipping` | Clipping new in German |
| 7 | `Hyperlinks` | Confirmed hyperlink failures |
| 8 | `Translation_Review` | Approved translations (`TestData/<culture>.json`) missing or incorrect; machine-translation comparison is review only |
| 9 | `Header_Tabs_And_Menus` | Every header tab/dropdown (e.g. Quick References / Schnellreferenzen) opens and closes; same items in both languages, German labels present, same targets; every menu page loads in both languages |
| 10 | `Pages_Availability` | Every topic page from the navigation tree and every menu page loads in ENU and DEU; German page not redirected to English; every page could be checked |
| 11 | `Pages_Cross_Language_Layout` | `LayoutAudit` FAILs on any page |
| 12 | `Pages_UI_Layout` | UI scan complete on every page; no UI findings new in German |
| 13 | `Pages_Clipping_And_Overflow` | No clipping new in German, no horizontal overflow, on any page |
| 14 | `Pages_Hyperlinks` | Every link on every page: wrong-locale links, help-server 404s and browser-confirmed broken links fail |
| 15 | `Pages_Translation_Review` | Strings identical to English on target pages; report only, never fails |
| 16 | `Images` | Homepage image loads in English but not in the target language; English alt text with no target alt text |
| 17 | `Pages_Images` | The same for every crawled page (each broken image URL reported once, with its pages) |
| 18 | `Fonts_And_Encoding` | Homepage: missing glyphs (tofu), U+FFFD, mojibake or `???` new in the target, charset not UTF-8, `html lang` not matching the culture. **Fails only for languages with `CheckGlyphs: true` (CHS)**; report only for DEU/ITA |
| 19 | `Pages_Fonts_And_Encoding` | The same for every crawled page (CHS fails, DEU/ITA report only) |

In the rows below, "German"/"DEU" stands for whichever target language is being tested.

`Navigation_Menu` also checks the topic link behind **every** navigation node in both languages (HTTP): a German node linking to `/ENU/`, or a German topic that fails while the English one works, fails.

### English-only help books

`localization-scope.json` lists help books Autodesk publishes in English only (by default the three AutoLISP books: `AutoCAD-AutoLISP`, `AutoCAD-AutoLISP-Reference`, `AutoCAD-AutoLISP-Tutorials`). For these:

- A German navigation node that opens the English topic is `ENGLISH_ONLY_BY_DESIGN` (PASS), not `LINK_WRONG_LOCALE`.
- Their pages are opened once and checked for loading and broken links, but not compared across languages.
- Broken English-only pages and links are listed as review items; they do not fail the localization test.

Add or remove books in that file. Anything not listed is expected to be localized, so a German node pointing to `/ENU/` there still fails.

English pages that do not load while the German page does (`SOURCE_PAGE_MISSING`) are listed under "English pages that do not load" in `Pages_Availability`; they are review items, not failures.

### Clipping vs. shortened by design

Text cut off with no visible "…" fails `Pages_Clipping_And_Overflow`. Text the page shortens on purpose (CSS `line-clamp` or `text-overflow: ellipsis`, shown with "…", as on the What's New / Foundations cards) is listed as a review item, because English is shortened the same way; check that the German wording still reads well.

### Page coverage settings

| Variable | Default | Meaning |
|---|---|---|
| `TOPIC_PAGE_LIMIT` | `all` | `all`/`0` = every topic page in the tree (~2,900 per language, takes hours). A number = that many pages spread evenly across the tree, for quick runs. |
| `PAGE_WORKERS` | `4` | Parallel browsers for the page crawl. |
| `PAGE_WORKERS_HEADLESS` | `true` | Set `false` to watch the crawl browsers. |

Outputs: `page-results.csv` (one row per page), `page-problems.json` (details), `page-link-results.csv` (every link on every page), `navigation-link-results.csv`, `menu-results.csv`, and highlighted German screenshots for up to 50 pages with layout problems in `page-screenshots/`.

Topic pages are opened as the help system's topic files (`/cloudhelp/2027/<locale>/.../*.htm`), the same URLs the navigation tree uses. Menu pages are opened in the full help viewer.

If the browser capture itself fails (site down, language switch failed), every section test fails with the capture error, and the failure screenshot and HTML are attached.

`summary.txt` and `ci-failure-policy.json` list PASS/FAIL per section. Artifacts go to `LocalizationArtifacts/<yyyyMMdd-HHmmss>/`, so earlier runs are kept.

The rules for each check:

## Fails CI

| Check | Fails when |
|---|---|
| German strings extracted | No German text was captured |
| German horizontal overflow | German document is wider than its viewport (scrollbar excluded) |
| Text clipping new in German | An element is clipped on the German page but not at the same DOM path on the English page |
| UI layout scan complete | Either scan hit `MaxElements`/`MaxIssues` |
| Navigation capture complete | Either navigation traversal did not finish |
| Navigation structure/interaction | Any `NavigationAudit` FAIL (missing menu, hierarchy, expand/collapse, empty label, link only in one locale) |
| Footer structure | Missing footer, missing copyright, an English footer link with no German counterpart, missing/invalid URL |
| Cross-language layout | Any `LayoutAudit` FAIL (alignment, font, parent-relative position, clipping introduced by German, viewport width differing by more than the scrollbar tolerance) |
| UI layout (new in DEU vs ENU) | A `UiLayoutAudit` finding on the German page whose type and DOM path do not also occur on the English page |
| Confirmed hyperlink failures | A German link still points at the English locale (`LOCALIZATION_WRONG_LOCALE`), or a browser re-check confirms a broken link |

Set `STRICT_UI_LAYOUT=true` to restore the old behaviour of failing on **every** ENU and DEU UI layout finding. Findings already on the English page are a property of the site rather than of the localization, so by default they are reported but do not fail.

## Hyperlinks

1. HTTP check of every link (401/403/429 and timeouts are `SKIP`).
2. `LOCALIZATION_WRONG_LOCALE` fails directly. Both pages load, so a browser check cannot clear it.
3. `COMMON_LINK_ISSUE`, `LOCALIZATION_BROKEN_LINK` and `SOURCE_LINK_ISSUE` are re-checked in a browser (max 30 unique URLs per run; anything past the budget is SKIP and counted in `summary.txt`). The browser reads the real HTTP status of the page it landed on and treats `net::ERR_*` navigation errors as failures. English OK + German broken, or both broken, fails CI.
4. An English link with no reliable German match is `LOCALIZATION_MISSING_LINK_REVIEW` (`SKIP`). Matching by DOM path and URL is heuristic, so this is a review item (see `INTEGRATION.md`).

## Known limitation

Baseline matching uses positional DOM paths. If the German page inserts an element, later siblings get new paths, and English-baseline findings after it can be reported as new in German (a false failure, never a false pass). Check `ui-layout-new-in-german.json` and `clipping-new-in-german.json` when this gate fails.

## Never fails CI

- Translation statuses. `TranslationAudit` produces review statuses only, because a machine-translation reference cannot prove a translation is wrong. They are summarised in `summary.txt`.
- Layout `REVIEW` items (vertical shift, extra wrapping, element mapping), UI findings already on the English page (unless strict), `TARGET_ONLY_LINK` and footer `TARGET_ONLY_LINK`, and the pixel diff.

## Translation buckets and CJK review items

- `translation-summary.json` groups approved strings into **Matched** (`APPROVED_MATCH`), **Incorrect** (`INCORRECT_TRANSLATION`) and **Missing** (`MISSING_TRANSLATION`, plus `APPROVED_NOT_FOUND_REVIEW`). Missing/Incorrect fail `Translation_Review` only when `ApprovedTranslationsReviewed` is `true`.
- With `ExpectedScript` set, a string with no character in that script counts as untranslated (review for non-approved strings and link texts; `Pages_Translation_Review` lists pages without it).
- `TEXT_MUCH_SHORTER` (only when `Layout.ShrinkRatioForReview` is set): inline text far narrower than English. Review only, never fails.

### Azure translation access

Machine translation is optional unless REQUIRE_AZURE_TRANSLATION=true. In required mode, missing credentials, authentication errors, exhausted retries or incomplete homepage translation coverage fail the Translation_Review section. The manual CI workflow runs a separate live preflight before the browser. Approved linguist-reference checks remain unchanged. HTTP 401/403 hyperlink results are ACCESS_RESTRICTED_REVIEW; 429 results are RATE_LIMIT_REVIEW. These are not automatically retried through a browser or counted as confirmed localization defects.
