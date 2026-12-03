# Multilingual localization testing

The framework validates any help language against English. The languages to check are data in `languages.json`. The code doesn't change per language.

Currently configured: **German (DEU)**, **Italian (ITA)** and **Simplified Chinese (CHS)**.

## How it runs

`LocalizationPilotTests` is an NUnit fixture that runs **once per target language** (via `[TestFixtureSource]`). Each language gets:

- its own browser session: English homepage → switch to the target through the site's language selector (by its locale code, e.g. `data-item-value="ITA"`) → capture → compare;
- the same 19 section tests (Navigation, Footer, Hyperlinks, Images, Fonts and encoding, Pages: …), shown as `LocalizationPilotTests(ITA).Hyperlinks` etc.;
- its own output folder: `LocalizationArtifacts/<run timestamp>/<CODE>/`, with language-named files (`english.json`, `italian.json`, `italian-navigation.json`, `italian-images.json`, `italian.png`, `generated-translations-it.json`, …);
- its own group in Allure: results are named `LocalizationPilotTests(ITA)…`, and each carries the labels `locale = ITA (Italian)`, `tag = ITA` and `feature = Italian (ITA)`. Filter a report to one language with the tag (`tag:CHS` in the search box) or the Behaviors tab (features).

The output root can be moved with `$env:LOCALIZATION_ARTIFACTS_DIR = 'D:\results'`; each language then writes to `<that folder>/<run>/<CODE>/`. Chinese output is named `chinese-simplified*.json` / `.png`, for example `results/<run>/CHS/chinese-simplified-navigation.json`.

German output keeps its previous file names (`german.json`, `german-navigation.json`, …), now inside `.../<run>/DEU/`.

## Commands (PowerShell, from the project folder)

```powershell
dotnet build

# Unit tests only (no browser)
dotnet test --filter "TestCategory!=Live"

# All enabled languages (DEU, ITA and CHS)
dotnet test --logger "console;verbosity=detailed"

# One language
$env:LANGUAGES = 'ITA'; dotnet test --logger "console;verbosity=detailed"
$env:LANGUAGES = 'CHS'; dotnet test --logger "console;verbosity=detailed"
$env:LANGUAGES = 'DEU'; dotnet test --logger "console;verbosity=detailed"

# Several, or every configured language (including Enabled=false)
$env:LANGUAGES = 'DEU,ITA'        # the previous default (before CHS was added)
$env:LANGUAGES = 'all'

# Quick run: 25 topic pages per language instead of all ~2,900
$env:TOPIC_PAGE_LIMIT = '25'

# Optional machine-translation reference (Azure Translator; uses each language's TranslatorCode)
$env:AZURE_TRANSLATOR_KEY = '<key>'; $env:AZURE_TRANSLATOR_REGION = '<region>'

# Clear environment overrides
Remove-Item Env:LANGUAGES, Env:TOPIC_PAGE_LIMIT -ErrorAction SilentlyContinue
```

Allure, one report for all languages (grouped by language under Suites):

```powershell
Remove-Item -Recurse -Force bin\Debug\net10.0\allure-results -ErrorAction SilentlyContinue
dotnet test
cd bin\Debug\net10.0
allure generate allure-results --clean -o allure-report
allure open allure-report
```

A separate report per language: run with `$env:LANGUAGES='ITA'` into a clean `allure-results`, then `allure generate allure-results --clean -o allure-report-ITA`. Repeat for each language.

Filtering by language with NUnit categories also works: `dotnet test --filter "TestCategory=ITA"`.

## Adding a language (e.g. Japanese)

1. Add an entry to `languages.json`. `Code` is the help site's locale code (the `data-item-value` in its language menu: CHS, CHT, CSY, DEU, ESP, FRA, HUN, ITA, JPN, KOR, PLK, PTB, RUS). `NativeName` is the label in that menu. `Culture` is the page's `html lang` (prefix is enough: `zh` matches `zh-Hans`). `TranslatorCode` is the Azure Translator code.
   ```json
   { "Code": "JPN", "Culture": "ja", "Name": "Japanese", "NativeName": "日本語", "TranslatorCode": "ja",
     "ExpectedTranslations": "TestData/ja-JP.json", "Enabled": true }
   ```
