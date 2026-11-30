# Multilingual localization testing

The framework validates any help language against English. The languages to check are data in `languages.json`. The code doesn't change per language.

Currently configured: **German (DEU)** and **Italian (ITA)**.

## How it runs

`LocalizationPilotTests` is an NUnit fixture that runs **once per target language** (via `[TestFixtureSource]`). Each language gets:

- its own browser session: English homepage → switch to the target through the site's language selector (by its locale code, e.g. `data-item-value="ITA"`) → capture → compare;
- the same 17 section tests (Navigation, Footer, Hyperlinks, Images, Pages: …), shown as `LocalizationPilotTests(ITA).Hyperlinks` etc.;
- its own output folder: `LocalizationArtifacts/<run timestamp>/<CODE>/`, with language-named files (`english.json`, `italian.json`, `italian-navigation.json`, `italian-images.json`, `italian.png`, `generated-translations-it.json`, …);
- its own group in Allure: results are named `LocalizationPilotTests(ITA)…`, and each carries the label `locale = ITA (Italian)`.

German output keeps its previous file names (`german.json`, `german-navigation.json`, …), now inside `.../<run>/DEU/`.

## Commands (PowerShell, from the project folder)

```powershell
dotnet build

# Unit tests only (no browser)
dotnet test --filter "TestCategory!=Live"

# All enabled languages (DEU and ITA)
dotnet test --logger "console;verbosity=detailed"

# One language
$env:LANGUAGES = 'ITA'; dotnet test --logger "console;verbosity=detailed"
$env:LANGUAGES = 'DEU'; dotnet test --logger "console;verbosity=detailed"

# Several, or every configured language (including Enabled=false)
$env:LANGUAGES = 'DEU,ITA'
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

## Adding a language (e.g. French)

1. Add a target to `languages.json`. `Code` is the help site's locale code (the `data-item-value` in its language menu: CHS, CHT, CSY, DEU, ESP, FRA, HUN, ITA, JPN, KOR, PLK, PTB, RUS). `NativeName` is the label in that menu. `Culture` is the page's `html lang`. `TranslatorCode` is the Azure Translator code.
   ```json
   { "Code": "FRA", "Culture": "fr", "Name": "French", "NativeName": "Français", "TranslatorCode": "fr",
     "ExpectedTranslations": "TestData/fr-FR.json", "Enabled": true }
   ```
2. Optionally add `TestData/fr-FR.json` with approved translations (English → French). Leave `"ApprovedTranslationsReviewed": false` until a linguist has signed the file off; until then, mismatches are listed but don't fail.
   If some help books are English-only in French but not in other languages, add them to that language: `"EnglishOnlyBooks": ["Some-Book"]`. The shared list stays in `localization-scope.json`.
3. If the language's footer URLs use a locale segment other than `<culture>` / `<culture>-<culture>` (for example `fr-ca`), add it to `FooterAudit.LocaleSegments`.
4. Run `$env:LANGUAGES='FRA'; $env:TOPIC_PAGE_LIMIT='25'; dotnet test`.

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
