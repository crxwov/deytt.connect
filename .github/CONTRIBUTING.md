# Contributing to `deytt./connect`

Thank you for contributing to `deytt./connect`. Before making changes, review the [root README](../README.md), [documentation index](../docs/README.md), and [brand guide](../docs/brand-guide.md).

## Reporting & Security

- **Bug report**: Open a [bug report](https://github.com/crxwov/deytt.connect/issues/new?template=bug_report.yml) with platform, app version, OS version, and reproduction steps.
- **Feature request**: Open a [feature request](https://github.com/crxwov/deytt.connect/issues/new?template=feature_request.yml) describing the pain point and expected behavior.
- **Account & subscription help**: Use [`@deyttbot`](https://t.me/deyttbot) on Telegram.
- **Security vulnerability**: Report privately via [GitHub Security Advisories](https://github.com/crxwov/deytt.connect/security/advisories/new) — never in public issues.

> Issues are public. Never post Telegram auth codes, subscription URLs, VPN keys, config dumps, server IPs, or personal account data.

## Pull Requests

- Keep each PR focused on one clear task, summarizing the problem, change, and verification run.
- Attach before/after screenshots for UI changes (with all personal/account details redacted) and update relevant docs when behavior changes.
- Run tests covering modified components (`gradlew` for Android, `dotnet test` for Windows/Linux protocol and UI suites).
- Follow [release-security.md](../docs/release-security.md): never weaken TLS/certificate validation or commit keystores, passwords, or secrets.