2. Add `TestData/<culture>.json` (UTF-8) with approved translations (English → target). Leave `"ApprovedTranslationsReviewed": false` until a linguist has signed it off; until then mismatches are listed but don't fail.
3. Only if the language needs them, add the optional settings (see the next section): `ExpectedScript` and `CheckGlyphs` for non-Latin scripts, `TextComparison` for NFKC/full-width/CJK spacing, `Layout`/`UiLayout` tolerances, `UrlLocaleSegments` for footer URLs (e.g. `ja-jp` is derived automatically; `jp` would need adding), and `EnglishOnlyBooks`.
4. Run it quickly: `$env:LANGUAGES='JPN'; $env:TOPIC_PAGE_LIMIT='25'; dotnet test`. Check the review items, then run the full crawl.

## Optional per-language settings

All are optional; a language without them behaves exactly like DEU/ITA.

| Key | Example (CHS) | Effect |
|-----|---------------|--------|
| `ExpectedScript` | `"Han"` | A target string with letters but none in this script (Han, Kana, Hangul, Cyrillic, Latin) counts as untranslated: approved strings → `MISSING_TRANSLATION`; other strings, link texts and pages → review. |
| `TextComparison` | `{ "NormalizationForm": "NFKC", "IgnoreSpacesAroundCjk": true, "FoldCjkPunctuation": true }` | How strings are compared. NFKC folds full-width letters/digits (`ＡＢＣ１` = `ABC1`); spaces next to CJK characters or punctuation are ignored (`自定义和  AutoLISP` = `自定义和 AutoLISP`); `，。：（）` match `,.:()`. Default: NFC + whitespace collapse (previous behaviour). |
| `CheckGlyphs` | `true` | Enforces the `Fonts_And_Encoding` / `Pages_Fonts_And_Encoding` sections: missing glyphs (tofu boxes), U+FFFD, mojibake (`å¸®åŠ©`), `???` runs, page charset not UTF-8, `html lang` not matching `Culture`. Without it the sections only report. |
| `Layout` | `{ "ShrinkRatioForReview": 0.35 }` | Overrides `LayoutAudit` tolerances (`PositionTolerancePx`, `FontSizeTolerancePx`, `ScrollbarTolerancePx`). `ShrinkRatioForReview` flags inline text that is less than this fraction of the English width (`TEXT_MUCH_SHORTER`, review only): Chinese is often 30–50 % of English, which can leave buttons or tabs looking empty or misaligned. |
| `UiLayout` | `{ "MaxElements": 6000 }` | Overrides keys of `ui-layout-settings.json` for this language. Unknown keys fail fast. |
| `UrlLocaleSegments` | `["zh-cn", "zh-hans", "cn"]` | Extra locale segments accepted in footer URLs. |
| `EnglishOnlyBooks` | `["Some-Book"]` | Books that are English-only in this language only. |

## Simplified Chinese (CHS)

- Switch: same mechanism as DEU/ITA, the selector option `data-item-value="CHS"` (label `简体中文`) → `https://help.autodesk.com/view/ACD/2027/CHS/` (`html lang="zh-Hans"`, UTF-8). Checked on the live site on 2026-12-03.
- `TestData/zh-CN.json`: 17 approved strings (header labels, menus, navigation roots, footer) seeded from the live site on 2026-12-03. `ApprovedTranslationsReviewed` is `false` until a Chinese linguist confirms it.
- `translation-summary.json` (every language) lists the three buckets: **Matched**, **Incorrect**, **Missing** (still English, empty, or not found on the page).
- Fonts: the site's font stack (`ArtifaktElement, Arial, Helvetica`) has no Chinese glyphs, so Chinese text depends on the OS fallback font (Microsoft YaHei on Windows). Glyph results therefore depend on the machine running the tests; on a CI agent without CJK fonts, install them (e.g. Windows "Chinese (Simplified) Supplemental Fonts", or `fonts-noto-cjk` on Linux).
- Glyph detection draws each distinct non-Latin character on a canvas in its computed font and compares it with the font's missing-glyph box (reference rare/unassigned code points, plus "several different characters render identically"). On the live CHS homepage, 238 distinct characters were checked with no findings.
- UTF-8: JSON reports are written as raw UTF-8 without BOM (Chinese is readable, not `\u5FEB`); CSV has a BOM so Excel opens it correctly; the console is switched to UTF-8. In Windows PowerShell 5.1 also run `[Console]::OutputEncoding = [Text.Encoding]::UTF8` if Chinese shows as `?` in the terminal.

## Expected vs actual translations

