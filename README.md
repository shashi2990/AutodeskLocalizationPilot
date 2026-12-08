# Autodesk AutoCAD 2027 localization automation (German, Italian, …)

Multilingual setup, commands and how to add a language: see `MULTILINGUAL.md`.

## Requirements
- Windows, Chrome, .NET 10 SDK
- Network access to Autodesk Help
- Optional Azure AI Translator subscription, key and region for full-page machine translation
- Allure CLI for HTML report viewing

## Coverage (every configured language: DEU, ITA, CHS)

- Homepage: text, layout, UI layout, clipping, overflow, translation, footer, every visible link.
- Header tabs/menus (Quick References / Schnellreferenzen): open/close, items, targets, and every menu page.
- Navigation tree: every node (structure, expand/collapse, labels) and the topic link behind every node.
- Every topic page in the navigation tree and every menu page: loads, layout, UI layout, clipping, overflow, every link, strings left in English.

Each area is reported as its own test (see `STRICT_CI_POLICY.md`). A full run covers ~2,900 topic pages per language and takes hours; use `TOPIC_PAGE_LIMIT` for quick runs.

## How it works
1. Open ENU using Selenium, wait until visible text nodes appear, capture screenshot and JSON DOM audit.
2. Extract every visible leaf text node on the main document and deduplicate it for translation.
3. Send all extracted strings in bounded batches to Azure Translator (English → German), if credentials are configured.
4. Click the actual website language selector and wait for the target-language URL (DEU, ITA, …).
5. Capture German strings, screenshot, clipping and overflow metrics.
6. Compare each English string against its machine-translated German candidate. Exact same-path, exact elsewhere, English remains, and missing/different are reported separately. Exact matching is not a semantic translation verdict.
7. Save CSV, JSON, screenshots, raw visual diff, and Allure attachments.

## Setup (PowerShell)
```powershell
dotnet restore
dotnet build
# Configure your own Azure Translator resource. Never commit secrets to source control.
$env:AZURE_TRANSLATOR_KEY = 'YOUR_AZURE_TRANSLATOR_KEY'
$env:AZURE_TRANSLATOR_REGION = 'YOUR_AZURE_RESOURCE_REGION'
dotnet test --logger 'console;verbosity=detailed'
# Unit tests only (no browser):
dotnet test --filter "TestCategory!=Live"
# Quick run: check 25 topic pages (spread across the tree) instead of all ~2,900:
$env:TOPIC_PAGE_LIMIT = '25'
# Fail on every UI layout finding, including ones already on the English page:
$env:STRICT_UI_LAYOUT = 'true'
```

Without Azure credentials, **all English strings are still extracted and audited**, but translation statuses are `NO_REFERENCE_REVIEW` / `SAME_TEXT_REVIEW`. No false translation pass is reported.

