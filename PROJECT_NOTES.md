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
| Between app and DB | The app connects straight to Azure SQL with each person's own Microsoft Entra sign-in ("Active Directory Interactive", remembered per computer), as Fuel Intake does. No database passwords on laptops; access is by Entra group (db_datareader/db_datawriter). (Dec 4: replaces the earlier lean toward "PROD only through a web API".) |
| Desktop app | WPF + BlazorWebView, .NET 10, self-contained win-x64 (same as Fuel Intake) |
| Later | Blazor web app on the same API and screens |
| Distribution | GitHub Releases from this public repo, installed and updated by NEKCA Apps (`id`: `nekca-crm`) |
| Planning | GitHub Projects board + issues in this repo |
| Stays in .NET, on NEKCA machines | PDFs, PaddleOCR scan reading, Outlook drafts, Crisis Fuel rules |

## Hard rules

- **Separate DEV and PROD databases.** DEV holds made-up test data only and is the only database Claude sessions,
  CI and development machines ever touch. PROD is reached only by staff signed in with their own Entra account
  (no passwords), and its schema changes are applied deliberately, never by Claude sessions or CI.
- **No real client data** in code, tests, fixtures, logs, commits, issues, screenshots, personal machines or AI
  sessions. Test SSNs start with `000`; test phone numbers use `555`.
- **No cloud OCR or AI on client data.**
- **Secrets** (connection strings, Entra client secrets) live in GitHub Actions secrets and Azure only, never in the
  repo. Database migrations run from GitHub Actions.
- **Security**: SSNs encrypted at rest and masked on screen (last four) with audited reveals; row-level security by
  program; audit log of who viewed and changed what.
- Steve reviews and merges every pull request. CI must be green.

## Contacts, timeline and follow-ups (slice 1, Dec 2026)

From the Dec 1 stakeholder wish list (mapped in the development plan, "Stakeholder wish list"): the need is contact and
call logging, not a sales CRM.

- **Contacts** are anyone NEKCA deals with: clients, landlords, vendors, partners (`ContactKind`), with an optional
  organization. Assumed until Steve answers issue #39.
- **Staff groups** (usually programs) decide who sees a contact: staff see contacts in their groups, admins see all
  (`Rules.Access`). Staff can only add or remove their own groups on a contact.
- **Activity timeline**: calls, emails, meetings, office and home visits, notes; newest first; who logged it is
  recorded by the store, never typed. Calls and emails must say who started them.
- **Follow-ups**: due date, assignee (must be able to see the contact), mark done. "My follow-ups" lists overdue,
  today, coming up.