- `TestData/<culture>.json` holds **approved** translations: `{ "English text": "translated text" }`. Keys starting with `_` are comments.
- Each approved string is found on the target page by its approved text first, then by structure (navigation ID, link, position). The match is exact: whitespace is normalized, but letter case and spelling must match.
  - `APPROVED_MATCH`: correct.
  - `MISSING_TRANSLATION`: still in English. **Fails** the Translation section.
  - `INCORRECT_TRANSLATION`: different text. **Fails** the Translation section.
  - `APPROVED_NOT_FOUND_REVIEW`: the string isn't on the page. Review only.
  - The failures above apply only when the language has `"ApprovedTranslationsReviewed": true` (German). For Italian it is `false` until the file is signed off, so mismatches show as review items.
  - A configured file that is missing or isn't valid JSON is reported as a check, and doesn't stop the run.
- All other strings are compared against the machine-translation reference (if configured), or flagged when identical to English. These are review only and never fail.
- `TestData/it-IT.json` was seeded on 2026-11-30 from the live Italian site. Once an Italian linguist has confirmed it, set `"ApprovedTranslationsReviewed": true` for ITA in `languages.json`. `TestData/de-DE.json` matches the live German site.

## Images (new for all languages)

`Images` (homepage) and `Pages_Images` (every crawled page):

- Images are paired by DOM position, then by file name with the locale folder ignored. They are never paired by index, so an extra image doesn't shift the rest.
- **FAIL:** a visible image that loads in English but not in the target language; English alt text with no target alt text.
- **REVIEW:**
  - alt text identical to English;
  - the target page shows an image from the English folder (`/ENU/`), which may contain text to translate;
  - an image broken in both languages, broken but hidden, or with no English counterpart.
- If image capture itself fails, it's reported as a failed `Images` check and the other sections still run.

## Compatibility notes for the existing German automation

- The test class is renamed `GermanPilotTests` → `LocalizationPilotTests`. Filters naming the old class need `FullyQualifiedName~LocalizationPilotTests` (German only: `$env:LANGUAGES='DEU'` or `--filter "TestCategory=DEU"`).
- German checks and pass/fail rules are unchanged. New for German as well: the `Images` / `Pages_Images` sections, and the approved-translation check using the existing `TestData/de-DE.json` (all 4 entries match the live site).
- Report fields renamed to neutral names: `ExpectedGerman` → `ExpectedTranslation`, `ActualGerman` → `ActualTranslation`, `GermanPath`/`GermanText`/`GermanUrl` → `TargetPath`/`TargetText`/`TargetUrl` (CSV/JSON column headers change accordingly). Navigation category `LINK_BROKEN_IN_GERMAN` → `LINK_BROKEN_IN_TARGET`, `LINK_BROKEN_IN_ENGLISH` → `LINK_BROKEN_IN_SOURCE`.
- `HelpPage.OpenEnglish()` / `SwitchToGerman()` still work (marked obsolete; use `OpenSource()` / `SwitchTo(locale)`).
- The language switch now opens the selector by its component (`[data-athena-component='LanguageSelector']`) and picks the option by locale code (`data-item-value`). The old text-based lookup remains as a fallback.
- Status and check names `UNMATCHED_GERMAN_REVIEW` → `UNMATCHED_TARGET_REVIEW`, and `EXTRA_GERMAN_ELEMENT` → `EXTRA_TARGET_ELEMENT`.
- Locale detection in URLs also recognises a locale at the end of a path or before `?` (e.g. `/view/ACD/2027/ENU?x`). It only treats the help site's own codes (ENU, DEU, ITA, FRA, …) as locales.
- If no language is selected (all `Enabled=false`, or an empty `LANGUAGES`), discovery fails with a clear message instead of a green run with no tests.
- If `languages.json` is missing, the framework runs English → German only, as before.
- Output moves from `LocalizationArtifacts/<run>/` to `LocalizationArtifacts/<run>/<CODE>/`.
- Each language repeats the English capture and the page crawl: a full run with two languages takes about twice as long.
- **CHS (2026-12):** CHS is `Enabled`, so a plain `dotnet test` now runs three languages (about 1.5× the DEU+ITA time). Use `$env:LANGUAGES='DEU,ITA'` for the previous scope.
- **CHS (2026-12):** All JSON reports now contain raw UTF-8 instead of `\uXXXX` escapes (e.g. `ü`, `è`, `&`, `'` are written as-is). The parsed values are identical; only tools that compare the raw JSON text see a difference.
- **CHS (2026-12):** Two new sections for every language: `Fonts_And_Encoding` (18) and `Pages_Fonts_And_Encoding` (19). They only report for DEU/ITA (no `CheckGlyphs`), so DEU/ITA pass/fail is unchanged.
- **CHS (2026-12):** Allure results also carry `tag` and `feature` labels per language; the `locale` label and NUnit category are unchanged.
- **CHS (2026-12):** The DEU/ITA data files and settings are unchanged; their text comparison uses the default (previous) normalization.
