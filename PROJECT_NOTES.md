# Project notes

Decisions and rules for NEKCA CRM. Update this file when a decision changes, so every contributor (and every Claude
session) works from the same facts.

Full plan: "NEKCA CRM — Development Plan" (Claude doc, Dec 2026). Planned work: GitHub Projects board + issues.

## Decisions

| Area | Decision |
| --- | --- |
| Purpose | In-house client tracking across NEKCA programs, starting with Crisis Fuel (Fuel Intake) |
| Database | Azure SQL Database. Relational tables for core records (clients, households, members, cases, contacts); one JSON column per program's form answers |
| Rejected | Access, SharePoint Lists, Dataverse / Power Apps, Cosmos DB |
| Between app and DB (leaning) | ASP.NET web API on Azure App Service with Microsoft Entra sign-in. No database credentials on laptops |
| Desktop app | WPF + BlazorWebView, .NET 10, self-contained win-x64 (same as Fuel Intake) |
| Later | Blazor web app on the same API and screens |
| Distribution | GitHub Releases from this public repo, installed and updated by NEKCA Apps (`id`: `nekca-crm`) |
| Planning | GitHub Projects board + issues in this repo |
| Stays in .NET, on NEKCA machines | PDFs, PaddleOCR scan reading, Outlook drafts, Crisis Fuel rules |

## Hard rules

- **Separate DEV and PROD databases.** DEV holds made-up test data only and is the only database Claude sessions,
  CI and development machines ever touch. PROD is reached only by the deployed API.
- **No real client data** in code, tests, fixtures, logs, commits, issues, screenshots, personal machines or AI
  sessions. Test SSNs start with `000`; test phone numbers use `555`.
- **No cloud OCR or AI on client data.**
- **Secrets** (connection strings, Entra client secrets) live in GitHub Actions secrets and Azure only, never in the
  repo. Database migrations run from GitHub Actions.
- **Security**: SSNs encrypted at rest and masked on screen (last four) with audited reveals; row-level security by
  program; audit log of who viewed and changed what.
- Steve reviews and merges every pull request. CI must be green.

## Local data

- Settings and logs: `%LOCALAPPDATA%\NekcaCrm` (shared by all versions, outside the versioned folder NEKCA Apps
  manages). Logs never contain client data.
- WebView2 autofill is off, so the built-in browser never stores or suggests names, addresses or SSNs.

## Blockers and open questions

- **No Azure subscription yet.** Steve is asking NEKCA IT (existing subscription, or the nonprofit Azure grant).
  Nothing is created in Azure until IT approves.
- How many staff, and which programs besides Crisis Fuel will use it first?
- First step: move Fuel Intake onto the database, or design the agency-wide data model first? (Plan recommends
  designing the core model first, then moving Fuel Intake as the first program.)