- **SSN**: masked everywhere; only admins can reveal or see it in the editor (open question #30). Staff editing a
  contact can type a replacement but never see the number on file.
- **Left out on purpose**: call recording, email open/click tracking, website visit tracking, drip campaigns, cloud
  OCR/AI capture of client data.
- Until the web API exists, the app runs on `InMemoryCrmStore` with `FakeCrmData` (nothing is saved), and "Using as"
  in the header stands in for sign-in. Both go away when Entra sign-in and the API arrive (Phase 1 and 2).

## Call log (replacing the Microsoft Lists call log, Dec 2026)

Steve's decisions (Dec 2): contacts are clients, landlords, vendors and partner agencies (#39); no SMS (#40); import one
year of List history later, as a separate one-time step run on a NEKCA machine; the UI is cards in lanes (Jira / DevOps
style), not a list table.

- **Departments** are the List's 16 "Department" choices without the "AA " prefix (`Model.Departments`); each is a
  staff group. `Departments.FromListChoice` maps List values for the import.
- **Statuses**: the List's three (Closed on First Contact, Attention Needed, Closed on Follow Up) plus **In progress**
  (open question #50; built with the lane as recommended). Board lanes: Attention needed / In progress / Closed.
- **Logging a call** is one panel: phone first (lookup by phone; a full 10-digit number finds any caller so nobody is
  entered twice, partial numbers only match contacts you can see), then name/town for new callers, department
  (remembers the last one), reason, optional details, who they asked for, status, importance, voicemail, service
  location (remembered), time (defaults to now). Enter saves. Undo for 2 minutes if no notes were added.
- New callers become contacts; the department is added to the contact's groups. Calls show on the contact timeline.
- **Who sees a call**: admins, front desk (`StaffMember.SeesAllCalls`), the call's department, the staff member asked
  for, and whoever answered it (`CallRules.CanSee`). Front desk also sees all contacts (open question #51).
- **Closing** a call that has no notes needs a note ("Follow Up Note" in the List); notes replace "Followed Up By" and
  "Additional Follow Up". Adding a note to an Attention needed call moves it to In progress.
- **Service locations** (North, South, IP/Canaan) are an admin-editable list (Settings); retired ones stay on old calls.
- Call numbers start at 1001; the List's Call ID is kept in `Call.ListId` on import.
- Not built yet: alerts to the requested staff member (replaces the Power Automate flow), the List import, Teams.

## Call log on a Microsoft List (trial, Dec 2026)

Steve, Dec 2: make the call board a friendlier front end on the phone log Microsoft List, keeping the data in sync;
test first. Decided: the List is the source of truth during the trial (no copy in SQL, no two-way sync); a test copy
("Phone Log TEST", made-up rows) first, the real List later; each person signs in with their own Microsoft account
(delegated Graph); an Entra app registration with Sites.Selected (narrowest) or Sites.ReadWrite.All. Real caller data
never passes through build sessions: tests and the preview use `FakeListClient`.

- `Lists/ListCallStore` wraps the app's store: calls come from the List (`GraphListClient`, delta feed, refreshed every
  10 s on demand and every 20 s on the board); everything else is the app's own data.
- `Lists/CallListMap` finds columns by display name and maps rows both ways (see docs/call-list-trial.md for the table).
- Settings > Call log source (per computer, `%LOCALAPPDATA%\NekcaCrm\call-list.json`): site, List, client ID,
  tenant, permission, admin emails, Test connection. Switching needs a restart.
- Setup steps: [docs/call-list-trial.md](docs/call-list-trial.md).
- Dec 3: IT can't make the app registration yet; the default sign-in is Microsoft's "Microsoft Graph Command Line
  Tools" app with delegated Sites.ReadWrite.All (works because NEKCA allows user consent; Steve signed in Dec 3).
- Steve, Dec 3: List mode is a strict 1-to-1 wrapper on the List. The lanes are the List's own Call Status choices in
  the List's order and wording (`IListStatuses`); the logger offers the same choices; a note never changes the status;
  closing needs no note (the List doesn't require one). Departments, locations and staff come from the List too. The
  app's own lanes (In progress etc.), departments and locations are only for non-List mode.
- Steve, Dec 3: the List's choices (statuses, departments, locations) and site people are re-read every minute, so
  changes in Lists show without a restart. Anyone can reorder lanes with the ‹ › arrows on a lane header; the order is
  kept per computer in call-list.json (`LaneOrder` for List mode, `AppLaneOrder` otherwise; `Rules/LaneOrder`).
- Steve, Dec 3: "Asked for" holds any number of people (`Call.RequestedStaffIds`; `RequestedStaffId` is the first, for
  older code). On the List it's written to "NEKCA Staff Caller Requested" as a multi-person value when the column allows
  several, else the first person. The Department and Asked-for pickers show the last 5 picks first ("Recent"), kept per
  computer in call-list.json (`RecentDepartments`, `RecentStaff`; `Rules/Recent`).

## Contact groups (Dec 2026)

Steve, Dec 2: anyone can create a group and add contacts to it; a contact can be in any number of groups; the contact
list filters by group. Private groups maybe later.

- A contact group (`ContactGroup`) is a list, like "Winter coat drive". It never changes who can see a contact: that
  stays with departments (programs). Everyone sees every group, but only the members they could already see, and
  counts only include those.
- Anyone can create a group and add or remove contacts they can see. Only the person who made a group, or an admin, can
  rename or delete it; deleting removes the list, never the contacts. Names are unique ignoring case, 60 characters max.
- On the contact list: group chips filter the list; tick contacts and "Add to group" (typing a new name makes the
  group). On a contact: chips for its groups with × to take it out, and "+ Add to a group".

## Call extras in Azure SQL (Dec 4)

The phone log List can't get new columns, so the appointment and reminders on a call are kept in Azure SQL (follow-up
notes stay in the List's Follow Up Note, tagged `[Name - 12/04/26 3:15 PM {note}]`, newest first: Steve doesn't want
notes hidden in Azure), keyed by the phone log (site + List name) and the row's SharePoint item ID; the List stays the record
of the call. Own schema `calllog` in the same database as Fuel Intake (DEV for now), so calls, contacts and fuel
applications can be linked later. Details: docs/call-list-trial.md. This replaced the short-lived "extras List" (PR #76).

Next: contacts in SQL, then "Start fuel application" on a call or contact (creates the contact if needed, a draft Fuel
Intake client linked to it, prefilled, and opens Fuel Intake to it; the contact's timeline shows the application).

## Contacts in the shared client table (Dec 5)

Goal (Steve, Dec 4): one click from a call to a Fuel Intake application. Step 1 of 3.

- **One contacts table with a kind** (Steve: yes): contacts are `crm.Client` rows, the same table Fuel Intake keeps its
  clients in, with `Kind` (Client / Landlord / Vendor / Partner / Other), `Organization` and `crm.ClientStaffGroup`
  (programs). Fuel Intake owns the `crm` schema; those columns are its script 004 (fuel-intake-app PR #85). The CRM only
  reads and writes the rows.
- Contacts go there when Settings > Call log source has a call extras database (same database). The CRM never reads or
  writes SSNs, dates of birth or households: Fuel Intake asks for those on the application. Front desk sees every
  contact's name, phone and address (Steve: yes). Saves are written to `crm.AuditLog` ("CRM Create/Save contact").
  On DEV every contact the CRM makes is marked `IsTestData`.
- **Save caller as contact** (call panel): first lists saved contacts with the same phone or last name ("likely the
  same" when both match); "Link the call" picks one, or the caller is saved as a new contact. The link is
  `calllog.CallExtra.ContactId`; the phone log row is untouched. A call logged in the app for a saved caller is linked
  straight away. "Not this person" unlinks. Callers are no longer matched to contacts by phone number alone.
- Timeline, follow-ups and contact groups are still kept in the app's memory for now.
- If the database doesn't have Fuel Intake's update 4 yet, Settings > Test says so, and saving a contact explains it.
- Step 2 (fuel-intake-app PR 85): Fuel Intake opens `nekca-fuel-intake://client/{crm.Client id}`: the client's Crisis
  Fuel application, or a new one filled in from the client record.
- Step 3 (Dec 5): **Start fuel application** on a client's contact page and on a call linked to a client opens that link
  (Windows hands it to Fuel Intake). The contact page lists the client's applications from `crm.ProgramCase` with their
  status (`$.application.status` in the answers), case number and dates; read only, Fuel Intake owns them. Shown only
  when contacts are in the shared client table.

## Local data

- Settings and logs: `%LOCALAPPDATA%\NekcaCrm` (shared by all versions, outside the versioned folder NEKCA Apps
  manages). Logs never contain client data.
- WebView2 autofill is off, so the built-in browser never stores or suggests names, addresses or SSNs.

## Blockers and open questions

- ~~No Azure subscription yet~~ (out of date): Steve has a subscription. DEV: nekca-client-server / nekca_client
  (made-up data only). PROD: nekca-prod-server / nekca_crm_prod (Entra-only), Entra group "Fuel Intake staff" has
  db_datareader/db_datawriter. Nothing new is created in Azure without Steve's go-ahead.
- Call log users need database access too (for the call extras tables): add them to a group with
  db_datareader/db_datawriter on the database the call log uses.
- How many staff, and which programs besides Crisis Fuel will use it first?
- First step: move Fuel Intake onto the database, or design the agency-wide data model first? (Plan recommends
  designing the core model first, then moving Fuel Intake as the first program.)

## "I want to..." program actions, and light / dark mode (2026-12-05)

- Steve: anything specific to one program (like starting a fuel application) goes in an **"I want to..."** menu on
  calls and contacts, so more programs and apps can be added as they connect. Answers: show every action to everyone
  for now (role filtering maybe later); actions are built in (new ones ship with an update). Core:
  `Actions/ProgramActions.All` (add new entries there), grouped by program, this computer's recent picks first; an
  action that doesn't fit the contact is greyed out with the reason. `ProgramAction.OnlyForGroups` is ready for role
  filtering. Core actions (notes, status, follow-ups) stay ordinary buttons.
- Choosing several things uses the "+" pill picker (`Controls/PillPicker`), the standard in both apps.
- Light / dark: the header's ◐/☀/☾ button cycles follow Windows → light → dark, kept per computer (`theme.js`), same as
  Fuel Intake. Dark styles hang off `:root[data-theme="dark"]`, not the media query.

## Make contacts from past callers (2026-12-05)
Steve asked for a Settings tool to make contacts from the call log, possibly to build historical contacts in PROD.
- Settings > "Make contacts from past callers" (admins only). Dry run first: counts only, nothing changes. Then a
  "I checked the counts" box and "Make contacts". Core: `Contacts/CallerContacts.cs` (PlanAsync / RunAsync).
- One contact per phone number + last name (organization name for companies). Names that look like a business
  ("Co.", "Oil", "Fuel", "LLC"...) become Kind Other with the Organization set; one-word names become Other too.
- Callers who are likely the same as a saved contact (ContactMatching.LikelySame) get their calls linked, no new contact.
- Calls with no phone, no name or no department are skipped and counted. Calls already linked are skipped, so running
  again makes nothing new. The phone log List is only read; the link lives in the call extras database.
- Batches (Steve, Dec 5, 13,000 calls was too slow): "Callers to do this time" (default 200, newest callers first).
  Callers already done drop out, so each run carries on where the last stopped; "N older callers left" shows what's
  next. Cancel stops after the current caller and reports what was done.
- Progress (Steve, Dec 5): a bar with "N of M callers" and a percent under Dry run / Cancel, for both the dry run and
  Make contacts; a moving bar while the call log is still being read (no count yet).
- PROD: the CRM still only uses the DEV database, so the tool can't make PROD contacts yet. Running it against the real
  phone log List would copy real caller names into DEV, which the hard rules forbid. Use it on DEV only with a test List.
  Historical PROD contacts need the CRM switched on for PROD first (Steve's decision).

## Task board (Dec 2026)

Steve, Dec 5: track pieces of work through a flow and status, like a Jira board. Decided: for every program; one set of
lanes for everyone, filtered by program; everyone sees every task for now; subtasks yes; alerts in the app only for now
(notifications later); follow-ups stay a separate thing.

- A task (`Tasks/WorkTask`) has a title, details, program, any number of people (pill picker), due date, priority
  (Normal / High / Urgent), subtasks (each can be ticked off and be someone's), notes, and an optional link to a contact
  and the call it came from. Numbered from 1 ("#12").
- Lanes: To do, In progress, Waiting on someone, Done (`TaskLane`). Cards drag between lanes like calls (board.js); Done
  cards leave the board after 30 days but stay on their contact.
- Every change writes a line in the task's history ("Moved to Done", "Assigned to Sam Placeholder"), so who did what is
  always visible. Anyone can change a task; only whoever made it, or an admin, can delete it.
- "My tasks" (the default) = assigned to me, or a subtask of mine that isn't done (matched by id or email). The header
  shows how many of mine are due today or overdue, and a banner lists them on the other screens.
- "Make a task" is in the "I want to..." menu on calls and contacts: the new task form opens filled in and linked. A
  contact page lists its tasks.
- Stored in the `tasks` schema of the call extras database (Schema/002_tasks.sql, `SqlTaskStore`), DEV only, whether or
  not the call log is on the List. An admin presses "Set up the tables" in Settings, "Call extras database" box, once to
  add them. Without a database, tasks are kept in memory and the board says how to set one up.