## Reports
Test output is under `bin/Debug/net10.0/LocalizationArtifacts` (or NUnit's reported work directory).
Allure results are written to `allure-results` relative to the test process working directory. Find them if necessary:
```powershell
Get-ChildItem -Recurse -Directory -Filter allure-results
```
From the directory containing `allure-results`:
```powershell
allure generate allure-results --clean -o allure-report
allure open allure-report
```

## Interpretation

Translation statuses (`translation-results.csv`). None of them fail CI; they are review signals.

- `PASS_EXACT`: the German text at the matched element equals the machine-translated reference (exact-text match, not a quality guarantee).
- `UNTRANSLATED_REVIEW`: German page shows the English source text; may be a brand, command or legitimate untranslated term.
- `DIFFERENT_WORDING_REVIEW`: German text differs from the machine reference; may be a valid alternative translation or a defect.
- `SAME_TEXT_REVIEW`: no reference available, and German equals English.
- `NO_REFERENCE_REVIEW`: no reference available (translator not configured or batch failed); no accuracy claim.
- `EXTRACTION_MISSING_REVIEW`: no reliable German element matched the English one; see the `Diagnostic` column.
- `TEXT_EMPTY_REVIEW`: matched German element has no text.
- `UNMATCHED_GERMAN_REVIEW`: German string with no English counterpart.

`MatchMethod` says how the pair was found: `NAVIGATION_ID`, `NORMALIZED_HREF` (same help topic `guid`, locale ignored), `DOM_PATH`, `REFERENCE_TEXT` or `SAME_TEXT`.

See `STRICT_CI_POLICY.md` for exactly what fails the build.

## Limitations and next steps
- Main-document DOM text only. Iframes, shadow roots, CSS pseudo-elements, canvas text, and image text require separate extractors/OCR.
- Machine translation is not an approved localization oracle; add glossary, placeholder validation, and native-speaker review before hard-failing semantic accuracy.
- Dynamic page sections and changed DOM structures can create false matches or missing strings. Add stable semantic identifiers and section mapping for production.
- Clipping is heuristic; false positives may occur with intentional ellipsis. Raw pixel differences are diagnostic only.
- Language selector may need recalibration against Autodesk's live DOM. Do not bypass the UI click in this test.
- See `FIXES_2026-11-23.md` for what was verified and how. The live Selenium test has not been run against the Autodesk site as part of those fixes.

# UI layout audit for Autodesk localization pilot

Copy `Utilities/UiLayoutAudit.cs` into the project's `Utilities` folder and replace `Tests/GermanPilotTests.cs` with the included integrated version. Copy `ui-layout-config.json` to the project root and add this to the `.csproj`:

```xml
<ItemGroup>
  <None Update="ui-layout-config.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Run `dotnet test -f net10.0`. Outputs are in `LocalizationArtifacts`: `english-ui-layout-issues.json`, `german-ui-layout-issues.json`, `ui-layout-issues.json`, `ui-layout-issues.csv`, and highlighted PNGs. Allure attachments are included.

## Scope and limitations

- Coordinates are viewport-relative CSS pixels. Screenshot annotations highlight the current viewport; offscreen findings are in JSON/CSV but cannot appear in the screenshot.
- Heuristics inspect visible DOM element rectangles, not individual glyph outlines. They can flag legitimate intentional overlap, especially in complex layouts; review `REVIEW` findings.
- Alignment is checked among siblings with a clear majority alignment, and optional grid alignment. Center and baseline are not independently inferred; add known design baselines if exact expectations are needed.
- For dialog coverage, call `UiLayoutAudit.Capture(driver, "Dialog name", language, output, uiOptions)` after opening the dialog. The included integration audits the homepage in ENU and DEU.
- Scans report `Complete=false` if element or issue caps are hit. Tune `MaxElements`/`MaxIssues` as needed. Incomplete scans fail the test. German findings that are not also present on the English page fail CI; set `STRICT_UI_LAYOUT=true` to fail on every finding (see `STRICT_CI_POLICY.md`).
- `IgnoreSelector` also applies to ancestors, so content inside a hidden menu or `[aria-hidden='true']` container is skipped.
- Existing navigation, footer, translation, hyperlink and layout audits remain unchanged.


# Translation capture and matching fix

Replace `Utilities/PageAudit.cs` and `Utilities/TranslationAudit.cs` with the provided files.
No changes to the existing `PageAudit.Capture`, `PageAudit.Save`, `TranslationAudit.Compare`, or `TranslationAudit.WriteCsv` call sites are required.

The PageAudit snapshot now includes `kind`, `key`, `navigationId`, and `href` for navigation labels, including labels inside collapsed menu branches that are present in the DOM. TranslationAudit first matches these by `navigationId`, then normalized link, path, and reference text. It does not invent translations. Its JSON records retain the original six properties and add `MatchMethod` and `Diagnostic`. The CSV has two additional columns.

Run `dotnet build` and `dotnet test --logger "console;verbosity=detailed"`. Inspect `english.json` / `german.json` for `navigationCount`, then inspect `translation-results.json` for `EXTRACTION_MISSING_REVIEW`. A missing value can still be legitimate when a branch is lazy-loaded and not present in the DOM at capture time; ensure navigation expansion is completed before capture if needed. Frame content is not traversed.

Not compiled or tested against the live Autodesk website in this environment.

## Azure Translator authentication and CI

See [AUTHENTICATION.md](AUTHENTICATION.md) for secure configuration, the required/optional policy, preflight, retries, and CI usage. Never put real keys in commands committed to Git, source files, or reports.
