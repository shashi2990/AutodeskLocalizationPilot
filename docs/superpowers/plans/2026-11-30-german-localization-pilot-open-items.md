# German Localization Pilot — Open Items Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the open items in section 10 of the design: clear stale Allure results, keep tracked defects visible without failing CI, measure the full crawl, and confirm the English-only book list.

**Architecture:** Each item is a small addition to the existing pilot. A new `KnownIssues` utility (same pattern as `LocalizationScope`: JSON file + loader + pure matching) is consulted wherever a failure is recorded. An assembly-level NUnit `[SetUpFixture]` clears `allure-results` before any test runs. Crawl timing is reported by `PagePairAudit.Crawl` through its existing `progress` callback, and added to the summary.

**Tech Stack:** C# / .NET 10, NUnit 4.4, Selenium 4.38, Allure.NUnit 2.15, System.Text.Json.

**Spec:** `docs/superpowers/specs/2026-11-30-german-localization-pilot-design.md`

**Out of scope (separate plans):** extending to more languages (parameterising `DEU` touches every auditor) and Jira bug creation (needs a Jira project and credentials decision). Both are independent subsystems.

## Global Constraints

- Only problems caused by localization fail the run; English-site problems are review items (spec §2, §7.3).
- Each defect is reported once (spec §4).
- Translation never fails CI (spec §7.3).
- Unit tests must run without a browser: `dotnet test --filter "TestCategory!=Live"`.
- Secrets only from environment variables; nothing secret is written to JSON or committed.
- Config files are copied to the output folder via the `.csproj` (same as `localization-scope.json`).

## Review Focus

1. **Known issue that is fixed on the site:** it must not silently stay in the list forever. Expected: reported as "known issue no longer reproduces, remove it". Test added to Task 2.
2. **Known-issue URL written slightly differently** (trailing `/`, different case of host, `#fragment`): expected to still match. Test added to Task 2.
3. **Known issue without a bug reference:** expected to be rejected at load time, so CI can't be greened by an untracked entry. Test added to Task 2.
4. **`allure-results` missing or locked by an open report:** expected to start the run anyway, with a console warning, not a crash. Test added to Task 1.
5. **Crawl interrupted part-way (worker died):** timing must still be reported for the pages actually checked. Test added to Task 3.

---

### Task 1: Clear stale Allure results before each run

**Files:**
- Create: `Tests/RunSetup.cs`
- Create: `Utilities/AllureResults.cs`
- Modify: `README.md` (Reports section: results are now cleared automatically; `KEEP_ALLURE_RESULTS=true` keeps them)
- Test: `Tests/RunSetupUnitTests.cs`

**Interfaces:**
- Produces: `public static class AllureResults { public static string Clear(string directory); }` — deletes the directory's contents, returns a one-line message (`"Cleared N old result files"`, `"No previous results"`, or `"Could not clear …: <reason>"`). Never throws for `IOException` / `UnauthorizedAccessException`.
- Produces: `[SetUpFixture] public sealed class RunSetup` (no namespace, so it runs once before all tests) with `[OneTimeSetUp] public void ClearAllureResults()`. It reads the directory from `allureConfig.json` (`allure.directory`, default `allure-results`) relative to `TestContext.CurrentContext.WorkDirectory`, skips when `KEEP_ALLURE_RESULTS=true`, and writes the message to `TestContext.Progress`.

- [ ] **Step 1: Write the failing tests** in `Tests/RunSetupUnitTests.cs`

```csharp
[Test] public void ClearRemovesOldResultFiles()      // temp dir with 3 files → Clear → dir exists, empty, message contains "3"
[Test] public void ClearOnMissingDirectoryIsHarmless() // non-existent path → message "No previous results", no exception
[Test] public void ClearOnLockedFileWarnsInsteadOfThrowing() // open a FileStream with FileShare.None on one file (Windows) → message starts with "Could not clear"; mark [Platform("Win")]
```

- [ ] **Step 2: Run to verify they fail**
Run: `dotnet test --filter "FullyQualifiedName~RunSetupUnitTests"`
Expected: FAIL — `AllureResults` does not exist.

- [ ] **Step 3: Implement `AllureResults.Clear(string directory)`** in `Utilities/AllureResults.cs`, then `RunSetup` in `Tests/RunSetup.cs`. Delete files one by one so a locked file doesn't stop the rest; count what was deleted.

- [ ] **Step 4: Run to verify they pass**
Run: `dotnet test --filter "FullyQualifiedName~RunSetupUnitTests"`
Expected: PASS (3 tests; 2 on non-Windows).

- [ ] **Step 5: Manual check**
Run `dotnet test --filter "TestCategory!=Live"` twice, then `allure generate allure-results --clean -o allure-report`. Expected: the report shows one run only.

