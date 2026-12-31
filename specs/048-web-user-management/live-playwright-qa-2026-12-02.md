# Team mode live Playwright QA

Tested December 2, 2026 on the installed AKML SQL web edition and engine **1.26.1202.1047** at `http://localhost:59416`. Playwright drove Chromium in separate browser contexts, with desktop, tablet, and narrow viewport samples at 1440, 768, and 375 CSS pixels. The shared connection targeted **Northwind** on SQL Server 16.00.1000. SQL writes used a disposable table, procedure, database role, and login restricted to those fixtures. Existing Northwind rows were outside the test scope.

## Bugs to fix

### QA-01 · High · Narrow admin tables push row actions off-screen

1. Sign in as an administrator and set the viewport to 375 × 812.
2. Open Administration → Users. Try to edit, disable, or reset a user using the row controls.
3. Repeat on Connections, Activity, and Backups with populated tables.

**Observed.** The Users table measures 756 px inside a 351 px content column. The rightmost columns and row actions extend past the viewport. The first Edit button starts at x=592, Who can use it starts at x=423, and the backup download starts at x=399. Users, Connections, Activity, and Backups rely on horizontal scrolling of the whole main pane, so the action controls start off-screen and the screen gives no table-level affordance.

**Acceptance check.** Use a responsive action layout or a clearly scrollable table region. Verify pointer, touch, and keyboard reachability at 375 and 768 px for Users, Connections, Activity, and Backups, with the existing desktop layout at 1440 px. [Users screenshot](../../artifacts/team-live/ux-users-375.png) · [Connections screenshot](../../artifacts/team-live/ux-connections-375.png) · [Activity screenshot](../../artifacts/team-live/ux-activity-375.png)

### QA-02 · High · Add role and Add connection dialogs let keyboard focus escape

1. In Administration → Roles, Tab to **Add role** and press Enter. Do the same for **Add connection** under Connections.
2. Inspect initial focus, Tab across all controls, then press Escape.

**Observed.** Both dialogs opened with focus still on the underlying Add button at 375 and 1440 px. Tab reached controls outside both dialogs. In the test sequence, Escape failed to dismiss Add connection, and Add role closed without restoring focus to its opener. Add user moved focus to Username, contained Tab, and restored the opener on Escape at both widths.

**Acceptance check.** Reuse the Add user focus behavior or equivalent dialog primitives. Assert initial focus, both Tab wrap directions, Escape dismissal, and focus restoration. Apply the same check to View role and Edit connection. [Add role screenshot](../../artifacts/team-live/ux-admin-role-editor-1440.png) · [Add connection screenshot](../../artifacts/team-live/ux-admin-connection-editor-1440.png)

### QA-03 · Medium · Administration refusal omits the missing permission

1. Create a delegated role with only **Review the audit log, history and private saved queries**. Sign in as that user and open Activity.
2. Navigate directly to `/admin/users`.
3. In a fresh browser, follow the same Users URL as a new Analyst and complete the temporary-password change.

**Observed.** The reviewer could open Activity and Shared folders. Users displayed only “This page is for administrators.” It omitted **Manage users**, dropped the permitted Administration side navigation, and offered no destination in the page body. After completing the first-sign-in notice, the Analyst also landed on this refusal screen and had to choose Editor from the global navigation.

**Acceptance check.** State the permission needed for this page and offer an in-page link to the Editor or an available administration page. During first sign-in, use an accessible fallback when the requested destination is outside the user's permissions. [Reviewer screenshot](../../artifacts/team-live/09-reviewer-users-route-denied.png) · [First-sign-in screenshot](../../artifacts/team-live/02-first-signin-admin-deep-link.png)

### QA-04 · Low · Add user stretches across the desktop viewport

1. At 1440 × 960, open Administration → Users → **Add user**.
2. Compare the dialog to **Add role** and **Add connection**.

**Observed.** The single-column Add user dialog spans 1408 px, almost the entire viewport, with a long scan from its labels to its action buttons. Add role measures 440 px and Add connection 560 px in the same test. The user dialog already has working keyboard focus behavior.

**Acceptance check.** Give Add user a form-sized maximum width, retain the 375 px layout, and keep its keyboard behavior. [Desktop screenshot](../../artifacts/team-live/ux-admin-user-editor-1440.png)

### QA-05 · Medium · Connection test omits write-capability warning for object-level SQL grants

1. Configure a Northwind shared connection with a SQL login allowed to write to a single disposable table.
2. Click **Test** in the connection editor. Give a Team role **Read only** and a write-capable role **Read and change data** on that connection.
3. As the write-capable user, update the disposable row and read back the new value.

**Observed.** Connection Test reported success with no write-capability note. The login had object-level write permissions and successfully updated the fixture through the normal Developer flow. The probe checks database-scope permissions. The Analyst's explicit read-only grant still correctly denied UPDATE.

**Acceptance check.** Report object-level write capability where it can be determined. If capability is unknown, state that explicitly. Verify the warning for a database-wide writer, an object-scoped writer, and a SQL login verified to be read only. [Connection test screenshot](../../artifacts/team-live/05-northwind-sql-login-test.png) · [Permission probe source](../../src/AkmlSql.Engine/Team/Connections/SharedConnectionResolver.cs)

## Resolution (December 2, 2026)

These fixes are in the working tree, not yet released. They were verified on Debug builds of the web app and engine in Chromium, using `tests/AkmlSql.Web.E2E.Tests/TeamAdminUxTests.cs` on an engine-served sandbox. They still need a live run on an installed build.

