# Authentication and CI operation

Autodesk Help uses anonymous Selenium navigation. Azure Translator is the only authenticated service: the environment-supplied subscription key and region are placed in per-request headers on the fixed HTTPS endpoint. There is no OAuth/JWT or application login. The production translator HTTP client disables cookies and automatic redirects; it never forwards keys to other hosts.

## Configuration

- AZURE_TRANSLATOR_KEY: store in a protected GitHub Actions environment secret or inject locally through an approved secret manager.
- AZURE_TRANSLATOR_REGION: configure as an environment variable (GitHub Actions environment variable).
- REQUIRE_AZURE_TRANSLATION: default false; set true for mandatory machine-translation coverage.

The manual workflow uses the GitHub environment named localization-ci. Configure its approvals and branch restrictions before running live tests. Do not put keys in source, command history, or uploaded reports. Rotate keys in Azure and update the secret before the next run.

## Flow and failure policy

1. Unit tests use fake HTTP handlers; no real credentials or network.
2. Manual CI runs a small authenticated preflight before launching Selenium.
3. Translation sends deduplicated text in bounded batches. HTTP 401/403 or redirects stop; 429 and transient 5xx/network failures get up to three attempts, with backoff and Retry-After honored up to 30 seconds. Longer server waits are not retried prematurely.
4. Translation coverage is saved as azure-translation-coverage.json and shown in the Translation_Review section. Required mode fails if coverage is incomplete; optional mode reports REVIEW and preserves other validation.
5. Hyperlink 401/403 and 429 are explicitly categorized as restricted-access or rate-limit review. No attempt is made to bypass protected pages.

Azure errors report status codes instead of raw response bodies or exceptions. This does not sanitize all existing Selenium screenshots, HTML or URL artifacts; review and restrict access to artifacts before enabling authenticated or non-public page crawling. A network egress allowlist and Key Vault/OIDC are deployment follow-ups, not implemented here.

## Commands

    dotnet test --filter "TestCategory!=Live"
    dotnet test --filter "TestCategory=AzurePreflight"
    dotnet test --filter "TestCategory=Live&TestCategory!=AzurePreflight"

The preflight test is skipped unless required mode is enabled. The manual workflow runs a 25-topic sample, not full-crawl certification. Full coverage requires TOPIC_PAGE_LIMIT=all and a suitable execution budget.

## Response integrity and CI evidence

Successful HTTP status alone is insufficient. A translation batch must contain the expected number of nonempty translations in the requested language. Invalid responses are reported without raw bodies, and earlier successful batches are retained. The preflight exposes only sanitized diagnostic messages. Unit, preflight and live test TRX results have separate names to avoid overwrites; unit results are uploaded even when the test step fails. The coverage policy is exercised in browser-free tests.