- [ ] **Step 6: Commit**
```bash
git add Tests/RunSetup.cs Tests/RunSetupUnitTests.cs Utilities/AllureResults.cs README.md
git commit -m "Clear stale Allure results before each run"
```

---

### Task 2: Known-issues list (tracked defects don't fail CI)

**Files:**
- Create: `Utilities/KnownIssues.cs`
- Create: `known-issues.json`
- Modify: `AutodeskLocalizationPilot.csproj` (copy `known-issues.json` to output, like `localization-scope.json`)
- Modify: `Tests/GermanPilotTests.cs` — `ValidateHyperlinks` (homepage `confirmed`, ~line 398/416), `ValidatePageLinks` (~line 602), `ValidatePages` availability (`broken`), `ValidateNavigationLinks` (`failures`)
- Modify: `STRICT_CI_POLICY.md` (new "Known issues" section)
- Test: `Tests/KnownIssuesUnitTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record KnownIssue(string Bug, string Url, string Note);
  public sealed class KnownIssues
  {
      public List<KnownIssue> Issues { get; set; }
      public static KnownIssues Load(string path);          // missing file → empty; entry with empty Bug or Url → InvalidOperationException naming the entry
      public KnownIssue? Match(string url);                  // URL compare ignores #fragment, trailing '/', host case
      public IReadOnlyList<KnownIssue> NotSeen(IEnumerable<string> failingUrls); // listed issues whose URL did not fail this run
  }
  ```
- Consumes: `HyperlinkAudit.WithoutFragment(string)` (existing, internal).
- `known-issues.json` starts with the two confirmed defects, Bug fields left for the owner to fill **before** committing real IDs:
  ```json
  { "Issues": [
    { "Bug": "<bug id>", "Url": "https://www.autodesk.com/company/legal-notices-trademarks/website-terms-of-use/terms-of-use-german", "Note": "German footer legal link 404" },
    { "Bug": "<bug id>", "Url": "https://help.autodesk.com/cloudhelp/2027/DEU/AutoCAD-ReleaseNotes/files/2027_INSTALLATION_AUTOCAD_INSTALL_SUPPLEMENT_HTML.html", "Note": "Release Notes Installation page 404" }
  ] }
  ```
  `<bug id>` is a placeholder the owner replaces; `Load` must reject any `Bug` that is empty or still `"<bug id>"`, so the file only takes effect once real IDs are entered.

- [ ] **Step 1: Write the failing tests** in `Tests/KnownIssuesUnitTests.cs`

```csharp
[Test] public void MatchIgnoresFragmentTrailingSlashAndHostCase()
// Url "https://www.autodesk.com/a/b" matches "https://WWW.autodesk.com/a/b/#x"; does not match ".../a/c"
[Test] public void EntryWithoutBugIsRejected()      // {"Bug":"","Url":"https://x/y"} → InvalidOperationException, message contains "https://x/y"
[Test] public void PlaceholderBugIsRejected()        // {"Bug":"<bug id>",...} → InvalidOperationException
[Test] public void FixedIssueIsReportedAsNotSeen()   // issues [A, B], failing [A] → NotSeen == [B]
[Test] public void MissingFileMeansNoKnownIssues()   // Load("does-not-exist.json").Issues is empty
```

- [ ] **Step 2: Run to verify they fail**
Run: `dotnet test --filter "FullyQualifiedName~KnownIssuesUnitTests"`
Expected: FAIL — `KnownIssues` does not exist.

- [ ] **Step 3: Implement `KnownIssues`** in `Utilities/KnownIssues.cs` (load with `PropertyNameCaseInsensitive`, `ReadCommentHandling = Skip`, as in `LocalizationScope.Load`).

- [ ] **Step 4: Run to verify they pass**
Run: `dotnet test --filter "FullyQualifiedName~KnownIssuesUnitTests"`
Expected: PASS (5 tests).

