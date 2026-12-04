# Call log on a Microsoft List (trial)

During the trial the call board reads and writes the phone log Microsoft List directly. The List is the only copy of the
calls: nothing is copied to the CRM's database, and anything changed in Lists shows on the board within 20 seconds.
Each person signs in with their own Microsoft account, so the CRM can only do what they could already do in Lists.

Test against a copy first ("Phone Log TEST", made-up calls only), then point Settings at the real List.

## 1. Make the test List

In Microsoft Lists: **New list > From existing list**, pick the phone log, name it **Phone Log TEST**. That copies the
columns, not the rows. Add a few made-up calls (555 phone numbers, fake names).

Best on the same site as the real phone log, so the trial uses the same permissions; a List in your OneDrive works for
testing on your own.

The **site address** is the part of the List's address before `/Lists/`, for example
`https://yourorg.sharepoint.com/sites/FrontDesk` or, for a OneDrive, `https://yourorg-my.sharepoint.com/personal/your_name_yourorg_org`.
A sharing link (`.../:l:/g/...`) is not a site address.

## 2. Choose how people sign in

**Microsoft's own sign-in app (no IT setup).** The default. NEKCA CRM signs in through Microsoft's "Microsoft Graph
Command Line Tools" app (the one Graph PowerShell uses), asking for delegated **Sites.ReadWrite.All**: read and write the
SharePoint sites the person can already open, nothing more. The first sign-in shows a Microsoft consent page. This only
works if NEKCA lets people approve that permission for themselves; if it doesn't, Test connection says an administrator
must approve it, and the trial waits for IT. It's a stopgap: NEKCA's own app registration (below) is the better long-term
setup, because IT can see and limit it to one site.

**NEKCA's own app registration (made by IT).** Follow the rest of this section, then pick that option in Settings.

### Register the app in Entra (once)

1. https://entra.microsoft.com > **Applications > App registrations > New registration**.
   - Name: **NEKCA CRM**
   - Supported account types: **Accounts in this organizational directory only**
   - Redirect URI: platform **Public client/native (mobile & desktop)**, value `http://localhost`
   - Register.
2. On the app's Overview page, copy the **Application (client) ID** and the **Directory (tenant) ID**.
3. **API permissions > Add a permission > Microsoft Graph > Delegated permissions**: add **Sites.Selected**
   (User.Read is already there). Then **Grant admin consent for NEKCA**.
