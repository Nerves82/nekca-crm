# NEKCA CRM

In-house client tracking for Northeast Kingdom Community Action (NEKCA): one record per client and household,
shared across programs, with each program's own form answers attached.

Staff install and update it through **NEKCA Apps** (the agency's app installer: one place to install, update and roll
back NEKCA's desktop apps, no admin rights needed), the same way as Fuel Assistance Intake.

It also replaces the Microsoft Lists call log: staff log calls on one screen and work them on a board of cards
(Attention needed, In progress, Closed).

See [PROJECT_NOTES.md](PROJECT_NOTES.md) for decisions and rules. Feature ideas and planned work live on the GitHub
Projects board and as issues in this repo.

## Getting the app

Install **NEKCA CRM** from NEKCA Apps. Every merge to `main` publishes a new release, and NEKCA Apps offers it as an
update within a few hours (or straight away with "Check now").

Direct download (testing only): [All releases](https://github.com/Nerves82/nekca-crm/releases) ·
[NekcaCrm-win-x64.zip](https://github.com/Nerves82/nekca-crm/releases/latest/download/NekcaCrm-win-x64.zip)

## Solution layout

| Project | What it is |
| --- | --- |
| `src/NekcaCrm.Core` | Data model, business rules, interfaces. No UI, no Windows code, no database code. |
| `src/NekcaCrm.UI` | The screens, as Razor components shared by the desktop app and the later web app. |
| `src/NekcaCrm.Desktop` | Windows host: WPF window showing the UI through BlazorWebView (WebView2). Builds `NekcaCrm.exe`. |
| `src/NekcaCrm.DevHost` | Browser preview of the screens with made-up data, for checking screens without Windows. |
| `tests/NekcaCrm.Core.Tests` | Automated tests for Core. |

Planned: `src/NekcaCrm.Api` (ASP.NET web API on Azure App Service, the only thing that talks to Azure SQL) and
`src/NekcaCrm.Data` (EF Core model and migrations).

## Previewing screens without Windows

`ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/NekcaCrm.DevHost` serves the screens with made-up data
at a local URL. "Using as" in the header switches between fake staff members to see what each one can see.

## How releases work

`.github/workflows/build.yml` runs on GitHub's Windows machines for every push and pull request: restore, build, test,
publish a self-contained `win-x64` folder and zip it as `NekcaCrm-<version>-win-x64.zip` (one `NekcaCrm-<version>`
folder with `NekcaCrm.exe` inside). Pushes to `main` also create the release `v0.1.<run>` with that zip, which is what
NEKCA Apps installs. Don't rename the zip or the exe: NEKCA Apps' `apps.json` looks for exactly those names.