- [ ] **Step 5: Apply it in `GermanPilotTests`**
Load once in `RunCaptureAndValidation` (`KnownIssues.Load(Path.Combine(TestContext.CurrentContext.TestDirectory, "known-issues.json"))`); a load error becomes a capture error (every section fails with the message, so a bad file can't hide failures). In each of the four places, split failures into *new* (`Match(url) == null`, still fail) and *known*. Known ones go into one non-failing check per section: `"Known issues (tracked, not failing)"`, each line `"<Bug>: <existing failure text>"`. After all sections, add to `Page content` a non-failing check `"Known issues no longer reproducing (remove from known-issues.json)"` from `NotSeen(allFailingUrls)`. The URL to match: target/German URL for links, `Target.GermanUrl` for pages, German topic URL for navigation.

- [ ] **Step 6: Live check**
Fill the two bug IDs, run `$env:TOPIC_PAGE_LIMIT='25'; dotnet test`. Expected: `Hyperlinks` and `Pages_Hyperlinks` pass and list both defects under "Known issues"; remove one entry and rerun → that section fails again.

- [ ] **Step 7: Commit**
```bash
git add Utilities/KnownIssues.cs Tests/KnownIssuesUnitTests.cs Tests/GermanPilotTests.cs known-issues.json AutodeskLocalizationPilot.csproj STRICT_CI_POLICY.md
git commit -m "Known-issues list: tracked defects are reported but don't fail CI"
```

---

### Task 3: Measure the crawl and report it

**Files:**
- Modify: `Utilities/PagePairAudit.cs` (`Crawl`)
- Modify: `Tests/GermanPilotTests.cs` (`ValidatePages`: add timing to the `Pages: availability` section and `summary.txt`)
- Modify: `STRICT_CI_POLICY.md` (§ Page coverage settings: measured runtime, filled in after Step 6)
- Test: `Tests/CoverageUnitTests.cs`

**Interfaces:**
- Produces: `public sealed record CrawlStats(int Pages, int Checked, int Workers, TimeSpan Elapsed) { public double PagesPerMinute => Elapsed.TotalMinutes > 0 ? Checked / Elapsed.TotalMinutes : 0; public TimeSpan EstimateFor(int pages); }` in `PagePairAudit.cs`.
- Changes: `Crawl(...)` gains an optional last parameter `Action<CrawlStats>? finished = null`, called once after all workers stop. `Checked` counts results that are not `"Page was not checked"`.

- [ ] **Step 1: Write the failing tests** in `Tests/CoverageUnitTests.cs`

```csharp
[Test] public void CrawlStatsEstimatesFullRun()
// new CrawlStats(25, 25, 4, TimeSpan.FromMinutes(5)).PagesPerMinute == 5; EstimateFor(2918) == TimeSpan.FromMinutes(583.6)
[Test] public void CrawlStatsWithNothingCheckedDoesNotDivideByZero()
// new CrawlStats(10, 0, 4, TimeSpan.Zero): PagesPerMinute == 0; EstimateFor(100) == TimeSpan.Zero
```

- [ ] **Step 2: Run to verify they fail**
Run: `dotnet test --filter "FullyQualifiedName~CrawlStats"` → FAIL (`CrawlStats` missing).

- [ ] **Step 3: Implement `CrawlStats` and the `finished` callback.**

- [ ] **Step 4: Run to verify they pass** → PASS (2 tests).

- [ ] **Step 5: Report it** — in `ValidatePages`, add non-failing check `"Crawl time"` to `Pages: availability`: `"{Checked}/{Pages} pages in {Elapsed:hh\:mm\:ss} with {Workers} browsers ({PagesPerMinute:F1}/min); full tree of {topics.Count} topics ≈ {EstimateFor(topics.Count):hh\:mm}"`.

- [ ] **Step 6: Measure** — run `$env:TOPIC_PAGE_LIMIT='100'; dotnet test` and record the line, then one full run (`TOPIC_PAGE_LIMIT=all`) overnight. Write both numbers into `STRICT_CI_POLICY.md`, and whether the full run should be nightly.

- [ ] **Step 7: Commit**
```bash
git add Utilities/PagePairAudit.cs Tests/GermanPilotTests.cs Tests/CoverageUnitTests.cs STRICT_CI_POLICY.md
git commit -m "Report crawl time and full-run estimate"
```

---

### Task 4: Confirm the English-only book list (no code unless the answer changes it)

**Files:**
- Modify (only if the answer differs): `localization-scope.json`
- Modify: `docs/superpowers/specs/2026-11-30-german-localization-pilot-design.md` §7.3 (remove "To be confirmed", record who confirmed and when)

- [ ] **Step 1:** Ask the localization lead whether `AutoCAD-AutoLISP`, `AutoCAD-AutoLISP-Reference` and `AutoCAD-AutoLISP-Tutorials` are English-only by design, and whether any other book is. Evidence to share: all 1,233 German nodes in these books open `/ENU/`; no other book does (`navigation-link-results.csv`, run `20261126-150746`).
- [ ] **Step 2:** Update `localization-scope.json` if needed and run `dotnet test --filter "FullyQualifiedName~EnglishOnly"` → PASS.
- [ ] **Step 3: Commit**
```bash
git add localization-scope.json docs/superpowers/specs/2026-11-30-german-localization-pilot-design.md
git commit -m "Confirm English-only help books"
```