4. Allow the app on the site that holds the List (Sites.Selected only works for sites it's been allowed on). In Windows
   PowerShell, no admin rights needed:

   ```powershell
   Install-Module Microsoft.Graph.Sites -Scope CurrentUser
   Connect-MgGraph -Scopes Sites.FullControl.All
   # the site address without https://, with a colon before and after the path:
   $site = Get-MgSite -SiteId "yourorg.sharepoint.com:/sites/FrontDesk:"
   New-MgSitePermission -SiteId $site.Id -BodyParameter @{
     roles = @("write")
     grantedToIdentities = @(@{ application = @{ id = "<Application (client) ID>"; displayName = "NEKCA CRM" } })
   }
   ```

   Do the same later for the real phone log's site if it's a different one.

Simpler but broader: give **Sites.ReadWrite.All** (delegated) instead of Sites.Selected and skip step 4. The app still
only reaches what the signed-in person can, but it isn't limited to one site. Pick the matching option in Settings.

## 3. Point the CRM at the List

1. In NEKCA CRM, choose an admin under "Using as", open **Settings > Call log source**.
2. Tick **Use a Microsoft List**, fill in the site address, the List name, the client ID and the tenant ID, and the
   permission you gave the app.
3. **Test connection**: a Microsoft sign-in opens the first time. It should say it found the call log columns and how
   many rows the List has.
4. **Save**, then close and reopen NEKCA CRM. The header now says "Signed in as …", and the board shows the List.

To go back, untick **Use a Microsoft List**, save and restart.

## How the board maps to the List

| Board | List |
|---|---|
| Attention needed | Call Status = Attention Needed, no Follow Up Note |
| In progress | Call Status = Attention Needed with a Follow Up Note (or an "In Progress" choice, if the List gets one) |
| Closed | Closed on First Contact / Closed on Follow Up |
| First note on a call | Follow Up Note + Followed Up By |
| Later notes | One line each in Additional Follow Up: `Dec 2 3:04 PM · Name: note` |
| Details typed when logging | Added to Reason for Call after a dash (the List has no details column) |
| Departments, service locations | The List's choices (edit them in the List) |
| Caller | Name of Caller / Caller Phone Number / Town of Caller; shown as a saved contact when the number matches one |

Columns are found by the names people see, so a copy of the List works without setup. Needed: Call Date and Time,
Department, Name of Caller, Caller Phone Number, Reason for Call, Call Status. The rest are used when present.

## Not yet

- Alerts to the staff member the caller asked for (the Power Automate flow keeps running meanwhile).
- Calls on a contact's timeline (List mode shows them on the board and in the call panel only).
- Settings are per computer; a team-wide setting can come with the rollout.

## Appointments (Dec 3)

The List has no date column for appointments, so the app keeps one per call as a single line at the top of
**Additional Follow Up**, for example:

    [APPT 2026-12-05 10:00 60m | North | with Lee Sample, Pat Example]

The time is local (Vermont) wall-clock time. The app reads that line as the call's appointment and leaves it out of the
notes, and keeps it when notes are added; setting or removing the appointment changes only that line. People editing
the field in Lists should leave the line as it is (or delete it to remove the appointment).
"Create in Teams" opens a new Teams meeting filled in from the appointment and the call (msteams: link); nothing is
sent until it's saved in Teams.

## Faster start (Dec 3)

On start the app first asks the List only for rows created in the last month (`$filter=fields/Created ge …`), shows
them, and reads the whole List in the background ("Last month loaded · getting older calls…" in the top bar). SharePoint
answers that filter for Lists under 5,000 rows, or for bigger ones when **Created** is indexed (List settings >
Indexed columns > Create a new index > Created). If it can't, the app reads everything first, as before.

## Reminders (Dec 4)

"🔔 Remind me" on a call sets a reminder for yourself (quick times or any time, plus an optional "what to check").
NEKCA's phone log has **Additional Follow Up** as a single line of text (255 characters) and the column can't be
changed, so reminders are kept **on this computer**, in `call-list.json` under the app's folder, by List row and
person. They are personal: other people don't see them, and they don't follow you to another computer.

While the call is open, a reminder keeps it on your board whatever its age, with a 🔔 on the card. Once it's due, the
card is outlined, it comes first in its lane, and a banner on every page says so ("Show them" opens your reminders).
"✓ Done" removes it; "Later" moves it. Closing the call ends the reminder.

Older `[REMIND yyyy-MM-dd HH:mm | Name | note]` lines in a multi-line Additional Follow Up are still read.

## One-line Additional Follow Up (Dec 4)

When **Additional Follow Up** is a single line of text, the appointment and the later follow-up notes share that line,
separated by ` ¦ `, for example:

    [APPT 2026-12-05 10:00 60m | North] ¦ Called back, left message ¦ Spoke with caller

If a note or appointment would take it past the column's limit (255 characters), the app says the column is full and
saves nothing; shorten what's there in Lists. Line breaks typed in Lists are read as separators too.

## Follow-up notes in Follow Up Note (Dec 4)

Every note goes at the top of the phone log's **Follow Up Note** (multiple lines of text, append off), newest first, one
per line, and **Followed Up By** is set:

    [Sevren Brewer - 12/04/26 3:15 PM {Called back, left a message}]
    [Pat Example - 12/04/26 9:05 AM {Left a voicemail}]

So everyone sees every note in Lists too. Text in the column that isn't in this form (typed in Lists, or written before
this) is shown as the oldest note. Tags typed by hand are read too (the time is optional). Older note lines in
Additional Follow Up are still shown. If Follow Up Note were a single line of text, notes would be separated by spaces
and the app says when it's full (255 characters).

## Call extras database (Dec 4)

The phone log's columns can't be changed, so the appointment and reminders are kept in Azure SQL (notes stay in the
phone log, above; notes saved in the database before that are still shown): **Settings > Call log source > Call extras database** (server + database; DEV,
nekca-client-server / nekca_client, for now). The phone log stays the record of the call itself.

- Tables in their own schema, `calllog` (with `calllog.SchemaVersion`, separate from Fuel Intake's `crm.*` scripts in the
  same database): `CallExtra` (one row per phone log row: CallNumber, a ContactId for later, the appointment, ModifiedAt,
  a rowversion for change tracking), `CallNote` (one row per note), `CallReminder` (one per person per call).
- Each call is keyed by the phone log (`CallListSettings.PhoneLogKey`: site + List name, lower case, so the TEST List and
  the real one never mix) and the phone log row's SharePoint item ID.
- Appointments and reminders go to the database; reminders are shared
  (they follow you to any computer and others see them). An older `[APPT …]`/`[REMIND …]` line in the phone log, or a
  reminder kept on the computer, is taken out when it's replaced.
- Each person signs in with their own Microsoft account ("Active Directory Interactive", remembered like Fuel Intake's,
  through Azure.Identity's default app; the Graph Command Line Tools app can't get Azure SQL tokens, AADSTS65002). Anyone
  using the call log needs db_datareader/db_datawriter on the database (add them to the group that has it).
- "Set up the tables" (admins) runs `src/NekcaCrm.SqlStore/Schema/*.sql`; it needs permission to change the database.
- A paused (serverless) database is waited out for up to 90 seconds. If the database can't be reached, the board keeps
  working, the sync status says so, and saving a later note, appointment or reminder explains what's wrong.
- The app refuses a PROD server or database for call extras for now.
- Tests: Core with `InMemoryCallExtrasStore`; `tests/NekcaCrm.SqlStore.Tests` against a SQL Server container in CI
  (`NEKCACRM_TEST_SQL`). DevHost: `NEKCA_CRM_FAKE_EXTRAS=1` (in memory).