| Item | Fix | Verified by |
| --- | --- | --- |
| QA-01 | Below 1024 px, the Users, Roles, Connections, Shared folders, Activity and Backups tables show one labelled card per row. The row's buttons sit on the card's last line with 32 px touch targets (`.akml-table--stack` in `components/shell.css`). The Activity filters are labelled fields that fold to one column. At 1440 px the tables are unchanged. | At 375 and 768 px, every row action on Users, Connections, Activity and Backups is inside the viewport (first at x=21 at 375 px), with 0 px sideways scroll. The Edit button passes a pointer actionability check and takes keyboard focus. At 1440 px the tables still render as tables. axe reports 0 violations at 375 and 1440 px. |
| QA-02 | Add role, View role, Add connection, Edit connection, Who can use it, Add user, Delete user and the first-sign-in notice share `Shared/ModalDialog.razor`. On open, focus moves to the first field (Cancel for Delete). Tab and Shift+Tab stay inside the dialog, Escape closes it, and focus returns to the opener. | At 375 and 1440 px: initial focus, Shift+Tab wrap, Tab wrap, a 40-press Tab lap that never leaves the dialog, Escape, and focus restored to the opener. axe reports 0 violations with each dialog open. |
| QA-03 | The refusal names the page and its permission ("Users needs the **Manage users** permission, which your account does not have."). It keeps the Administration pages the user may open and links to the Editor and the first allowed page. A first sign-in on such a page opens the Editor and posts a notice explaining why. | A new Analyst following a Users link lands on `/editor` with the notice, and the welcome dialog's OK has focus. An Activity reviewer at `/admin/users` sees the permission named, Activity still listed, and the Editor link working. |
| QA-04 | Add user is 480 px wide, and `.akml-scrim > .akml-dialog` no longer lets `.akml-dialog-body` stretch a panel across the window. | 480 px wide at 1440 px, 343 px at 375 px, and Username keeps initial focus. |
| QA-05 | When the database-scope check says no, the probe checks `HAS_PERMS_BY_NAME` on each user table and view. The reply names the scope (`ConnectionTestDto.LoginWriteScope`). If the check fails or times out, the editor says the answer is unknown. A login with no write permission gets a "verified" note. | On the local SQL Server (localhost), with loginless users in a scratch database (since dropped): db_datawriter reads `database`, an UPDATE grant on one table reads `objects`, a schema INSERT grant reads `objects`, and db_datareader reads no write permission. |

Also fixed while measuring at 768 px: the status bar's "Live · no SQL" pill no longer wraps, and the account name no longer overlaps "Engine 1.26…".

## Verified workflows

| Area | Result |
| --- | --- |
| Enable Team and sign in | Setup refused mismatched passwords. Enabling disconnected the other browser and signed in the owner. The owner credentials worked in a fresh context. All six QA accounts completed the temporary-password change and first-sign-in notice. |
| Built-in roles | Administrator exposed 15 permissions, Developer 9, Analyst 2. The built-in role views were immutable. |
| Analyst and Read only | SELECT worked. UPDATE, procedure, schema, and administration statements were refused. A three-statement batch with UPDATE on line 3 showed that line in Messages and ran none of the statements. The results grid explained why it was read-only. |
| Developer and Read and change data | UPDATE persisted and a separate Analyst context read the new value. The fixture procedure returned 42. Schema and administration operations were denied by the grant. Attempting to switch to a database outside the Northwind allowlist was refused. |
| Administrator and Full access | The delegated administrator opened all eight Administration pages and ran a schema alteration and an object-specific permission change against the disposable fixture. A custom role with zero work permissions still could not run SELECT on a Full access connection. |
| Live role and grant changes | Adding the edit role while the direct connection grant was Read only still refused UPDATE. Upgrading the direct grant allowed UPDATE in the existing session and the results-grid Apply action persisted a new value. Downgrading blocked UPDATE immediately and the value stayed unchanged. Removing the grant disconnected the user, showed a removal notice, and removed the connection from the picker. |
| Delegated administration | Users, Roles, Connections, Activity, and Team policy delegates saw the pages allowed by their individual permissions. Each tested delegate could open Shared folders under the spec's any-administration-permission rule. Unrelated pages refused access. |
| Shared saved queries | Developer created a shared folder. Analyst saw the view reason, ran a linked Northwind query, and got a copy-to-My-queries explanation when saving was refused. Promoting the folder grant to Edit let the same Analyst save the query. |
| Feature visibility and publishing | Analyst and Developer saw AI. The custom Read-only user had no AI action. Developer used a personal Windows-authenticated Northwind connection to read 91 Customers. Analyst had no Add connection action. A delegated publisher published and removed a Team snippet. The Analyst saw the published copy as read-only. |
| Account administration and audit | Disable ended the active session and refused fresh sign-in. Enable restored sign-in. Sign out everywhere ended two browser sessions. Reset invalidated the old password and required choosing a new one. Five failed attempts locked a test account until the admin unlocked it. Activity filtering and CSV download worked. |
| Backup | The owner ran a manual backup and downloaded an 87,110-byte `.akmlbackup` file through the web interface. |

## Final state and coverage

Team mode is on with the new `admin` owner. The desktop credentials file holds the owner password and backup passphrase with access restricted to the Windows user. The test connection, six test accounts, four custom roles, shared test folder, and published snippet were removed. SQL Server verified removal of the fixture table, procedure, database role, database user, and login. Normal application audit and retention records remain.

The live pass covered Chromium on this computer over loopback. A physical LAN HTTPS check, other browser engines, external AI providers, and backup restore require separate verification.

## Evidence

The [Playwright observations](../../artifacts/team-live/results.jsonl) and linked screenshots are local artifacts. Password fields and temporary password text were masked in captures.
