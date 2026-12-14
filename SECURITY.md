# Security and public repository use

Confirm publication rights for project-specific source, designs, test data, and generated diffs before keeping the repository public. If approval is uncertain, change visibility to private. Historical copies are not removed by a new commit.

Use the existing environment-based Azure Translator configuration and the protected localization-ci environment. Live tests are manually dispatched on the default branch only; pull requests run browser-free unit tests. Do not share real credentials, raw browser HTML, screenshots, URL query parameters or reports containing confidential content.

The previous authentication work covers redirect prevention, preflight, bounded retry, sanitized Azure status diagnostics and required coverage. Remaining work: historical secret scanning, full artifact sanitization, dependency audit, egress restrictions and approval of external data transfer.
