# Instructions for Claude sessions

Read PROJECT_NOTES.md first: it holds the decisions, hard rules and open questions.

- Never add real client data anywhere (code, tests, fixtures, logs, commits, issues). Test data must be obviously fake
  (SSNs starting 000, 555 phone numbers).
- Only ever touch the DEV database. Never create or change Azure resources without Steve's go-ahead.
- Keep host-specific code out of `NekcaCrm.Core` and `NekcaCrm.UI`; use Core interfaces.
- Add or update tests in `tests/` for every Core change.
- Don't rename `NekcaCrm.exe` or the `NekcaCrm-{version}-win-x64.zip` release asset: NEKCA Apps depends on them.
- Work on a branch and push it; Steve reviews and merges. CI (GitHub Actions, Windows) must be green.
- Steve's environment: Mac + iPhone; NEKCA laptops are locked down (no admin installs).
