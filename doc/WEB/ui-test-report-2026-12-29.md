# UX and UI test of PR #262 on the installed build (2026-12-29)

**PR:** [#262 Add Team mode to the SQL web edition](https://github.com/mohamedkhamis/AKML-SQL/pull/262), tested at commit `7a4b1fcc`.
**Build:** 1.26.1210.1155, the version installed on this machine on 29 December (web edition, engine and SSMS 22 extension).
**Database:** `localhost`, SQL Server 2019. Northwind was only read; test tables were made in Northwind_AutoTest and dropped.

## State after the fixes (2026-12-31)

**All 207 issues are fixed**, and so is the settings question you decided: a browser now saves only the setting that changed. The fixes are in the commit that adds this report.

| | High | Medium | Low | Total |
| --- | --- | --- | --- | --- |
| Fixed | 12 | 84 | 111 | **207** |

- Each issue in section 4 has a line **Now** that says what the product does since the fix. 37 of these lines also name something small that is left. The rest of each issue describes the build of 29 December.
- 120 more problems turned up during the work and are fixed too: [section 9](#also-fixed).
- Some fixes had more than one good answer. [Section 10](#choices) says which one is in the build and what the other would be.
- The issues left over from earlier rounds ([section 5](#earlier)) have a new last column.
- **Tested again:** all test suites ran: 19,281 tests passed (18,695 .NET, 586 JavaScript) and 12 were skipped. After that complete round only the suggestions in SSMS changed, and the whole SSMS suite ran again on the final code. Three tests first failed next to other tests and passed alone; two of these share the clipboard with the Windows clipboard history. The speed test of suggestions and formatting had no stored numbers on this computer, so it recorded new ones and compared nothing; the fixes do not change the code that it measures. In the whole browser suite 242 of 256 tests passed (2 of them after the last correction, RT-32), 10 were skipped, and 4 fail on this computer because its Northwind has no `Fax`, `CustOrderHist` and `Invoices`. The Team mode browser tests, the testers' own scripts and the upgrade of a Team browser and a classic browser ran once more on the files of the first new setup; the web edition and the engine have not changed since.
- **Installed on this machine:** version 1.26.1231.0848 replaced 1.26.1210.1155 on 31 December. Hosting, accounts, Team data and settings are as before. On the installed files the Team mode browser tests passed again (44 passed, 1 skipped, with their own data), and SSMS 22 was checked live: suggestions, Format Document and a query on this version, AI agents, SQL History and the dark theme on the build of 40 minutes before, which differs only in the suggestions.

## 1. Summary

*This summary describes 29 December, before the fixes.* **The PR was not ready to merge.** The main flows worked: signing in, roles, shared connections, saved queries, backups and nearly all earlier fixes. But there were 12 High issues, and most of them lost or damaged a user's work without saying so.

| | High | Medium | Low | Total |
| --- | --- | --- | --- | --- |
| Issues | 12 | 84 | 111 | **207** |

- 168 issues are new in this PR. 37 were there before it and are marked so. The other 2 are older texts or layouts that the new AI templates now run into.
- Almost every issue was seen in the running product by a second tester, or in a second run. 4 come only from reading the code and say so.
- Four more reports work as designed. One of them needed your decision, which you made on 30 December: [a second browser could put back older settings](#as-designed).
- Your installed web edition and its Team data were not used for testing. The tests ran on a copy of the same installed files with its own accounts. SSMS 22 was tested live, with its own empty settings folder.
- Nothing was fixed that day, and nothing was committed or posted to GitHub.

**High** means that work is lost, a main task is blocked, or the screen says something false that has consequences. **Medium** is a clear problem with a way around it. **Low** is polish or a rare case.

## 2. Fix these first

All High issues, in the order of the screens. The two that destroy stored data without any message are [GR-2](#gr-2) and [GR-4](#gr-4); both were there before this PR.

| Issue | What went wrong | New in this PR | Now |
| --- | --- | --- | --- |
| [SI-1](#si-1) | Signing out with unsaved grid edits loses them, even when you choose "Keep editing" | yes | fixed |
| [SI-2](#si-2) | Turning on Team mode makes your open query tabs, unsaved SQL and AI agents disappear without a warning | yes | fixed |
| [SI-3](#si-3) | Removing the engine row in Settings &gt; Connections and signing in again loses every unsaved query tab | yes | fixed |
| [CN-1](#cn-1) | A tab can switch to another shared connection while its query runs, and the old server's rows can then be saved to the new one | yes | fixed |
| [GR-1](#gr-1) | Re-execute in History runs the query on whatever database is open now, not on the one it ran on | no | fixed |
| [GR-2](#gr-2) | Editing a text cell that holds line breaks silently joins its lines, and Apply saves the joined text | no | fixed |
| [GR-3](#gr-3) | Editing a datetime cell is refused as "changed by someone else" when the stored time ends in 3 or 7 ms, and it can never be saved | yes | fixed |
| [GR-4](#gr-4) | Editing a long nvarchar(max) cell saves the text "[text 70000 chars]" over the real value | no | fixed |
| [SN-1](#sn-1) | In Team mode, a snippet with a shortcode you already use replaces your other snippet for good, although the page says "Saving keeps both" | yes | fixed |
| [AD-1](#ad-1) | On the Security page, a second change is not saved, and nothing says so | yes | fixed |
| [AD-2](#ad-2) | "Require password change" says "at the next sign-in" but locks the person out at once, with wrong messages | yes | fixed |
| [AD-3](#ad-3) | A new backup passphrase is typed once, hidden and unchecked, so one typing mistake makes later backups unusable | yes | fixed |

## 3. One fix, several issues

Many issues share a cause. Fixing the cause is less work than fixing each issue.

| Shared cause | Suggested fix | Issues it closes or reduces |
| --- | --- | --- |
| In Team mode a snippet is stored in a file named after its shortcode, so two snippets with one shortcode share a file, and a renamed one leaves its old file behind | Name the file after the snippet's id, and remove the old file on rename | [SN-1](#sn-1), [SN-2](#sn-2), [SN-3](#sn-3), [SN-5](#sn-5) |
| The grid decides a column's type from the .NET type, so `datetime`, `text`, `xml` and long `varchar` are compared wrongly before saving | Use the SQL type name the grid already sends | [GR-3](#gr-3), [GR-5](#gr-5), [GR-11](#gr-11) |
| Table rows have no `@key`, so after a row disappears the same button belongs to the next row | Add `@key` to the rows, and ignore a second click while the first one runs | [LQ-3](#lq-3), [AD-12](#ad-12), [LQ-26](#lq-26), [AD-46](#ad-46) |
| "Someone else changed this" never loads the new version, so its advice does not work | Read the list again when the conflict arrives and when the dialog closes | [AD-9](#ad-9), [AD-10](#ad-10), [AD-11](#ad-11), [CN-3](#cn-3), [CN-13](#cn-13) |
| A button that has the focus is disabled or removed while its request runs, so the keyboard loses its place | Use `aria-disabled` and return early in the handler, as the dialogs already do | [AD-26](#ad-26), [AI-10](#ai-10), [SI-19](#si-19), [LQ-35](#lq-35) |
| Three saved-query dialogs do not use the shared focus handling | `stashFocus` and `trapTab` on open, `restoreFocus` on close | [LQ-5](#lq-5) |
| Turning Team mode on or off, or removing the engine row, switches to another browser database without carrying the open tabs over | Move or offer the open tabs, and say so before the switch | [SI-2](#si-2), [SI-3](#si-3), [SI-22](#si-22) |
| The reason for a lost connection or a lost session is shown for four seconds, or is the wrong one | Keep the message until it is closed, and give each reason its own words | [CN-5](#cn-5), [AD-17](#ad-17), [AD-22](#ad-22), [SI-13](#si-13), [AD-2](#ad-2) |
| "Nothing here" is shown before the list has loaded or when it could not be read | Tell "loading", "failed" and "empty" apart | [AD-50](#ad-50), [AD-6](#ad-6), [AD-51](#ad-51), [LQ-2](#lq-2) |
| High contrast changes the fill on hover or selection but not the text colour | Add the text colour to the same two rules | [AI-2](#ai-2), [LQ-17](#lq-17) |

## 4. All issues

Each area starts with its most serious issues. "Checked" says how an issue was confirmed. File paths and line numbers refer to that commit, `7a4b1fcc`, the head of the PR on 29 December. Screenshots are in `.playwright-mcp/dec29/`, which stays on this machine (git ignores it). Names such as dev, analyst or owner are test accounts.

| Area | High | Medium | Low | Fixed |
| --- | --- | --- | --- | --- |
| [SI: Turning Team mode on, sign-in and account](#si) | 3 | 6 | 15 | 24 of 24 |
| [CN: Connections, reconnecting and query tabs](#cn) | 1 | 11 | 9 | 21 of 21 |
| [GR: Running queries, results grid and History](#gr) | 4 | 6 | 7 | 17 of 17 |
| [LQ: Saved queries](#lq) | 0 | 18 | 21 | 39 of 39 |
| [SN: Snippets, format styles and synced settings](#sn) | 1 | 5 | 1 | 7 of 7 |
| [AD: Administration](#ad) | 3 | 24 | 30 | 57 of 57 |
| [AI: AI assistance in the browser](#ai) | 0 | 10 | 13 | 23 of 23 |
| [SS: SSMS 22: AI agents in Options](#ss) | 0 | 3 | 6 | 9 of 9 |
| [VA: Look, words and accessibility across screens](#va) | 0 | 1 | 9 | 10 of 10 |

<a id="si"></a>
### SI: Turning Team mode on, sign-in and account

<a id="si-1"></a>
#### SI-1 (High) Signing out with unsaved grid edits loses them, even when you choose "Keep editing"

- **Now:** Fixed. Sign out first asks about grid changes you have not applied, while you are still signed in. "Keep editing" leaves the grid and the changes as they were; "Discard and sign out" ends the session. **Left:** When an administrator ends your session, or it expires, grid changes you have not applied are still lost.
- **Where:** Editor &gt; account menu &gt; Sign out, light, 1440x900, dev (Developer) on a shared Full connection.
- **Steps:** (1) Sign in as dev and connect to "AutoTest sandbox" (2) Run a SELECT on a table with a primary key and change one cell; the apply bar says "1 pending change" (3) Open the account menu in the status bar and choose Sign out. (4) In "Discard 1 pending edit?" press Keep editing. (5) Sign in again as dev.
- **Expected:** The question comes while the session is still open, and Keep editing leaves the person in the grid with the edit.
- **What happens:** The sign-in page is already shown behind the question. Keep editing closes the dialog and leaves only the sign-in page. After signing in there is no grid and no pending edit.
- **Measured:** 1 pending edit, 0 left after Keep editing.
- **Cause:** src/AkmlSql.Web/Services/ITeamAccount.cs:200-216: SignOutAsync sends SignOutRequest and clears the sign-in, and only then Reload() raises the navigation check in src/AkmlSql.Web/Pages/Editor.razor:56 and :1658. Nothing asks before the request. AccountMenu.razor calls SignOutAsync directly.
- **Suggested fix:** Ask about pending edits in the account menu (both sign-out items) before SignOutAsync sends anything, and skip the navigation question for the reload that follows.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/44-signout-pending.png](../../.playwright-mcp/dec29/first-run/44-signout-pending.png)

<a id="si-2"></a>
#### SI-2 (High) Turning on Team mode makes your open query tabs, unsaved SQL and AI agents disappear without a warning

- **Now:** Fixed. The first sign-in lists your open query tabs by name and offers to bring them, with their unsaved text, into your workspace. The turn-on form and this question both say that AI agents stay behind and are there again when Team mode is off. **Left:** The tabs arrive without a connection, and after "Import" or "Don't import" the question does not come again in that browser.
- **Where:** Settings &gt; Team mode &gt; Turn on Team mode, then Editor, light, 1440x900, owner of a classic server.
- **Steps:** (1) On a classic server open two query tabs with unsaved SQL and add an AI agent with a key. (2) Go to Settings &gt; Team mode, fill in the form and press Turn on Team mode. (3) Answer the import dialog (Import or Not now) (4) Open the Editor, then Settings &gt; AI assistance.
- **Expected:** The form, or the import dialog, says what does not come along (open tabs, AI agents and keys) and offers to bring or save it.
- **What happens:** The editor shows one empty SQLQuery1 and there are no AI agents. The form warns only about other browsers and running statements; the import dialog lists settings, styles, snippets and connections. The text still exists in this browser's old database and comes back only when Team mode is turned off again.
- **Measured:** Tabs with unsaved text 2 -&gt; 0 (one empty tab); AI agents 1 -&gt; 0.
- **Cause:** src/AkmlSql.Web/Services/ILegacyImport.cs:38-47 reads only styles, snippets, connections and settings from the shared database, never the editorTabs or aiKeys stores. src/AkmlSql.Web/Shared/Settings/TeamModeSection.razor:43 (the warning) and LegacyImportDialog.razor:14-16 do not mention them.
- **Suggested fix:** Copy the open tabs in the import. At the least, add one sentence to the warning: "Open query tabs and AI agents in this browser are not moved. Save your queries first."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/90-after-tab.png](../../.playwright-mcp/dec29/first-run/90-after-tab.png)

<a id="si-3"></a>
#### SI-3 (High) Removing the engine row in Settings &gt; Connections and signing in again loses every unsaved query tab

- **Now:** Fixed. An AKML server you removed is recognised by its address when the page finds it again or you add it again, so your tabs, layout and AI agents return with the sign-in. The question before removing says so. **Left:** Tabs that were already lost this way stay lost.
- **Where:** /settings/connections &gt; Remove... on 'This computer', light theme, 1440x900, Team mode, any account (tested as dev2)
- **Steps:** (1) Sign in, type text in two query tabs. (2) Settings &gt; Connections &gt; Remove... on the engine this page uses, confirm. (3) Reload: the sign-in page appears; sign in with the same account. (4) Open the Editor.
- **Expected:** The two tabs are back (the page finds the same server by itself), or the question says that this browser's tabs, layout and AI agents for the account go with the row.
- **What happens:** One empty SQLQuery1. The question only says 'It stays connected until you close or reload it; after that, add the engine again to use it.' The old browser database is still on disk but no account can reach it any more, and 'Sign out and remove this browser's data' cannot delete it.
- **Measured:** User databases before: 1; after: 2 (old u.202567c9..., new u.fb8a05eb...)
- **Cause:** src/AkmlSql.Web/Services/IBrowserUserData.cs:136-140 names the user database after SHA-256(engine record id + '/' + user id); removing the row drops the id and src/AkmlSql.Web/Services/IEngineAutoConnect.cs:314-317 makes a new record with a new id for the same server.
- **Suggested fix:** Key the user database (or the new record's id) by the server's own identity or host:port instead of the random record id, or refuse Remove for the engine that serves the page.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/22-engine-removed-tabs-gone.png](../../.playwright-mcp/dec29/resilience/22-engine-removed-tabs-gone.png)

<a id="si-4"></a>
#### SI-4 (Medium) If the import at first sign-in fails once, "Not now" no longer works, and one refused snippet blocks the rest for good

- **Now:** Fixed. A snippet that the server refuses is skipped and named with the reason, and everything else is imported. "Don't import" ends the question for good, also after an import that stopped half way; "Ask me later" or Escape leaves it for the next time.
- **Steps:** (1) In classic mode import an .akmlsnippet file with shortcode a/b on the Snippets page (status "Imported 'a/b'."). Also have a few normal snippets and one saved connection. (2) Turn Team mode on, sign in from that browser and choose Import. (3) Press Import again. Then press Not now, reload the page, and sign out and in again. (4) Without a bad snippet: choose Import and let the connection to the server drop while the button says "Importing…". When the page is back press Not now, type in the editor, and let the connection drop for a second.
- **Expected:** A snippet that cannot be taken over is counted as skipped and the rest is imported. "Not now" ends the question, as it does when nothing failed.
- **What happens:** The dialog says "The import could not finish. The original data is kept." It does not say which item failed or why. Import again gives the same. Not now closes the dialog, but it is open again after each reload and after signing out and in. After a connection loss it also opened over the editor while text was being written, without a reload.
- **Cause:** src/AkmlSql.Web/Services/ILegacyImport.cs:114.
- **Suggested fix:** Count an item the engine refuses as skipped and continue; stop only when the link is lost. Let Declined replace a pending claim that belongs to the same user and user database, and keep refusing it over another account's claim.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/4-d1-3-drop-again.png](../../.playwright-mcp/dec29/xsnip/4-d1-3-drop-again.png)

<a id="si-5"></a>
#### SI-5 (Medium) At the forced password change, an empty "Current password" counts as a wrong one and can lock the new account

- **Now:** Fixed. An empty box is no longer sent: the page says "Enter your current password.", marks that box and puts the cursor in it. It does not count as a failed attempt.
- **Where:** Change password page after the first sign-in, light, 1440x900, new user with a temporary password.
- **Steps:** (1) Sign in with the temporary password. (2) Skip Current password, fill in New password and Confirm. (3) Press Enter five times (each answer puts the focus in New password) (4) Now type the correct temporary password and submit.
- **Expected:** The page says "Enter your current password", puts the focus there, and an empty box is not a failed attempt.
- **What happens:** Every submit answers "The current password is not correct." with the focus in New password. After five, even the right password gives "Too many wrong passwords. Wait a few minutes and try again." The administrator sees "Locked until 18:35 UTC" and has to press Unlock.
- **Also:** After any wrong current password the cursor is in "New password", so what you type next is added to the new password, hidden behind dots.
- **Measured:** 5 empty submits = 15 minutes locked.
- **Cause:** src/AkmlSql.Web/Pages/ChangePassword.razor:130-150: SubmitAsync does not check an empty _current, and :148 focuses _newBox whenever Problems is not empty; the engine returns the wrong-current text inside Problems. src/AkmlSql.Engine/Team/Accounts/AccountStore.cs:286-290 counts an empty value as a wrong password.
- **Suggested fix:** In SubmitAsync refuse an empty current password on the page with its own sentence, and focus _currentBox when the problem is about the current password.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/31-skip-current.png](../../.playwright-mcp/dec29/first-run/31-skip-current.png)

<a id="si-6"></a>
#### SI-6 (Medium) "Your sessions" calls every browser "Web edition", so nobody can tell which session to end

- **Now:** Fixed. Each session carries its browser and system, for example Edge on Windows. Ending a session and "Sign out everywhere else" say which sessions they end, ask first, and a message confirms the result. **Left:** Sessions that started before the update keep the name "Web edition" until they end.
- **Where:** /settings/account &gt; Your sessions, light, 1440x900, dev and dev2.
- **Steps:** (1) Sign in as the same person in two or three browsers. (2) Open Settings &gt; Account and look for the session that is not yours. (3) Press End on a row, then Sign out everywhere else.
- **Expected:** The Browser column names the browser and system (for example "Edge on Windows"), End says which session it ends, and a message confirms the result.
- **What happens:** Every web session reads "Web edition", so sessions of different browsers look the same. (The test browsers also shared one address, because they ran on one computer.) End and Sign out everywhere else act at once, with no question and no message. The buttons are all just "End" to a screen reader. After End the focus lands on the next row's End, and after Sign out everywhere else on the page body. The administrator's version of the same action does ask and confirm.
- **Measured:** 4 of 4 web sessions with the same browser name.
- **Cause:** src/AkmlSql.Web/Services/ITeamAccount.cs:161 sends the constant BrowserLabel = "Web edition". src/AkmlSql.Web/Shared/Settings/AccountSection.razor:51-52, :62 and EndAsync set a message only on failure.
- **Suggested fix:** Build BrowserLabel from the user agent (browser + system). Add aria-label "End the session on {browser}, signed in {time}", and a success message as on Administration &gt; Users.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/97-sessions.png](../../.playwright-mcp/dec29/first-run/97-sessions.png)

<a id="si-7"></a>
#### SI-7 (Medium) After a password change, the list still shows the other sessions that were just signed out

- **Now:** Fixed. The list is read again after a password change and shows only the session you are in.
- **Where:** /settings/account &gt; Change password…, light, 1440x900, dev.
- **Steps:** (1) Sign in as dev in several browsers. (2) In one of them open Settings &gt; Account &gt; Change password… and change the password. (3) Look at Your sessions under the message.
- **Expected:** The list refreshes and shows only this session.
- **What happens:** The list keeps the ended sessions, each with an End button, because it is loaded only when the page opens and after End. Someone who changed the password because of a strange session still sees it there.
- **Measured:** 12 rows with 11 End buttons right after "Your other sessions were signed out."
- **Cause:** src/AkmlSql.Web/Shared/Settings/AccountSection.razor:24 embeds ChangePassword with no callback; LoadAsync runs only on first load and after End.
- **Suggested fix:** Give ChangePassword an OnChanged callback and call LoadAsync from it.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/41-stale-sessions.png](../../.playwright-mcp/dec29/first-run/41-stale-sessions.png)

<a id="si-8"></a>
#### SI-8 (Medium) "Sign out and remove this browser's data" does not say that it deletes your AI agents and their API keys

- **Now:** Fixed. The question names first what is deleted for good: query tabs with unsaved SQL, AI agents with their API keys, AI settings, AI chats and the layout. Then it lists what stays on the AKML server.
- **Where:** Account menu &gt; Sign out and remove this browser's data, light, 1440x900, dev2.
- **Steps:** (1) Sign in and add an AI agent with an API key in Settings &gt; AI assistance. (2) Account menu &gt; Sign out and remove this browser's data, and confirm. (3) Sign in again and open Settings &gt; AI assistance.
- **Expected:** The question names what cannot be fetched back: AI agents with their keys, and unsaved query tabs.
- **What happens:** The question says "Sign out and remove your tabs, layout, settings and cached schema from this browser? Your saved queries and history stay on the AKML server." The agent and its key are gone after signing in again.
- **Measured:** AI agents 1 -&gt; 0.
- **Cause:** src/AkmlSql.Web/Shared/AccountMenu.razor:182 (the text). src/AkmlSql.Web/Services/IBrowserUserData.cs:270 deletes the person's whole database, aiKeys store included.
- **Suggested fix:** Add to the question: "Your AI agents and their API keys, and SQL you have not saved, are deleted for good."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/45-dialog.png](../../.playwright-mcp/dec29/first-run/45-dialog.png)

<a id="si-9"></a>
#### SI-9 (Medium) The "Turn on Team mode" form shows no rules, reports errors one round at a time and does not say which field is wrong

- **Now:** Fixed. The rules stand beside the boxes and are ticked off while you type. One press names every problem at its own box, and the cursor goes to the first one. **Left:** A password that is too common is named only at the next press when the passwords or the passphrases also differ.
- **Where:** /settings/team &gt; Turn on Team mode, light, 1440x900, owner of a classic server.
- **Steps:** (1) Open Settings &gt; Team mode on a classic server. (2) Press Turn on Team mode with everything empty. (3) Fix the password; enter the username "my boss" and the passphrase "abc"; press again. (4) Fix the passphrase; press again.
- **Expected:** The rules stand beside the fields, as on the change-password page. One press lists every problem with its field, and the focus goes to the first wrong field.
- **What happens:** Round 1 says "Use at least 12 characters." without a field name and does not mention the empty username. Round 2 reports only the passphrase although the username is wrong too. Round 3 is the first time the username is reported. After each refusal the focus is on the page body.
- **Measured:** 3 presses to learn about 3 problems.
- **Cause:** src/AkmlSql.Engine/Team/TeamModeService.cs:397-415: SetUpOwner returns the password and passphrase problems before Accounts.Update checks the username. src/AkmlSql.Web/Shared/Settings/TeamModeSection.razor:23-48 and :83-101: no hints, no field names, no focus handling.
- **Suggested fix:** Check the username together with the other two in SetUpOwner, start each problem with its field name, reuse the live rule list of ChangePassword.razor, and focus the first wrong field.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/90-round2.png](../../.playwright-mcp/dec29/first-run/90-round2.png)

<a id="si-10"></a>
#### SI-10 (Low) The import question says "1 snippets" and lists kinds with nothing to import, such as "0 styles"

- **Now:** Fixed. The question lists only the kinds that have something to import, and says "1 snippet" or "2 snippets".
- **Where:** The import question after signing in to a Team server.
- **Steps:** (1) Sign in to a Team server in a browser that holds one classic snippet.
- **Expected:** "1 snippet", and only the kinds that have something to import.
- **What happens:** The list reads "0 styles", "1 snippets" and so on.
- **Cause:** src/AkmlSql.Web/Shared/LegacyImportDialog.razor:15.
- **Suggested fix:** Leave out the kinds with 0, and use the singular for 1.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/99-import-offer.png](../../.playwright-mcp/dec29/first-run/99-import-offer.png)

<a id="si-11"></a>
#### SI-11 (Low) Right after turning Team mode on, the only action offered is "Turn off Team mode", with no confirmation or next step

- **Now:** Fixed. The page shows "Next steps": a link to add users while the owner is the only one, and a link to share a connection while none is shared. Turning Team mode off stands below that.
- **Where:** /admin/team-mode straight after enabling, light, 1440x900, new Team owner.
- **Steps:** (1) Turn on Team mode in Settings &gt; Team mode. (2) Answer the import dialog.
- **Expected:** "Team mode is on. Next: add users, share a connection", with links to Administration &gt; Users and Connections.
- **What happens:** Administration &gt; Team mode opens, and its main panel offers only "Turn off Team mode". There is no confirmation that Team mode is on now and no hint to add people and connections next. The page does state that Team mode is on, and the menu on the left lists Users and Connections, so the way on can be found.
- **Measured:** 0 links to Users or Connections in the main area.
- **Cause:** src/AkmlSql.Web/Pages/Settings.razor:130-133 redirects settings/team to admin/team-mode after the reload; src/AkmlSql.Web/Pages/Admin/AdminTeamMode.razor:16-48 holds only the facts and the turn-off form.
- **Suggested fix:** On AdminTeamMode show a "Next steps" block with links to Users and Connections above the turn-off part, at least while the owner is the only user.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/90-landed.png](../../.playwright-mcp/dec29/first-run/90-landed.png)

<a id="si-12"></a>
#### SI-12 (Low) When Team mode goes on, browsers that were already in use turn into a bare sign-in page with no explanation

- **Now:** Fixed. In a browser that was in use before, the sign-in page says that Team mode was turned on for this server and, if you have no account yet, to "ask your administrator for a username and password". The sentence stays, also after a reload, until somebody signs in there.
- **Where:** Any open page in another browser, light, 1440x900, classic user of the same server.
- **Steps:** (1) Open the classic web edition in browsers A and B. (2) Turn on Team mode in A. (3) Look at B, then reload it.
- **Expected:** "Team mode was turned on for this server. Ask your administrator for an account."
- **What happens:** B becomes "Sign in to AKML SQL" with empty fields and no reason, also after a reload. The person never had an account, so they cannot know what to type. The administrator gets the same bare page when their own page is reloaded while the button says "Turning on…".
- **Cause:** src/AkmlSql.Web/Services/ITeamAccount.cs:126-129: "Sign in to continue." is filtered out and nothing replaces it. src/AkmlSql.Engine/Handlers/Handshake/HandshakeHandler.cs:131 sends that same text for a browser that had only a pairing.
- **Suggested fix:** When the browser's engine record was a classic pairing (no TeamAuthRecord user), show "This server now uses accounts. Ask your administrator for a username and password."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/14-other-browser.png](../../.playwright-mcp/dec29/first-run/14-other-browser.png)

<a id="si-13"></a>
#### SI-13 (Low) After an administrator's reset, the person is told only that "the password was changed", and their own password fails

- **Now:** Fixed. The sign-in page says that an administrator reset your password and adds "Ask them for the temporary password and sign in with it." The sentence is still there after a reload, until you sign in.
- **Where:** Sign-in page after an administrator reset, light, 1440x900, member.
- **Steps:** (1) Member is signed in. (2) Administrator presses Reset password… for them on Administration &gt; Users. (3) Member's page returns to sign-in; the member types their usual password.
- **Expected:** "An administrator reset your password. Ask them for the temporary one."
- **What happens:** "Your session has ended because the password was changed. Sign in again." The usual password is refused with "The username or password is not correct…", which counts towards the lock.
- **Cause:** src/AkmlSql.Engine/Handlers/Team/UserAdminHandler.cs:40 ends the sessions with the same reason "password_changed" as the member's own change (AccountHandlers.cs:133); the text is TeamDtos.cs:50.
- **Suggested fix:** Use a separate reason "password_reset" for the administrator's reset, with its own sentence in EndedText.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/91-reset-reason.png](../../.playwright-mcp/dec29/first-run/91-reset-reason.png)

<a id="si-14"></a>
#### SI-14 (Low) When a session ends while you type SQL, the rest of the SQL goes into the Username box

- **Now:** Fixed. When a session ends while you work, the sign-in page ignores the keyboard until you click a box or press Tab, and says so. Your username is filled in, and your SQL is back after the sign-in. **Left:** After a pause of 2 seconds, Tab moves to the password box, so a line that starts with Tab still ends up there.
- **Where:** /editor &gt; sign-in page after the session ends (administrator sign-out, password reset, maximum length), light theme, 1440x900, dev, dev2 and analyst.
- **Steps:** (1) Sign in and keep typing in the editor. (2) As an administrator end the session (Users &gt; Sign out everywhere), or reset the password. (3) Go on typing; then, after a reset, try the old password.
- **Expected:** The page prefills the username of the session that ended and focuses the password box, and after a reset asks for the temporary password.
- **What happens:** The sign-in page takes the focus at once, so the SQL goes on in the Username box. The username is not prefilled. After a reset the reason is only that the password was changed; the old password then gets the general refusal and nothing mentions a temporary password from the administrator. The unsaved text itself is safe and comes back after sign-in.
- **Measured:** Keyboard focus moves to Username about 0.6 s after the link closes; unsaved text back after sign-in in 4 of 4 runs.
- **Cause:** src/AkmlSql.Web/Pages/SignIn.razor:87 focuses the username on the first render and never reads the username the browser keeps for this (src/AkmlSql.Web/Services/IBrowserUserData.cs:46); the reason texts are in src/AkmlSql.Engine/Handlers/Team/TeamDtos.cs:50.
- **Suggested fix:** Prefill the username of the session that ended and focus the password box; after a reset say "Ask your administrator for your temporary password."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/43-abs-1.png](../../.playwright-mcp/dec29/resilience/43-abs-1.png)

<a id="si-15"></a>
#### SI-15 (Low) Signing out drops the person's high-contrast theme on the sign-in page

- **Now:** Fixed. After signing out, the sign-in page keeps the theme you used last in this browser. The next person who signs in gets their own.
- **Where:** Sign-in page after sign-out, high contrast, 1440x900, keeper.
- **Steps:** (1) Set Settings &gt; General &gt; Theme to High contrast. (2) Sign out. (3) Reload the sign-in page.
- **Expected:** The sign-in page keeps the theme last used in this browser.
- **What happens:** The page starts in high contrast and changes to the light theme about a second later. It stays light, also after a reload, until the person has signed in. A saved dark theme goes the same way in the code; that was not run.
- **Measured:** high-contrast -&gt; light at about 920 ms.
- **Cause:** src/AkmlSql.Web/Services/IThemeService.cs:108-123: with no account selected the shared database has no stored theme, so ApplyAsync(System) overwrites the localStorage mirror akml.theme that akml-theme-boot.js had just used.
- **Suggested fix:** While nobody is signed in and no theme is stored, leave the boot theme and its mirror as they are.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/82-signin-after-hc.png](../../.playwright-mcp/dec29/first-run/82-signin-after-hc.png)

<a id="si-16"></a>
#### SI-16 (Low) With the server down, the sign-in page clears what was typed and says "Try again" without anything to press

- **Now:** Fixed. The page says that it keeps trying by itself, shows when the next try comes and has a "Try now" button; what you typed stays. The message over the workspace has the same button. **Left:** A browser that never used this server and gets no answer within 2 seconds still shows the single-user workspace for a moment before the sign-in page.
- **Where:** Sign-in page and workspace while the engine is stopped, light, 1440x900, dev and dev2.
- **Steps:** (1) Type a username and password on the sign-in page. (2) Stop the engine and wait. (3) Start the engine again.
- **Expected:** The page says it is reconnecting by itself, keeps the username, and has a Try now button. The workspace overlay has one too.
- **What happens:** "Can't reach the AKML server. Try again when it's available." over disabled fields. The username is emptied and nothing can be pressed. The workspace shows "Reconnecting to the AKML server… Your work on this page is kept." over a locked page, also without a button. Both do recover alone, which the sign-in page does not say.
- **Measured:** Recovered 15.7 s and 15.9 s after the engine was back; the wait between tries grows to 30 s.
- **Cause:** src/AkmlSql.Web/Pages/SignIn.razor:17, :32, :39 and src/AkmlSql.Web/Shared/TeamGate.razor:31, :51-52 (a new SignIn component replaces the one that held the username); src/AkmlSql.Web/Services/IEngineBridge.cs:806 (30 s cap).
- **Suggested fix:** Say "Reconnecting automatically…", add a Try now button on both screens that restarts the back-off, and keep the username.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/50-signin-down.png](../../.playwright-mcp/dec29/first-run/50-signin-down.png)

<a id="si-17"></a>
#### SI-17 (Low) Pressing Tab in the account menu leaves it open with the focus lost, and Escape no longer closes it

- **Now:** Fixed. Tab and Shift+Tab close the menu and return the focus to the account button. Escape closes it too.
- **Where:** Status bar &gt; account menu, light and high contrast, 1440x900, keyboard.
- **Steps:** (1) Open the account menu with Enter or a click. (2) Press Tab. (3) Press Escape.
- **Expected:** Tab closes the menu, and Escape always closes it.
- **What happens:** The focus goes to the page body and the menu stays open over the page. Escape does nothing; only a mouse click closes it.
- **Cause:** src/AkmlSql.Web/Shared/AccountMenu.razor:119-134: OnKeyAsync handles Escape, arrows, Home and End but not Tab, and the handler sits on the span that has just lost the focus.
- **Suggested fix:** Add case "Tab": close the menu (without taking the focus back).
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/96-menu-after-tab-escape.png](../../.playwright-mcp/dec29/first-run/96-menu-after-tab-escape.png)

<a id="si-18"></a>
#### SI-18 (Low) A pasted temporary password with a trailing space is refused, and there is no way to see what was typed

- **Now:** Fixed. The sign-in page has a "Show password" box and the change-password page "Show passwords". When a refused password had a space at its start or end, the page points it out.
- **Where:** Sign-in page and Change password page, light, 1440x900, new user.
- **Steps:** (1) Copy a temporary password together with a trailing space, as happens from a chat or an e-mail. (2) Paste it on the sign-in page and press Enter.
- **Expected:** The page hints at the extra space, or a Show password button makes the mistake visible.
- **What happens:** "The username or password is not correct, or the account cannot sign in now." It counts as a failure. A space around the username is accepted. Neither page has Show password or a Caps Lock hint, and the change-password form has no username field, so a password manager cannot tell which account it is saving.
- **Cause:** src/AkmlSql.Web/Services/ITeamAccount.cs:161 trims only the username. src/AkmlSql.Web/Pages/SignIn.razor:36 and ChangePassword.razor:28-34 have plain password boxes.
- **Suggested fix:** Add a Show password button to both pages and a hidden autocomplete="username" field to the change form.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/21-change.png](../../.playwright-mcp/dec29/first-run/21-change.png)

<a id="si-19"></a>
#### SI-19 (Low) Changing your own password in Settings has no Cancel, loses the focus twice and ends with an empty form that looks unfinished

- **Now:** Fixed. The cursor starts in "Current password", and "Cancel" or Escape closes the form. After the change the form closes, and "Your password was changed." stays above the button, which has the focus.
- **Where:** /settings/account &gt; Change password…, light, 1440x900, dev.
- **Steps:** (1) Press Change password… (2) Look for a way back without changing it. (3) Change the password.
- **Expected:** The focus goes to Current password. Cancel closes the form. After success the form closes and the message stays.
- **What happens:** The form opens with the focus on the page body and cannot be closed. After success the empty form stays open with two of its three rules shown as not met, a small grey "Your password was changed" line, and the focus on the page body again.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AccountSection.razor:22-28: _changing is only ever set to true. src/AkmlSql.Web/Pages/ChangePassword.razor:120 skips the first focus when Embedded, and :151 empties the fields on success.
- **Suggested fix:** Add Cancel, set _changing = false on success with the message above the button, and focus the first field on open.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/40-changed.png](../../.playwright-mcp/dec29/first-run/40-changed.png)

<a id="si-20"></a>
#### SI-20 (Low) Error lists on the change-password page and the Team mode form are not announced as lists to screen readers

- **Now:** Fixed. On both pages the problems are announced when they appear and stand in a real list, so a screen reader can say how many there are.
- **Where:** Change password page and /settings/team, light, 1440x900.
- **Steps:** (1) Submit a wrong current password (or an empty Team mode form) (2) Run axe on the page.
- **Expected:** No axe violations.
- **What happens:** axe reports listitem and aria-allowed-role on password-problems and team-enable-problems. The administrator dialogs with the same defect (TV14) are clean now.
- **Measured:** 2 axe rules on each of 2 pages.
- **Cause:** src/AkmlSql.Web/Pages/ChangePassword.razor:55 and src/AkmlSql.Web/Shared/Settings/TeamModeSection.razor:47: role="alert" on the &lt;ul&gt; removes its list role.
- **Suggested fix:** Put role="alert" on a &lt;div&gt; around the &lt;ul&gt;, as in the administrator dialogs.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/13-empty-problems.png](../../.playwright-mcp/dec29/first-run/13-empty-problems.png)

<a id="si-21"></a>
#### SI-21 (Low) The idle sign-out comes about five minutes late when a database is connected, and without a warning

- **Now:** Fixed. What the page sends by itself no longer counts as use, so an idle session ends after the time that is set, also with a database connected. About a minute before, a message warns you; any key or click keeps you signed in. **Left:** The first reconnect of an open page after the server was restarted still counts as use once.
- **Where:** /editor, idle policy 5 minutes, light theme, 1440x900, dev on AutoTest sandbox.
- **Steps:** (1) As a second administrator set "Idle minutes before sign-out" to 5. (2) Sign in as dev, connect to a database, leave one grid edit pending and unsaved text in the tab. (3) Touch nothing.
- **Expected:** The session ends after about 5 minutes, perhaps with a short warning.
- **What happens:** The session ended after 10 minutes, because the page's own schema polling counts as activity. No warning came first; the text is back after the next sign-in, the pending grid edit is not.
- **Measured:** Policy 300 s; signed out after 599 s (the other run was still signed in at 540 s)
- **Cause:** src/AkmlSql.Web/Services/ISchemaSync.cs:59-60 polls every 30 s for 5 minutes after the last activity, and src/AkmlSql.Engine/Team/Access/AccessGuard.cs:126 touches the session for every request (src/AkmlSql.Engine/Team/Sessions/TeamSessions.cs:155-165)
- **Suggested fix:** Do not count the background schema poll as activity (check the session without Touch for that message type)
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/11-idle-ended.png](../../.playwright-mcp/dec29/resilience/11-idle-ended.png)

<a id="si-22"></a>
#### SI-22 (Low) When Team mode is turned off, a member's unsaved query text is gone from the page without a word

- **Now:** Fixed. The page says that Team mode was turned off, that your query tabs are kept in this browser without their results, and that they come back when Team mode is on again and you sign in. The page for turning it off names them too.
- **Steps:** (1) Sign in as a member and type a query without saving it. (2) Turn Team mode off with the support tool ("team off --yes"). (3) Look at the member's page. Then turn Team mode on again and sign in there.
- **Expected:** The page says that Team mode was turned off, and where the open text is.
- **What happens:** The page says "Reconnecting to the AKML server… Your work on this page is kept." for a moment, then reloads into the single-user workspace with an empty SQLQuery1. The text comes back only when Team mode is on again and the member signs in. The Team mode page lists what is kept but does not mention open tabs.
- **Cause:** Each account has its own browser database; with Team mode off the page reads the shared one.
- **Suggested fix:** Name open tabs in the Turn off text, and show the member one line: "Team mode was turned off. Your open tabs come back when it is on again."
- **New in this PR:** yes. **Checked:** seen live twice by one tester. **Screenshot:** [xconn/t-2-after-off.png](../../.playwright-mcp/dec29/xconn/t-2-after-off.png)

<a id="si-23"></a>
#### SI-23 (Low) After Team mode is turned off, other computers' open pages may say "Can't reach the AKML server"

- **Now:** Fixed. A page on another computer says that Team mode was turned off and what to do: "pair this browser with the server's PIN in Settings › Connections". It no longer stays on the message that the server cannot be reached.
- **Steps:** (1) Second sandbox with -Team -Remote; sign in as a member; type a query; run "team off --yes" with the support tool; watch the page. (2) Again, with the engine's handshake answer replaced in the browser's connection by the one a network engine gives ("pin_required", Team mode off).
- **Expected:** "Team mode was turned off on this AKML server", with what to do next.
- **What happens:** The server is open to the network and ben is signed in from another PC. The owner turns Team mode off. Ben's page is covered with "Can't reach the AKML server. Your work on this page is kept; reload the page when the server is available." The server is available: it answered that this browser must pair with the PIN again. Ben reports an outage or waits. After a reload he meets the pairing request, still without being told that Team mode was turned off. O4 describes an open tab that reloads into the classic workspace; a browser on another PC does not reload, it gets this wrong message.
- **Cause:** src/AkmlSql.Web/Shared/TeamGate.razor:55.
- **Suggested fix:** In TeamGate (or TeamAccount), when the last handshake says Team mode is no longer "on", show "Team mode was turned off on this AKML server. Reload the page and pair with the PIN." with a Reload button instead of the unreachable text.
- **Limit:** Why it could not be checked: -Remote only makes the browser count as remote. The engine still listens on 127.0.0.1 and never asks for a PIN there (EngineHost.cs:359). A network engine needs HTTPS with a certificate bound in Windows, a machine-wide change by an administrator. The screenshot is from the run with the replaced answer. In those runs the cover did not go away on focus, unlike the reviewer's correction. The reload in the real sandbox is the known item O4.
- **New in this PR:** yes. **Checked:** from the code only; it needs a real network installation. **Screenshot:** [xconn/lan1-after-focus.png](../../.playwright-mcp/dec29/xconn/lan1-after-focus.png)

<a id="si-24"></a>
#### SI-24 (Low) On a phone a long username in Settings &gt; Account runs off the screen

- **Now:** Fixed. A long username or display name wraps, and on a narrow screen the sessions are shown as cards, so the page no longer scrolls sideways.
- **Where:** /settings/account (375x812, high contrast, account with a 47-character username)
- **Steps:** (1) Sign in as an account with a long username without spaces. (2) Open Settings &gt; Account at 375 px.
- **Expected:** The username wraps, as the display name above it does.
- **What happens:** The end of the username is cut at the window edge and the whole page scrolls sideways.
- **Measured:** Text ends at 404 px in a 375 px window; page width 404.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AccountSection.razor:68-70 (grid column 1fr without a minimum of 0, dd without overflow-wrap)
- **Suggested fix:** Use grid-template-columns: max-content minmax(0, 1fr) and overflow-wrap: anywhere on dd.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/long-account-375-high-contrast.png](../../.playwright-mcp/dec29/visual/long-account-375-high-contrast.png)

<a id="cn"></a>
### CN: Connections, reconnecting and query tabs

<a id="cn-1"></a>
#### CN-1 (High) A tab can switch to another shared connection while its query runs, and the old server's rows can then be saved to the new one

- **Now:** Fixed. While a tab's query runs, Connect to database answers "Wait for the current run to finish.", for shared connections too. The query ends on the server it started on, and you can switch afterwards.
- **Steps:** (1) Sign in as a developer who has two shared SQL Server connections that allow the same database (I used "AutoTest sandbox" on localhost and "XC Prod server" on the same machine under its computer name). (2) Connect the tab to the first one. Run WAITFOR DELAY '00:00:20'; SELECT id, name, qty FROM dbo.akml_uitest_xconn_t;. (3) After about 2 seconds click the connection in the status bar, pick the second shared connection and click Connect. (4) Repeat with a delay of 8 seconds and click Connect at 5 seconds. Then double-click a cell or delete a row, and click Apply.
- **Expected:** The dialog refuses with "Wait for the current run to finish.", as it does for a personal connection. If a switch were allowed, the message should say the switch stopped the query, and rows from the earlier connection should be locked.
- **What happens:** The dialog connects at once and closes. The status bar says "XC Prod server · Northwind_AutoTest" while the old query is still "Executing query…". 20-second run: it stops about 5 seconds after the switch and says "Query was cancelled by user." in Messages and in red in the status bar; the user cancelled nothing. 8-second run: "Query executed successfully." with the rows read on the first connection and "Double-click a cell to edit. Nothing changes on the server until you click Apply." Apply answers "Applied 1 change." History files these runs under the second server.
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:828.
- **Suggested fix:** Call RefuseWhileBusy() as the first line of ConnectSharedAsync. In ExecuteQueryHandler, when the registry no longer holds sessionConn, stamp the result with the run's own connStr instead of the session's current string.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/c1ro-after.png](../../.playwright-mcp/dec29/xconn/c1ro-after.png)

<a id="cn-2"></a>
#### CN-2 (Medium) Settings &gt; Connections offers members a red "Delete…" button on shared connections, and confirming it crashes the page

- **Now:** Fixed. A shared connection in Settings › Connections has only Connect and the words "Managed by your administrator"; Delete and Forget password are on your own connections only. A refusal is a message that names the connection, and the page goes on working.
- **Where:** /settings/connections &gt; saved connections table &gt; Delete…, light, 1440x900, analyst and dev.
- **Steps:** (1) Sign in as analyst. (2) Open Settings &gt; Connections. (3) Press Delete… on the shared connection "Northwind reports" and confirm Delete.
- **Expected:** No Delete on connections the administrator manages, or a sentence that says who can remove them.
- **What happens:** The dialog asks "Delete the saved connection…?" as if it were the member's own. After Delete the red bar "Something went wrong. Reload the page to try again." appears and the row stays. The connection itself is not deleted.
- **Cause:** src/AkmlSql.Web/Shared/Settings/ConnectionsSection.razor:110-111 shows Delete… on every row, and DeleteAsync (from :297) awaits Saved.RemoveAsync(c.Id) without a catch. In Team mode src/AkmlSql.Web/Services/TeamSavedSqlConnectionStore.cs:91 throws "Shared connections are managed by your administrator."
- **Suggested fix:** Hide Delete… (and Forget password) on rows whose SharedConnectionId is set and show "Managed by your administrator"; show the message of a failed RemoveAsync as a notification.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/72-after-delete.png](../../.playwright-mcp/dec29/first-run/72-after-delete.png)

<a id="cn-3"></a>
#### CN-3 (Medium) After you rename or edit your own connection, its tabs and New query can no longer run anything

- **Now:** Fixed. Open tabs and New query go on with your own connection after you rename it, also after a reload. If it leads somewhere else now, or was removed, Execute opens Connect to database filled in, with the reason.
- **Steps:** (1) Connect a tab to a personal connection (Windows authentication). Click New: the second tab connects by itself. (2) Open Connect to database, change only the display name, click Save, close the dialog. (3) Click New again and press F5. (4) Reload the page and press F5 in each tab. Reload once more and press F5.
- **Expected:** The tabs reconnect: it is the same server and login. If they cannot, the Connect to database dialog opens filled in, as it does for a missing password.
- **What happens:** The new tab stays on "Connect" in the status bar. F5 shows "SQLQuery3 could not connect to localhost,1433: Someone else changed this connection. Reload it and try again." After the reload all three tabs show the same, and so they do after a second reload. No dialog opens and the query does not run. Nobody else changed anything.
- **Cause:** src/AkmlSql.Engine/Team/Connections/TeamConnections.cs:70.
- **Suggested fix:** In the reconnect path, on this conflict read the user's connection again; when it still names the same server and login (ConnectionBinding.SameConnectionAs) retry with the current version, otherwise open the Connect to database dialog filled in, as is done for a missing password.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/c2a-reload-tab2.png](../../.playwright-mcp/dec29/xconn/c2a-reload-tab2.png)

<a id="cn-4"></a>
#### CN-4 (Medium) A slow connection's error or database list appears on the next connection you pick

- **Now:** Fixed. A late error, test result or database list counts only for the connection it was asked for. Picking another connection or closing the dialog gives up a test, a connect or a list still on its way; a save is finished, and a late failure names its connection.
- **Steps:** (1) Open Connect to database. Click a shared connection whose server does not exist, then within a second click a good one ("AutoTest sandbox") and wait. (2) Repeat with a first connection whose server is slow (4 to 5 seconds) and allows only Northwind_AutoTest, and a second one that starts on Northwind. Then click Connect.
- **Expected:** A late answer for a connection that is no longer selected is ignored.
- **What happens:** After 16 seconds the form of the good connection shows in red "A network-related or instance-specific error occurred while establishing a connection to SQL Server. The server was not found or was not accessible. …". It has no fault, and Connect works. With the slow server, the Database box of the second connection changes from Northwind to Northwind_AutoTest without a click. On a connection that allows both, Connect then opens Northwind_AutoTest; on "Northwind reports" it is refused: "Northwind reports is limited to Northwind; Northwind_AutoTest is not one of them."
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:800.
- **Suggested fix:** After the await, return unless ReferenceEquals(_sharedSelected, shared).
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/c4slow1-error-on-good.png](../../.playwright-mcp/dec29/xconn/c4slow1-error-on-good.png)

<a id="cn-5"></a>
#### CN-5 (Medium) The only message that access was taken away, or that unsaved grid changes were thrown away, is gone after four seconds

- **Now:** Fixed. The message stays until you dismiss it or the tab is connected again. The tab says "Disconnected." with the reason above its results, and the number of discarded changes stays above the rows until the next result.
- **Where:** /editor, dev or dev2 working on AutoTest sandbox while an administrator lowers or removes access, light and dark, 1440x900.
- **Steps:** (1) As dev run a SELECT on AutoTest sandbox and change one cell without pressing Apply. (2) As an administrator lower the Developer grant to Read only (or change the user's role). (3) Look at dev's page 5 seconds later. (4) Repeat, but remove the grant instead.
- **Expected:** What happened stays readable where the user works (status bar, Messages, or the note above the grid) until the next run: which connection was lost, and that a change was discarded.
- **What happens:** A small message in the corner lasts about 4 seconds ("Your access to AutoTest sandbox was removed.", "... 1 unapplied change was discarded."). Somebody who looks away sees only that the typed value is gone, or, after a removal, "These results came from an earlier connection. Run the query again to edit rows on the current one." although there is no current one, and the database box that still shows Northwind_AutoTest. For the record: the page reacts in under a second and the typed SQL is always kept; a lowered grant or a changed role throws the unapplied edits away, while a removed grant, changed databases or a deleted connection leave them on screen with Apply greyed.
- **Measured:** message on screen 3.9 s; page text about the lost access or the discarded change afterwards: none.
- **Cause:** src/AkmlSql.Web/Services/INotificationService.cs:58 (4 s for everything but errors), used by Services/QueryTabs.cs:231 (OnConnectionRevoked) and Shared/ResultSetGrid.razor:532 (discarded edits). The reason is already kept in SqlSessionState.RevokedText (Services/SqlSessionState.cs:90), but nothing in the web project reads it; the note above the grid is a fixed text (Pages/Editor.razor:979).
- **Suggested fix:** Show session.RevokedText in the note above the grid while the tab is disconnected, and keep the "discarded" message until it is dismissed.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/20-remove-15s.png](../../.playwright-mcp/dec29/member/20-remove-15s.png)

<a id="cn-6"></a>
#### CN-6 (Medium) After access was removed and the page reloaded, Execute only repeats an error and never offers another connection

- **Now:** Fixed. After the reload the tab says that your access is gone, and Execute opens Connect to database with the reason and no connection chosen. If only the server fails, a single message names the connection and replaces the one before it.
- **Where:** /editor, dev, a restored tab whose shared connection is no longer granted, light, 1440x900.
- **Steps:** (1) As dev connect to AutoTest sandbox and run a SELECT. An administrator removes the grant. (2) Reload the page. The status bar says Connect; nothing says why. (3) Press F5. Press it again.
- **Expected:** The same as without a reload: Connect to database opens with "The shared connection this tab used is no longer available to you. Pick another connection."
- **What happens:** No dialog opens. Every F5 adds one more red message in the corner: "SQLQuery1 could not connect to localhost: This shared connection is not available to you." It names the server instead of the connection the user knows ("AutoTest sandbox") and does not say what to do. The Connect buttons in the Schema panel and the status bar are the way out.
- **Measured:** 3 presses of F5: 0 dialogs, 3 stacked messages.
- **Cause:** src/AkmlSql.Web/Pages/Editor.razor:2029-2032 (EnsureConnectedAsync): when the automatic reconnect fails for any reason but a missing password, it shows the message and returns; only a missing password goes on to ConnectThroughDialogAsync. The branch is older than this pull request; a shared connection that the engine refuses is the new case that ends in it.
- **Suggested fix:** For a shared binding that is refused, continue to ConnectThroughDialogAsync(tab, binding), which already shows the right sentence, and use the connection's name in the message.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/22-f5-again.png](../../.playwright-mcp/dec29/member/22-f5-again.png)

<a id="cn-7"></a>
#### CN-7 (Medium) Connect to database promises "Your access: Read and change data" to a person whose role may only read

- **Now:** Fixed. The dialog shows what the connection and your role allow together. Where your role is the limit, it says so, for example "Read only" with the words "(your role)" for a person who may only read.
- **Where:** /editor &gt; Connect to database &gt; AutoTest sandbox, light, 1440x900, analyst (role: run read-only queries, use AI; grant: Read and change data)
- **Steps:** (1) As analyst open Connect to database and select AutoTest sandbox. Read "Your access". (2) Connect and run INSERT dbo.akml_uitest_member_log (Note) VALUES (N'x');.
- **Expected:** The dialog says what this person can really do: "Read only (your role)".
- **What happens:** It says "Your access: Read and change data". The INSERT is then refused because the role lacks the permission, and the grid is read-only.
- **Measured:** dialog: Read and change data; statements that change data which ran: 0.
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:79 (list row) and :155 ("Your access") print LevelLabel(GrantLevel), the level of the grant, and do not combine it with the permissions of the role.
- **Suggested fix:** Show the lower of the grant and the role's permissions, with "(your role)" when the role is the limit.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/02-analyst-open-1440.png](../../.playwright-mcp/dec29/member/02-analyst-open-1440.png)

<a id="cn-8"></a>
#### CN-8 (Medium) After every short reconnect the editor has lost the keyboard, so what the user types next goes nowhere

- **Now:** Fixed. When the server answers again, the focus is back where it was, with the caret: in the editor, in a half-filled form or in the grid cell you were editing. Keys pressed while the page is covered do nothing.
- **Where:** Team mode pages while the engine restarts; measured in /editor and in the Add user and Add connection dialogs of /admin, light theme, 1440x900.
- **Steps:** (1) Sign in, click in the editor and keep typing a long line without stopping. (2) Restart the engine while typing. (3) Go on typing after the overlay has gone, without clicking.
- **Expected:** When the overlay goes, the caret is back where it was and typing goes on.
- **What happens:** The overlay makes the page inert, which moves the focus to the page body. It is not given back, so all keys after the restart are lost until the user clicks in the editor. The half-filled Add user and Add connection dialogs also lose the caret. The member dialogs (Connect to database, Save to Saved queries) keep it.
- **Measured:** 203 characters typed, 33 and 31 kept (2 runs); overlay on screen 2.0 s; document.activeElement = BODY afterwards.
- **Cause:** src/AkmlSql.Web/Shared/TeamGate.razor:38 sets inert on the workspace while Reconnecting and nothing records or restores the focused element.
- **Suggested fix:** Remember document.activeElement before inert is set and focus it again when the overlay closes (akml-ui.js already owns a focus stack)
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/02-typing-after.png](../../.playwright-mcp/dec29/resilience/02-typing-after.png)

<a id="cn-9"></a>
#### CN-9 (Medium) During an outage the page switches between "Reconnecting…" and "reload the page", which is wrong advice

- **Now:** Fixed. The same sentence stays for the whole outage: "Can't reach the AKML server. This page keeps trying by itself, and your work on it is kept." Under it are the seconds until the next try and a "Try now" button, on the sign-in page too.
- **Where:** any page in Team mode while the engine is down, light theme, 1440x900, any account.
- **Steps:** (1) Sign in, connect, leave one grid edit pending. (2) Stop the engine. (3) Switch to another window and back to the page (focus event) while the engine is still down. (4) Watch the overlay; then start the engine again.
- **Expected:** One steady message that says the page keeps trying, when it tries next, and a Try now button that can be used.
- **What happens:** The text changes between "Reconnecting to the AKML server… Your work on this page is kept." and "Can't reach the AKML server. Your work on this page is kept; reload the page when the server is available.". The second one is wrong advice: the page still reconnects alone, and a reload throws away pending grid edits and half-filled dialogs. The status bar's "Retry (4s)" can be seen behind the overlay but cannot be clicked. After a 40 s outage the page stayed blocked for about 20 s more with the server already back; the sign-in page does the same with every field disabled and no retry.
- **Measured:** 6 text changes in about 35 s; page usable again 20.9 s (editor) and 19.8 s (sign-in page) after the server was back; worst case by design 30 s.
- **Cause:** src/AkmlSql.Web/Shared/TeamGate.razor:49-62 chooses the sentence from BridgeState alone; src/AkmlSql.Web/Services/IEngineBridge.cs:350,643 (Failed between attempts) and :806,823-833 (back-off up to 30 s); the wake loop of src/AkmlSql.Web/Services/IEngineAutoConnect.cs:196-214,241-283 runs beside the bridge's own reconnect loop.
- **Suggested fix:** Show one sentence for both states ("Can't reach the AKML server. Trying again in N s. Your text is kept.") with a Try now button inside the overlay, and remove the advice to reload.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/09-wake-while-down.png](../../.playwright-mcp/dec29/resilience/09-wake-while-down.png)

<a id="cn-10"></a>
#### CN-10 (Medium) After an engine restart the tab still says Live and connected, but suggestions are gone and the first F5 fails

- **Now:** Fixed. After a restart the page connects the tab you see again by itself, and the others when you open them, so suggestions and the first F5 work. One message for all tabs says that temporary tables, SET options and an open transaction are gone, and names the tabs that had one. It stays until you close it.
- **Where:** /editor &gt; Execute (F5) and completion, light theme, 1440x900, dev on AutoTest sandbox.
- **Steps:** (1) Sign in as dev, connect to AutoTest sandbox and run a query. (2) Restart the engine and wait until the overlay goes and the status bar says Live · AutoTest sandbox. (3) Type SELECT \* FROM dbo. and press Ctrl+Space. (4) Press F5; press F5 again.
- **Expected:** The tab reconnects by itself (no password is needed) and F5 runs.
- **What happens:** No table is suggested, and the first F5 fails with "No active database connection for this session.". Only this failure tells the page that its connection is gone; the second F5 reconnects and works.
- **Measured:** First F5 failed in 4 of 4 runs; second F5 worked in 4 of 4.
- **Cause:** src/AkmlSql.Web/Services/ISqlConnectionService.cs:358-370 (OnBridgeStateChanged leaves connected tabs alone after a link drop) and src/AkmlSql.Web/Pages/Editor.razor:1315 (the run marks the tab lost but does not reattach and repeat). The engine keeps its SQL sessions in memory, so a restart always loses them.
- **Suggested fix:** When the bridge reopens on an engine that has restarted, mark the connected tabs NeedsReattach so the existing reattach runs on the active tab.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/33-first-f5.png](../../.playwright-mcp/dec29/resilience/33-first-f5.png)

<a id="cn-11"></a>
#### CN-11 (Medium) When the browser's storage is full, unsaved SQL is no longer kept and nothing says so

- **Now:** Fixed. A message that stays says "This browser's storage is full, so it no longer keeps your SQL for the next visit. Save your queries before you reload or close this page." The browser asks before a reload or close on every page, and the page asks before you sign out. A setting you change works for this visit, and a message says that the browser could not keep it.
- **Where:** /editor, light theme, 1440x900, dev (emulated: every IndexedDB write throws QuotaExceededError)
- **Steps:** (1) Type and wait until the tab is stored. (2) Let every IndexedDB write fail with QuotaExceededError. (3) Type new text and wait 3 s; reload the page.
- **Expected:** One lasting message such as "This browser cannot keep your unsaved text: its storage is full. Save the query."
- **What happens:** No message comes, the status bar shows nothing unusual and the page does not ask before the reload; after it the old text is back and the new text is gone. In Settings the same failure shows the red "Something went wrong. Reload the page to try again." bar.
- **Measured:** Writes refused, 0 messages, 0 questions before leaving; text after reload = text from before the storage was full.
- **Cause:** src/AkmlSql.Web/Services/IEditorSessionStore.cs:229-232 swallows the failure of the save (the same catch is in master)
- **Suggested fix:** Report the first failed save of a session through INotificationService and let the existing beforeunload question fire while the last save failed.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/31-full.png](../../.playwright-mcp/dec29/resilience/31-full.png)

<a id="cn-12"></a>
#### CN-12 (Medium) In Team mode, New query asks for the password again when it was not remembered

- **Now:** Fixed. New query connects with the password of the tab you opened it from, without asking again. After a reload the tab asks, because a password you did not choose to keep is stored nowhere.
- **Steps:** (1) Needs a tab that is connected with a password-based login, Remember unticked; then New and F5.
- **Expected:** The new tab takes the password from the open tab, as the code intends.
- **What happens:** The user connects a tab to a personal connection with a SQL login and leaves Remember unticked. New query opens a tab on the same connection. It does not connect, and the first Execute opens the Connect to database dialog asking for the password, for every new tab. In classic mode the same steps connect without asking.
- **Cause:** src/AkmlSql.Web/Services/ISqlConnectionService.cs:478.
- **Suggested fix:** Pass the session's copy source to the test as well: in ConnectTeamAsync call TestTeamAsync with target with { CopyPasswordFrom = target.CopyPasswordFrom ?? session.CopyPasswordFrom }.
- **Limit:** The severity is the reviewer's, not confirmed. What I can say: with Windows authentication, New query connects the new tab by itself without asking.
- **New in this PR:** yes. **Checked:** from the code only; it needs a login with a password.

<a id="cn-13"></a>
#### CN-13 (Low) "Forget it" gives the wrong reason when the connection was changed in another window

- **Now:** Fixed. Forgetting the password works at the first click, and the dialog adds "This connection was changed in another window." If it was moved to another server or login there, the dialog shows the new values, and a password kept for them is forgotten only when you click again.
- **Steps:** (1) Open Connect to database in window 1 on a personal connection with a remembered password. (2) In window 2 (same account) rename that connection and Save. (3) In window 1 click "Forget it"; click it again; click the connection in the list again and click "Forget it" once more.
- **Expected:** "This connection was changed in another window", with the list refreshed, so that the next click works.
- **What happens:** "The engine did not confirm that it forgot the password; it may still be remembered on the engine machine." It is the same at the second click and after picking the row again; the old name stays in the list. After closing and reopening the dialog the new name is there and the button works: "The remembered password was forgotten."
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:1493.
- **Suggested fix:** When the engine answered with a refusal, show its problem text (and reload the list); keep ForgetUnanswered for a request that got no answer.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/c6a-forget.png](../../.playwright-mcp/dec29/xconn/c6a-forget.png)

<a id="cn-14"></a>
#### CN-14 (Low) Connect to database opens on an empty form of your own, although shared connections are ready

- **Now:** Fixed. Connect to database opens on the tab's connection, else on the SQL Server connection used last since the page was loaded, else on the first shared one. The empty form comes when nothing is shared or you click "Add connection"; if your access was taken away, you pick a connection first.
- **Where:** Editor &gt; Connect to database, signed in as a developer.
- **Steps:** (1) Sign in as someone who has two shared connections and may also add their own. (2) Press F5 in a new tab, or click Connect in the status bar.
- **Expected:** The dialog opens on the first shared connection, as it already does for a role that may not add connections.
- **What happens:** Nothing in the list is selected. The form shows an unnamed connection to localhost and master, the cursor is in Display name, and the blue Connect button would open that instead of a shared connection.
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:1106-1121: OnOpenRequested picks the first shared row only when the role may not add connections (!CanAddConnection); everyone else gets NewConnection.
- **Suggested fix:** When Team mode is on and the person has no connection of their own yet, select the first shared one.
- **New in this PR:** yes. **Checked:** seen live in three fresh pages. **Screenshot:** [smoke/connect-dialog.png](../../.playwright-mcp/dec29/smoke/connect-dialog.png)

<a id="cn-15"></a>
#### CN-15 (Low) In the list of shared connections the access level is cut off when the server name or level is long

- **Now:** Fixed. The access level comes first in the row, then the server. A long row wraps instead of being cut off, and the full name is in the tooltip.
- **Where:** /editor &gt; Connect to database &gt; Shared with you, light, 1440x900 and 768x900, analyst.
- **Steps:** (1) As analyst open Connect to database. (2) Read the second line of "AutoTest sandbox".
- **Expected:** The access level can be read in full; it is what the user chooses by.
- **What happens:** It reads "localhost - Read and change d...". The server name stands first on the same line, so a longer one leaves less or no room for the level.
- **Measured:** text 194 px in a box of 186 px, with the 9-letter server name localhost.
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:79 puts the server and the level on one line that is cut with an ellipsis.
- **Suggested fix:** Put the level first ("Read and change data - localhost") or on the line of the allowed databases, and add a title with the full text.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/02-analyst-open-1440.png](../../.playwright-mcp/dec29/member/02-analyst-open-1440.png)

<a id="cn-16"></a>
#### CN-16 (Low) The Connect dialog says that any paired client can use a remembered password, which is wrong with Team mode on

- **Now:** Fixed. With Team mode on, the dialog says that a password is "kept encrypted on the AKML server, for your account only". If you connect with Remember ticked and the connection is not saved, a message says that the password was not kept.
- **Where:** Connect to database &gt; SQL Server authentication &gt; Remember the password on the engine machine, light, 1440x900, any account that may add connections.
- **Steps:** (1) Sign in on a Team server. (2) Open Connect to database, choose Add connection and SQL Server authentication. (3) Read the line under "Remember the password on the engine machine"
- **Expected:** In Team mode: "Kept encrypted on the AKML server, for your account only."
- **What happens:** "(checked when you save; never in the browser; any client paired with this engine can use it)". With Team mode on nobody pairs, and the password is stored with the person's own connection. The text scares people away from a safe option. Settings &gt; Connections also still explains "the paired engine".
- **Cause:** src/AkmlSql.Web/Shared/ConnectionManagerModal.razor:398 (text from before the PR, shown unchanged in Team mode). src/AkmlSql.Engine/Team/Connections/PersonalConnectionStore.cs:65 reads the secret by id and user_id. src/AkmlSql.Web/Shared/Settings/ConnectionsSection.razor:33.
- **Suggested fix:** Choose the sentence by TeamAccount.IsTeamOn.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/70-connect.png](../../.playwright-mcp/dec29/first-run/70-connect.png)

<a id="cn-17"></a>
#### CN-17 (Low) After cancelling "Delete connection", the keyboard is behind the Connect to database dialog and Escape no longer closes it

- **Now:** Fixed. After Cancel the focus is back on the Delete button in Connect to database, and after a deletion it stays in the dialog. Pressing Escape once closes the dialog.
- **Where:** /editor &gt; Connect to database &gt; a personal connection &gt; Delete, light, 1440x900, dev.
- **Steps:** (1) As dev open Connect to database, pick one of My connections and press Delete. (2) In the question press Cancel (or confirm the deletion). (3) Press Escape.
- **Expected:** Focus returns to the Delete button (or the list) inside Connect to database, and Escape closes that dialog.
- **What happens:** Focus goes to the connection button in the status bar behind the still open dialog (or to the page body). Escape does nothing there. Only after Tab has moved the focus back into the dialog (the second Tab after Cancel) does Escape work again.
- **Measured:** document.activeElement after Cancel: status-connection, outside the open dialog; dialog still open after Escape.
- **Cause:** src/AkmlSql.Web/Shared/DialogHost.razor:202 calls stashFocus(".akml-dialog"), which skips an element inside any .akml-dialog (src/AkmlSql.Web/wwwroot/js/akml-ui.js:74-83); the Delete button is inside Connect to database, so nothing is stored and restoreFocus on closing takes the entry the parent dialog had stored.
- **Suggested fix:** Let stashFocus skip only elements of the panel that is opening, so an element of the dialog underneath is stored and gets focus back.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [member/05-delete-escape-dead.png](../../.playwright-mcp/dec29/member/05-delete-escape-dead.png)

<a id="cn-18"></a>
#### CN-18 (Low) An error message that stays on screen covers the Connect button of the Connect to database dialog

- **Now:** Fixed. Messages stand beside Connect to database, or above it in a window narrower than 1,248 px, where the dialog makes room. Connect and the other buttons stay free, and a long message scrolls in its own box.
- **Steps:** (1) In a 1280 x 720 window, get an error message that stays, for example F5 in a new tab after renaming your own connection. (2) Click the connection in the status bar to connect again.
- **Expected:** Messages never cover the buttons of an open dialog.
- **What happens:** The message lies on top of the dialog and hides Connect completely. It does not go away by itself, so the user has to close it first.
- **Measured:** Part of Connect that can be clicked: 0 % at 1280 x 720, 89 % at 1366 x 768 with one message and 33 % with two, 100 % from 1440 x 900. With about ten shared connections most of it is covered at 1440 x 900 too.
- **Cause:** .akml-toast-stack has z-index 1050, above the dialog (1000); src/AkmlSql.Web/Shared/NotificationHost.razor.
- **Suggested fix:** Show the messages at the top while a dialog is open, or keep them clear of the dialog's buttons.
- **New in this PR:** partly: the message is older, the taller dialog is new. **Checked:** seen live twice by one tester. **Screenshot:** [xconn/toast-1-1280.png](../../.playwright-mcp/dec29/xconn/toast-1-1280.png)

<a id="cn-19"></a>
#### CN-19 (Low) The Remove engine dialog says the page will lose the engine after a reload, but it does not

- **Now:** Fixed. For the engine on this computer that serves the page, the question says that "the page finds this engine again by itself". The engine list is filled on the first load too.
- **Where:** /settings/connections &gt; Remove..., engine on this computer.
- **Steps:** (1) Click Remove... on 'This computer' and confirm. (2) Reload the page. (3) Run a query.
- **Expected:** Text that matches what happens.
- **What happens:** The dialog says "It stays connected until you close or reload it; after that, add the engine again to use it." After a reload the page is Live and queries run without adding anything. The engine list is empty on that first load, and on the next one "This computer" is back by itself.
- **Cause:** src/AkmlSql.Web/Shared/ConnectionPickerComponent.razor:501. The page is served by this engine and connects to it again when it loads (seen in the test; that code was not traced).
- **Suggested fix:** For the engine that serves the page, say that it connects again the next time the page opens.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/engine-remove.png](../../.playwright-mcp/dec29/classic-ai/engine-remove.png)

<a id="cn-20"></a>
#### CN-20 (Low) With site data blocked in the browser, the app shows a blank page and advice that never helps

- **Now:** Fixed. The page says "This browser does not let AKML SQL store data", names the address and tells you to allow cookies and site data for it. A full disk, an older tab still open and an outdated page have their own texts.
- **Where:** first load, light theme, 1440x900, IndexedDB blocked (emulated: open throws or errors)
- **Steps:** (1) Block IndexedDB for the site. (2) Open the page. (3) Click Reload as the message says.
- **Expected:** A sentence that the app needs site data (cookies and storage) for this address.
- **What happens:** An empty page with "Something went wrong. Reload the page to try again."; the reload gives the same.
- **Measured:** 2 variants (open throws; open raises an error event), same result.
- **Cause:** Most likely src/AkmlSql.Web/Shared/MainLayout.razor:128, which awaits ThemeService.InitializeAsync, whose read at src/AkmlSql.Web/Services/IThemeService.cs:110 is not guarded (from reading the code; both lines are the same in master). src/AkmlSql.Web/Services/IBrowserUserData.cs:153 does guard its own read.
- **Suggested fix:** Try to open the database once before starting the app and show the reason when that fails.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/30-blocked-throws-start.png](../../.playwright-mcp/dec29/resilience/30-blocked-throws-start.png)

<a id="cn-21"></a>
#### CN-21 (Low) The Parse button has no icon after the engine was restarted during a running query

- **Now:** Fixed. All icons are loaded once when the page opens, so Parse and the others are drawn even while the engine is down.
- **Where:** /editor &gt; toolbar &gt; Parse, light theme, 1440x900, dev.
- **Steps:** (1) Run WAITFOR DELAY '00:00:20'. (2) Restart the engine while it runs. (3) Look at the toolbar after the page has recovered.
- **Expected:** All toolbar icons are drawn.
- **What happens:** The Parse button is an empty square (still so 12 s after recovery) until the next run redraws it.
- **Measured:** lib/icons/akml-icons.svg: ERR_CONNECTION_REFUSED while the engine was down.
- **Cause:** src/AkmlSql.Web/Pages/Editor.razor:92,101 swaps the Cancel and Parse buttons when the run ends, and the new &lt;use href&gt; of src/AkmlSql.Web/Shared/Icon.razor:30 fetches the sprite again while the engine is down; the browser does not retry a failed &lt;use&gt;.
- **Suggested fix:** Serve the sprite with a long cache time (its name can carry a version) so that a re-render never needs the server.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/39-icon-3after12s.png](../../.playwright-mcp/dec29/resilience/39-icon-3after12s.png)

<a id="gr"></a>
### GR: Running queries, results grid and History

<a id="gr-1"></a>
#### GR-1 (High) Re-execute in History runs the query on whatever database is open now, not on the one it ran on

- **Now:** Fixed. Re-execute runs the query only on the server and database it started on. When the open tab is somewhere else, or when History cannot be sure of the place, it asks first, with "Run it there" and "Open without running". If no connection goes there, the query opens and does not run.
- **Where:** /history &gt; Re-execute, light, 1440x900, dev and dev2 (Developer) in Team mode.
- **Steps:** (1) As dev connect through "Northwind reports" and run SELECT DB_NAME() AS RanOn, COUNT(\*) AS Customers FROM dbo.Customers;. (2) Open a new tab, connect it through "AutoTest sandbox" and run any SELECT, so this tab is the active one. (3) Open History, select the first query (its row says "localhost - Northwind") and press Re-execute.
- **Expected:** The query runs on the connection the row names, or the page says that the open connection is another one and asks before anything runs. (doc/topics/sql-history.md:75 describes Re-execute, for the desktop edition, as "runs it again on the server and database it ran on".)
- **What happens:** A new tab opens on "AutoTest sandbox - Northwind_AutoTest" and the query runs there immediately. RanOn answers Northwind_AutoTest. No question and no message. By the code a stored UPDATE or DELETE would run the same way on the wrong database (only a SELECT was tried).
- **Measured:** history row: localhost - Northwind; result of the re-execute: DB_NAME() = Northwind_AutoTest; dialogs 0, messages about it 0.
- **Cause:** src/AkmlSql.Web/Pages/History.razor:965-978 (ReExecuteAsync): only an entry of another kind of server is held back; the entry's server and database are never compared with the open connection, and OpenInNewTabAsync is called without a connection. src/AkmlSql.Web/Services/QueryTabs.cs:590 then makes the tab from the active tab, so it takes over that tab's connection.
- **Suggested fix:** Compare the entry's server and database with the active tab before autorun; when they differ, open the text without running it (as is already done for another kind of server) and name both databases.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [member/11-reexecuted-elsewhere.png](../../.playwright-mcp/dec29/member/11-reexecuted-elsewhere.png)

<a id="gr-2"></a>
#### GR-2 (High) Editing a text cell that holds line breaks silently joins its lines, and Apply saves the joined text

- **Now:** Fixed. The cell opens in a box of several lines, with its line breaks: Enter keeps the value, Shift+Enter adds a line and Esc cancels. The box lies over the page, so nothing cuts it off. Apply saves every break you did not touch as it was.
- **Where:** /editor &gt; results grid &gt; cell editor, 1440x900, dev on AutoTest sandbox (Full access)
- **Steps:** (1) Have a nvarchar(max) cell that holds '12 Nile Street', 'Alexandria', 'Egypt' on three lines (CR LF between them). (2) As dev, SELECT the row, double-click that cell. (3) Change the first two characters to 14, press Enter, click Apply.
- **Expected:** The line breaks are kept, or the cell opens in a multi-line editor, or the user is told that this value cannot be edited in place.
- **What happens:** The editor opens with '12 Nile StreetAlexandriaEgypt' (words glued together). Apply answers 'Applied 1 change.' and the database now holds '14 Nile StreetAlexandriaEgypt': every line break is gone. Nothing warns before or after. Opening and closing the cell without typing changes nothing.
- **Measured:** database before: '12 Nile Street&lt;CR&gt;&lt;LF&gt;Alexandria&lt;CR&gt;&lt;LF&gt;Egypt'; after: '14 Nile StreetAlexandriaEgypt'.
- **Cause:** src/AkmlSql.Web/Shared/Grid/GridCellEditor.razor:15 - the cell editor is &lt;input type="text"&gt;, and a browser strips CR and LF from the value of a text input; OnInput/OnChangeAsync then take the stripped text as the user's value.
- **Suggested fix:** Use a &lt;textarea&gt; (Enter commits, Shift+Enter adds a line) when the value holds a line break, or refuse the inline edit of such a value with a sentence that says why.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [member/07-multiline-editor.png](../../.playwright-mcp/dec29/member/07-multiline-editor.png)

<a id="gr-3"></a>
#### GR-3 (High) Editing a datetime cell is refused as "changed by someone else" when the stored time ends in 3 or 7 ms, and it can never be saved

- **Now:** Fixed. A datetime cell can be saved whatever its milliseconds are. The message that someone else changed the row comes only when the row did change.
- **Steps:** (1) In Northwind_AutoTest create dbo.akml_uitest_xgrid_dt (id int PRIMARY KEY, name nvarchar(30), d datetime DEFAULT GETDATE()) with rows whose times end in .000, .003, .007, .010, .013, .017, midnight and NULL, and 12 rows that take the GETDATE() default. (2) Sign in as dev, connect to AutoTest sandbox, run SELECT id, name, d FROM dbo.akml_uitest_xgrid_dt ORDER BY id;. (3) Double-click d in the row that ends in .003, type 2026-07-01 00:00:00, press Enter, click Apply. (4) Do what the message says: Discard, run the query again, edit the same cell again, Apply.
- **Expected:** The new value is saved; nobody else touched the row.
- **What happens:** Footer: "Row 2, d: This row was changed by someone else since you loaded it. Run the query again to see the current values, then edit it again. Nothing was saved: Apply writes all the changes or none." Status bar: "Apply failed: nothing was saved. The results pane says which change the server refused." The cell gets a red alert mark and the table is unchanged. The second attempt, after running the query again, gives the same words.
- **Also:** A row whose primary key is such a datetime can be neither edited nor deleted in the grid. An sql_variant cell is refused in the same way. Northwind itself is not affected, because its dates are all at midnight.
- **Cause:** src/AkmlSql.Engine/Execution/CrudWriteGenerator.cs:257.
- **Suggested fix:** Decide the parameter type of an original value from the declared type the grid already sends (CrudCellDto.TypeName): for datetime, bind SqlDbType.DateTime or compare with CAST(@oN AS datetime).
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r2-dt-after-rerun.png](../../.playwright-mcp/dec29/xgrid/r2-dt-after-rerun.png)

<a id="gr-4"></a>
#### GR-4 (High) Editing a long nvarchar(max) cell saves the text "[text 70000 chars]" over the real value

- **Now:** Fixed. A cell that shows only the size of its value does not open for editing. A message and the tooltip say why, and how to replace the value: with an UPDATE statement or, if the column allows NULL, by setting it to NULL (Ctrl+0) and typing a new one.
- **Steps:** (1) Create a table with id int PRIMARY KEY and n_70k nvarchar(max) holding 70,000 characters (the grid shows only the size of values over 65,536 characters) (2) As dev on AutoTest sandbox run SELECT id, n_70k FROM dbo.akml_uitest_xgrid_long ORDER BY id;. (3) Double-click the cell to add something at the end, press End, type !, press Enter, click Apply.
- **Expected:** The cell cannot be edited in the grid, or the editor says that the value is not loaded.
- **What happens:** The cell editor opens with "[text 70000 chars]" as if it were the value, without a warning. Apply says "Applied 1 change." The stored value goes from 140,000 bytes to 38 bytes: "[text 70000 chars]!". The 70,000 characters are gone and the grid has no undo.
- **Measured:** Only nvarchar(max) over 65,536 characters. A long varbinary(max) is refused as an invalid value. A long varchar(max) is saved only by a wrong refusal (see the issue about varchar(max) values), so fixing that one alone would open it there too.
- **Cause:** src/AkmlSql.Web/Shared/ResultSetGrid.razor:1711 (BeginEdit) and :746 (IsCellEditable) do not check for a value that the engine sent only as its size.
- **Suggested fix:** Make such a cell read-only in the grid, with the existing hover text as the reason.
- **New in this PR:** no, it was there before. **Checked:** seen live twice by one tester. **Screenshot:** [xgrid/r2-placeholder-n_70k.png](../../.playwright-mcp/dec29/xgrid/r2-placeholder-n_70k.png)

<a id="gr-5"></a>
#### GR-5 (Medium) Editing a filled text, ntext, image or xml cell always fails with a SQL Server type error

- **Now:** Fixed. Filled text, ntext, image and xml cells can be changed or set to NULL, and Apply saves them. If someone else changed the value meanwhile, the edit is refused and their value stays.
- **Steps:** (1) Create dbo.akml_uitest_xgrid_lob (id int PRIMARY KEY, name nvarchar(30), t_text text, t_ntext ntext, t_image image, t_xml xml) with two filled rows and one row of NULLs. (2) As dev on AutoTest sandbox run SELECT id, t_xml FROM dbo.akml_uitest_xgrid_lob ORDER BY id;. (3) Double-click the xml cell &lt;a /&gt;, type &lt;c/&gt;, press Enter, click Apply. Repeat for text, ntext and image (0x0A0B) (4) Select a filled cell, press Ctrl+0 (NULL), click Apply.
- **Expected:** The value is saved, or the grid says before editing that this column cannot be edited here.
- **What happens:** Footer: "Row 1, t_xml: The data types xml and nvarchar are incompatible in the equal to operator. Nothing was saved: Apply writes all the changes or none." For the others: "The data types text and nvarchar ...", "The data types ntext and nvarchar ...", "The data types image and varbinary are incompatible in the equal to operator." Status bar: "Apply failed: nothing was saved. The results pane says which change the server refused."
- **Cause:** src/AkmlSql.Engine/Execution/CrudWriteGenerator.cs:305.
- **Suggested fix:** Make IsComparable look at the declared type (CrudCellDto.TypeName: text, ntext, image, xml, sql_variant and CLR types are not compared), as PgCrudWriteGenerator.IsComparable already does, or fill ProviderType from the column's real type.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r1-lob-t_xml.png](../../.playwright-mcp/dec29/xgrid/r1-lob-t_xml.png)

<a id="gr-6"></a>
#### GR-6 (Medium) When the link drops during Apply, the page says "Nothing was saved" although it was, and a second Apply can add rows twice

- **Now:** Fixed. The page says that Apply got no answer and that the changes may have been saved. Editing and Apply stay off for that result until you run the query again, so a row cannot be added twice.
- **Steps:** (1) Table dbo.akml_uitest_xgrid_link (id int IDENTITY PRIMARY KEY, name, qty) with two rows; the page is opened through a TCP proxy on port 47503 in front of the engine. (2) As dev on AutoTest sandbox select the table, click + Row and fill name and qty (second variant: also edit row 1) (3) In sqlcmd hold a lock on the table (or on row 1) for 14 seconds, then ROLLBACK. (4) Click Apply; while it waits, drop the browser's connection (the proxy closes its sockets) (5) Read the page, wait until the lock ends, SELECT the table in sqlcmd, then click Apply again.
- **Expected:** The page says that the connection dropped and the changes may have been saved, and asks the user to run the query again before applying.
- **What happens:** Within 0.2 s the footer says "Could not reach the engine: Bridge disconnected. Nothing was saved: Apply writes all the changes or none." and the status bar "Apply failed: nothing was saved. The results pane says which change the server refused." About a second later the page is Live again, the pending changes are still there and Apply is enabled. The table then holds the changes. The second Apply of a new row says "Applied 1 change." and the row is there twice.
- **Cause:** src/AkmlSql.Web/Shared/ResultSetGrid.razor:2082.
- **Suggested fix:** In ApplyOnAsync return ExecuteStatus.Disconnected with a text such as "The engine connection dropped; the changes may have been saved. Run the query again to check." when the bridge drops after the send. In ResultSetGrid add NothingSavedNote (and raise the "nothing was saved" notice) only for a reply that came from the engine, and keep Apply blocked until the query is run again after a lost reply.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r1-link-insert-3-committed.png](../../.playwright-mcp/dec29/xgrid/r1-link-insert-3-committed.png)

<a id="gr-7"></a>
#### GR-7 (Medium) After a short engine restart, pending grid edits stay on screen but can never be saved

- **Now:** Fixed. Apply connects the tab again, asking only for a password that is not kept, and saves the pending changes. They can also be applied after you connect the tab yourself to the same server, database and login. On SQL Server it asks once before it saves over a new connection, because an open transaction would be gone.
- **Where:** /editor &gt; results grid &gt; Apply, light theme, 1440x900, dev (Developer) on the shared connection AutoTest sandbox.
- **Steps:** (1) Sign in as dev, connect to AutoTest sandbox, run SELECT id, name, qty FROM dbo.akml_uitest_res_t. (2) Edit three cells and leave them pending ("3 pending changes") (3) Restart the engine; the page recovers by itself in about 2 s and says Live · AutoTest sandbox. (4) Click Apply. (5) Reconnect through the status bar and look at the grid again.
- **Expected:** Either Apply reconnects the tab and writes the changes (the shared connection needs no password), or the page says before Apply that these edits need a new run and offers a way to keep or copy them.
- **What happens:** Apply answers "No active database connection for this session. Nothing was saved: Apply writes all the changes or none." while the status bar still says Live and shows the connection; the status notice says "The results pane says which change the server refused", which is not true. After reconnecting, Apply is disabled for good: "These results came from an earlier connection. Run the query again to edit rows on the current one." Running again discards the edits, so they must be typed again. The database is unchanged (all or nothing holds).
- **Measured:** Outage about 2 s; 3 of 3 pending changes could not be applied; 0 rows changed in SQL Server.
- **Cause:** src/AkmlSql.Web/Shared/TeamGate.razor:55,59 promises that work is kept; an Apply that comes back NoConnection does not mark the tab lost or reconnect it (only a run does, src/AkmlSql.Web/Pages/Editor.razor:1315), and Editor.razor:1516-1523 sets one notice for every failure.
- **Suggested fix:** When Apply returns NoConnection on a binding that needs no password, reattach the tab and send the same edits once; otherwise keep Apply enabled after a reconnect to the same server and database, and word the notice for a lost connection.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/04-applied2.png](../../.playwright-mcp/dec29/resilience/04-applied2.png)

<a id="gr-8"></a>
#### GR-8 (Medium) A read-only user cannot update their own #temp table through an alias, the usual way to write a joined update

- **Now:** Fixed. Both forms run. An UPDATE or DELETE through an alias or a CTE is judged by the table behind it, so your own #temp table can be changed with read-only access. **Left:** An alias written in other capitals than where it is defined is still refused, because in some databases it is a table; the message says how to write it.
- **Steps:** (1) Sign in as analyst and connect to AutoTest sandbox. (2) Run SELECT 1 AS a INTO #w; UPDATE x SET a = 2 FROM #w AS x; SELECT a FROM #w;. (3) Run the joined form: SELECT id, 0 AS c INTO #w2 FROM dbo.&lt;table&gt;; UPDATE w SET w.c = o.n FROM #w2 AS w JOIN (SELECT id, COUNT(\*) AS n FROM dbo.&lt;table&gt; GROUP BY id) AS o ON o.id = w.id;. (4) Run the same scripts with the #temp table named directly (UPDATE #w SET ...)
- **Expected:** Both forms run: they write only to the user's own temporary table.
- **What happens:** Status bar "Not run: permission". Messages: "Line 2: UPDATE needs the "Run data-change statements" permission. Nothing in the script was run." For a developer on a connection shared as read only: "Line 1: UPDATE is not allowed on AutoTest read only, which is shared with you as read only. Nothing in the script was run." The direct form runs and returns the updated rows.
- **Cause:** src/AkmlSql.Engine/Team/Statements/TsqlStatementClassifier.cs:295.
- **Suggested fix:** When the target's name is an alias in the statement's own FROM clause, judge the table that alias names: scratch if it is a #temp table or a table variable and no CTE carries the name, otherwise a data change.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r1-alias-analyst-C-messages.png](../../.playwright-mcp/dec29/xgrid/r1-alias-analyst-C-messages.png)

<a id="gr-9"></a>
#### GR-9 (Medium) Convert old-style joins writes SQL that does not run when the query has three or more tables

- **Now:** Fixed. Each equality between 2 tables goes to the join where both are there, other conditions stay in WHERE, and queries with 3 or more tables return the same rows. A table without a recognised condition becomes a CROSS JOIN, and the preview says so. **Left:** A comment between 2 tables or 2 conditions is not kept, and the preview names it.
- **Where:** Editor &gt; Refactor &gt; Convert old-style joins, light, 1440x900, Northwind.
- **Steps:** (1) Enter SELECT c.CustomerName, o.OrderID, d.ProductID FROM dbo.Customers c, dbo.Orders o, dbo.OrderDetails d WHERE c.CustomerID = o.CustomerID AND o.OrderID = d.OrderID AND d.Quantity &gt; 50;. (2) Execute: it runs. (3) Refactor &gt; Convert old-style joins &gt; Apply. (4) Execute again.
- **Expected:** Each condition goes to the join where both of its tables are already present.
- **What happens:** The second table gets ON c.CustomerID = o.CustomerID AND o.OrderID = d.OrderID, before d is joined. SQL Server answers Msg 4104: The multi-part identifier "d.OrderID" could not be bound. The preview warns only that a non-equi condition stays in WHERE, not about this.
- **Measured:** With 2 tables the result is correct; with 3 it fails, and a 4-table result has the same shape.
- **Cause:** src/AkmlSql.IntelliSense/Refactoring/Operations/Lightweight/ConvertOldStyleJoinsOperation.cs:120-124: a table takes every equality that mentions its alias; it does not check that the other alias is already joined, and predicates are repeated.
- **Suggested fix:** Attach a predicate to the first table at which all its aliases are in scope, and use each predicate once.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/join-after-three.png](../../.playwright-mcp/dec29/classic-ai/join-after-three.png)

<a id="gr-10"></a>
#### GR-10 (Medium) At 1280 px wide or less, the AI panel runs off the right edge and its Send button cannot be reached

- **Now:** Fixed. The editor gives way to a panel you open. At 1280 and 1024 px the chat with its Send and close buttons, or the Schema panel, is inside the window, and the toolbar stays in place.
- **Where:** Editor &gt; AI panel at 1280x720 and 1024x768; Editor &gt; Schema strip at 1024x768.
- **Steps:** (1) Set the window to 1280x720 and open the editor. (2) Click AI, then the Chat tab. (3) Look at the right edge; repeat at 1024x768. (4) At 1024 instead click the Schema strip on the left.
- **Expected:** The editor gets narrower so the opened panel fits, or the panel lies over the editor.
- **What happens:** At 1280 the Send button and the close button of the panel are cut off. At 1024 most of the chat is outside the window and the toolbar is also shifted 49 px to the left, hiding part of the database box. There is no scrollbar. Opening Schema at 1024 pushes the right part of the editor and the results out of the window.
- **Measured:** AI panel right edge 1310 in a 1280 window and 1201 in a 1024 window (Send 1131-1189); editor right edge 1106 in a 1024 window with Schema open. 1366 fits.
- **Cause:** src/AkmlSql.Web/Pages/Editor.razor:866 and :800 show a folded panel when the user opens it by hand, but :492 keeps the centre column at minmax(920px, 1fr) (Services/IWorkspaceLayoutStore.cs:14), so the grid is wider than the window and is clipped.
- **Suggested fix:** While a panel is shown by force, set the editor minimum to what is left (window minus panel, strips and splitter).
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-narrow-1024.png](../../.playwright-mcp/dec29/classic-ai/ai-narrow-1024.png)

<a id="gr-11"></a>
#### GR-11 (Low) Replacing a varchar(max) value over 65,536 characters is always refused as "changed by someone else"

- **Now:** Fixed. If the column allows NULL, a varchar(max) value of more than 65,536 characters can be set to NULL and then replaced with a new one, and Apply saves it. **Left:** In a column that does not allow NULL only an UPDATE statement can replace such a value, and a change by someone else that keeps its size is not noticed and is overwritten.
- **Steps:** (1) Create dbo.akml_uitest_xgrid_long (id int PRIMARY KEY, v_70k varchar(max), n_70k nvarchar(max), v_60k varchar(max), b_70k varbinary(max)) with 70,000 or 60,000 characters or bytes. (2) As dev run SELECT id, v_70k FROM dbo.akml_uitest_xgrid_long ORDER BY id; the cell shows [text 70000 chars]. (3) Double-click it, type short now, press Enter, click Apply; on another row press Ctrl+0 and Apply.
- **Expected:** The new value (or NULL) is saved.
- **What happens:** Footer: "Row 1, v_70k: This row was changed by someone else since you loaded it. Run the query again to see the current values, then edit it again. Nothing was saved: Apply writes all the changes or none." The stored value stays 70,000 bytes. The same after running the query again, and the same for NULL.
- **Cause:** src/AkmlSql.Engine/Execution/CrudWriteGenerator.cs:277.
- **Suggested fix:** Use the declared type (CrudCellDto.TypeName) in CutLength and compare the size only for nvarchar, nchar and binary types; the same change as for the text and xml finding covers it.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r1-long-v70k.png](../../.playwright-mcp/dec29/xgrid/r1-long-v70k.png)

<a id="gr-12"></a>
#### GR-12 (Low) On PostgreSQL, a typo is answered with a missing-permission message that gives no line

- **Now:** Fixed. A typo is answered with its line, its column and the message of the PostgreSQL parser, and a click takes you there. It no longer reads as a missing permission.
- **Steps:** (1) Connect to PostgreSQL as a user without "Run administration statements" (2) Run SELECT \* FRM orders;. (3) Open Messages.
- **Expected:** Line, column and the parser's message, as on SQL Server.
- **What happens:** In Team mode a user without "Run administration statements" runs a long PostgreSQL script with one typo, for example SELECT \* FRM orders;. Messages shows only "AKML could not read this script, so it cannot check it, and your role cannot run administration statements. Nothing was run." It does not say which line is wrong or what the parser found, and it points the user to a permission. The same typo on SQL Server gives "Line 1, column …: Incorrect syntax near …".
- **Cause:** src/AkmlSql.PostgreSql/Language/PgStatementClassifier.cs:37.
- **Suggested fix:** In PgStatementClassifier.Classify return StatementClassification.UnparseableWith with one StatementSyntaxError built from parsed.Error's Line, Column and Message.
- **Limit:** The severity is the code reviewer's, not measured. It needs scripts/pg-test-server.ps1 -Action Start and a repeat of the steps above.
- **New in this PR:** yes. **Checked:** from the code only; it needs a PostgreSQL server.

<a id="gr-13"></a>
#### GR-13 (Low) Double-clicking a computed column does nothing and gives no reason

- **Now:** Fixed. Every cell that cannot be edited says why, in its tooltip and in a message when you try: it is computed, the server numbers it, or it is part of the key that finds the row.
- **Where:** Editor &gt; results grid, Northwind_AutoTest table with a computed column, light and dark.
- **Steps:** (1) SELECT \* from a table with a computed column (Total AS Price \* Qty) (2) Double-click a cell in Total.
- **Expected:** A short reason such as 'Total is computed and cannot be edited', or a visible read-only look.
- **What happens:** Nothing happens, while the line above the grid says 'Double-click a cell to edit.' The cell has no title and no aria-readonly.
- **Cause:** src/AkmlSql.Web/Shared/ResultSetGrid.razor:1716: BeginEdit returns silently when IsCellEditable is false.
- **Suggested fix:** Show the reason where BeginEdit refuses the column, as the grid already does for NOT NULL.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/grid-dark.png](../../.playwright-mcp/dec29/classic-ai/grid-dark.png)

<a id="gr-14"></a>
#### GR-14 (Low) At tablet width Apply and Discard stand outside the window until the whole page is scrolled sideways

- **Now:** Fixed. Discard, Apply and + Row stay inside the window down to phone width, and the page does not scroll sideways. The status bar wraps below 900 px.
- **Where:** /editor &gt; results grid, light, 768x900, dev and analyst on AutoTest sandbox.
- **Steps:** (1) As dev set the window to 768 px wide (or load the page at that width) and connect to AutoTest sandbox. (2) Run SELECT Id, Name, Qty, Price, MadeOn FROM dbo.akml_uitest_member_items ORDER BY Id; and change one cell. (3) Look for Discard and Apply under the grid.
- **Expected:** The bar with the pending changes fits the window: the change is worth nothing until Apply is pressed.
- **What happens:** Only "1 pending change" is visible; Discard, Apply and + Row are cut off to the right and nothing hints at them. Scrolling the page sideways (wheel, or Tab onto the buttons) brings them into view.
- **Measured:** window 768 px, page content 968 px wide; Discard x 810-874, Apply x 882-936, + Row x 876-936; after scrolling sideways by 200 px Apply x 682-736; it starts below about 970 px.
- **Cause:** src/AkmlSql.Web/Services/IWorkspaceLayoutStore.cs:14 - EditorMinWidth = 920 keeps the editor column at 920 px after both side panels are folded.
- **Suggested fix:** Let the editor column shrink to the window once both side panels are folded, or keep the pending-changes bar sticky at the visible right edge.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [member/06c-dev-768-pending.png](../../.playwright-mcp/dec29/member/06c-dev-768-pending.png)

<a id="gr-15"></a>
#### GR-15 (Low) Search in History does nothing until Enter is pressed, and nothing says so

- **Now:** Fixed. The list follows the search box shortly after the last key. Enter still searches at once.
- **Where:** /history &gt; search box, light, 1440x900, dev.
- **Steps:** (1) As dev open History and type "made on" in the search box. (2) Wait, then press Enter.
- **Expected:** The list narrows while typing, as the search in Saved queries does, or the box says "press Enter".
- **What happens:** All rows stay in the list for as long as one waits; only Enter filters. It looks as if every query matched.
- **Measured:** 16 rows 5.5 s after typing; 2 rows after Enter.
- **Cause:** src/AkmlSql.Web/Pages/History.razor:783-792 - OnSearchInput only stores the text; LoadAsync runs only from OnSearchKey on Enter.
- **Suggested fix:** Load after a short pause in typing, or add "press Enter to search" to the placeholder.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [member/11-history-search.png](../../.playwright-mcp/dec29/member/11-history-search.png)

<a id="gr-16"></a>
#### GR-16 (Low) Refusals of a statement never say who can help, and repeat the same closing sentence on every line

- **Now:** Fixed. Each refused statement has its own line with the reason, and a procedure is named as you typed it. Above the list it says once "Nothing in the script was run." and "An administrator can change your access."
- **Where:** /editor &gt; Messages after a refused script, analyst and reader, AutoTest sandbox.
- **Steps:** (1) As analyst run 30 lines of INSERT dbo.akml_uitest_member_log (Note) VALUES (...);. (2) Then run akml_uitest_member_proc; on its own.
- **Expected:** What was refused and why per line, once "Nothing in the script was run.", and once whom to ask ("Ask an administrator."), as the sign-in page already says for a disabled account.
- **What happens:** Statement, permission and line are named correctly, but no refusal says who can change it. "Nothing in the script was run." stands 30 times. The procedure is named in capitals the user did not type: "AKML_UITEST_MEMBER_PROC needs ...".
- **Measured:** 30 statements: 30 messages, 30 times the same closing sentence, 0 times whom to ask.
- **Cause:** src/AkmlSql.Core/Team/StatementRefusalTexts.cs:16 (NothingRunSuffix is added to every refusal; there is no sentence about whom to ask).
- **Suggested fix:** Put one last line under the refusals: "Nothing in the script was run. An administrator can change your access." and take the suffix off the single lines.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/01-analyst-many.png](../../.playwright-mcp/dec29/member/01-analyst-many.png)

<a id="gr-17"></a>
#### GR-17 (Low) The command palette offers "AI panel" to a role without AI; choosing it does nothing and gives no reason

- **Now:** Fixed. The reason stands under the command, "Your role does not include AI assistance.", and is read out when you press Enter. Other commands that cannot run give their reason the same way.
- **Where:** /editor &gt; Ctrl+P &gt; "ai panel", light, 1440x900, reader (role without "Use AI assistance")
- **Steps:** (1) As reader press Ctrl+P and type ai panel. (2) Press Enter.
- **Expected:** The command is not offered, as everywhere else on the page, or the row says "Your role does not include AI assistance."
- **What happens:** The row is there, looks chosen, and Enter does nothing: the palette stays open without a word. Listing the command as switched off is intended, but its reason exists only as a tooltip under the mouse.
- **Measured:** layout before and after Enter identical (260px 6px 1150px 0px 24px); messages 0.
- **Cause:** src/AkmlSql.Web/Services/WorkspaceViewActions.cs:53 registers the command with a reason, while the View menu removes it (Pages/Editor.razor:2871); src/AkmlSql.Web/Shared/CommandPalette.razor shows WhyUnavailable only as title and RunAsync returns silently.
- **Suggested fix:** Show action.WhyUnavailable as text in the selected row of the palette; that also explains every other unavailable command.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/17b-aipanel-0.png](../../.playwright-mcp/dec29/member/17b-aipanel-0.png)

<a id="lq"></a>
### LQ: Saved queries

<a id="lq-1"></a>
#### LQ-1 (Medium) Opening a saved query that is already open in a tab shows the old text and does not say that a newer version exists

- **Now:** Fixed. Open brings the tab up to the newest version, and a message names the version and, in Team mode, who saved it. A tab with unsaved changes asks first: "Keep my changes" (the default) or load the newer version.
- **Where:** /saved-queries &gt; Open (also double-click and Open saved query), light, 1440x900, dev and dev2.
- **Steps:** (1) As dev open "Recent orders" from Team reports and leave the tab unchanged. (2) As dev2 change and save the same query, or as dev restore an older version from Versions. (3) As dev press Refresh on Saved queries: the preview shows the new text. (4) Press Open on that row. (5) Press Ctrl+S.
- **Expected:** The editor shows the version the list and preview show, or says that this tab holds an older version and offers to load the newer one.
- **What happens:** The tab with the old text is shown, and nothing says that a newer version exists. It also happens to one person alone: after restoring an older version, the preview shows the restored text but Open shows the text from before. The old text can be run by mistake. Saving it is safe, because "Saved meanwhile" then appears, and closing and opening the tab again shows the new text.
- **Measured:** Own restore: preview version 3, tab still version 2. Colleague: preview version 3, tab version 2. 0 messages.
- **Cause:** src/AkmlSql.Web/Services/LibraryEditorFlow.cs:209-214: OpenAsync returns the open tab before it asks the engine for the query, so the version in the tab is never compared.
- **Suggested fix:** Read the query first. If the tab is unmodified, load the newer text and version into it; if it is modified, show it and say that version N was saved meanwhile.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/04-dev-open-stale.png](../../.playwright-mcp/dec29/library/04-dev-open-stale.png)

<a id="lq-2"></a>
#### LQ-2 (Medium) One large saved script makes search say "No saved query matches" for common words, although there are matches

- **Now:** Fixed. The page says "Searching…" until the answer is there, and "No saved query matches" only when nothing was found. A script of several megabytes no longer holds the search up.
- **Where:** /saved-queries &gt; search, dev with one 3 MB .sql file in My queries; also user arabic with growing data scripts.
- **Steps:** (1) Import a data script of about 3 MB (60,000 lines; up to 10 MB is accepted). (2) Type select in the search box. (3) Wait. (4) Type a word that is not in the script, for example dbo.
- **Expected:** Results within a second, or a sign that the search is still running.
- **What happens:** The page says "No saved query matches “select”." while the preview beside it shows a query with SELECT. With a 3 MB script nothing arrived within 25 seconds, and no sign of work is shown. Other words answer in about 0.3 s. The script counts for everyone who can see its folder, and the engine goes on with a search after the page has given up on it. Every normal search also flashes "No saved query matches" until its answer arrives.
- **Measured:** Search time by size of the largest saved query: up to 166 KB about 0.4 s; 415 KB 0.6 s; 830 KB 1.6 to 1.8 s; 1.6 MB 5 to 6 s; 3 MB no answer in 25 s. After it the engine was idle again within about 40 s in one run, and still busy minutes later in the other.
- **Cause:** src/AkmlSql.Engine/Team/Library/LibraryStore.cs:124: snippet(queries_fts, -1, …) scores every occurrence of the word against every other one, so time grows with the square of the hits in one text. src/AkmlSql.Web/Pages/SavedQueries.razor:132-135 prints the empty text whenever _searchResult is null, also while the search runs.
- **Suggested fix:** Build the excerpt from the first match only (or index and excerpt a bounded part of the text), cancel a search that was replaced, and show "Searching…" until the reply arrives.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/23-search-select.png](../../.playwright-mcp/dec29/library/23-search-select.png)

<a id="lq-3"></a>
#### LQ-3 (Medium) Double-clicking the bin icon deletes two saved queries, because the next row slides under the pointer

- **Now:** Fixed. A double click on the bin deletes one query; the second click deletes nothing. After a single press the keyboard is on the name of the next query, not on its Delete button.
- **Where:** /saved-queries &gt; row &gt; Delete, light, 1440x900, dev2 with 300 queries.
- **Steps:** (1) Open a folder with several queries. (2) Double-click the bin icon of a row (or press Enter twice on it).
- **Expected:** One query is deleted.
- **What happens:** Two queries are deleted. There is no confirmation, and after the first delete the next row takes the same place and also receives the keyboard focus on its own Delete button. The second message covers a query the person never chose. Both can be restored from Recently deleted if it is noticed. In a shared folder they are the team's queries.
- **Measured:** Double-click: 0004 and 0005 gone. Two clicks 180 ms apart: 0006 and 0007. Enter twice: 0010 and 0011.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:446-448 and 558-565: DeleteAsync has no guard while a delete runs, and the rows at 424-428 have no @key, so the button element is reused for the next query.
- **Suggested fix:** Give each row @key="query.Id", ignore a second click while a delete is running, and put focus on the row rather than on the next Delete. An Undo in the message would help as well.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/07-dblclick-delete.png](../../.playwright-mcp/dec29/library/07-dblclick-delete.png)

<a id="lq-4"></a>
#### LQ-4 (Medium) Choosing a menu command with Enter reopens the menu or cancels its dialog, so a folder cannot be deleted by keyboard

- **Now:** Fixed. Enter runs the command once and the menu closes. The dialog it opens stays open with the keyboard inside, so a folder can be deleted, renamed or moved without the mouse.
- **Where:** /saved-queries &gt; folder actions and row "More" menus; also the editor's View menu, all themes, keyboard only.
- **Steps:** (1) Open a folder, move to Folder actions and press Enter. (2) Press ArrowDown to Delete folder… and press Enter. (3) Repeat with a row's More menu and Rename….
- **Expected:** The menu closes and the dialog stays open with focus inside.
- **What happens:** Delete folder… failed every time: the confirmation closed at once, or the menu opened again on top of it. With Rename… the menu sometimes opened again over the dialog and took the keys typed there. Duplicate, Download and Move to also reopened the menu. Space and the mouse work.
- **Measured:** Delete folder… 0 of 5 worked. Rename…: menu reopened in 3 of 7. Events: keydown Enter on the item, focus to the opener, focus to Cancel, keypress Enter on Cancel, click on Cancel.
- **Cause:** src/AkmlSql.Web/Shared/ContextMenu.razor:154-157 and 216-223: Enter is handled on keydown, focus is moved while the key is still down, and the browser then gives the rest of the same key press to the newly focused button.
- **Suggested fix:** Stop the default action of Enter in the menu (as the PR does for dialogs with suppressEnterDefault in akml-ui.js), or run the command on keyup or click.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [library/08-rename-menu-behind.png](../../.playwright-mcp/dec29/library/08-rename-menu-behind.png)

<a id="lq-5"></a>
#### LQ-5 (Medium) The Save, Saved meanwhile and Open saved query dialogs let Tab leave them and do not give focus back to the editor

- **Now:** Fixed. Tab stays inside the three dialogs and Escape closes them. When one closes, the keyboard is back where it was; after opening a query it is in the text of that query.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+Q; Ctrl+K, Ctrl+O; the conflict dialog, all themes, keyboard.
- **Steps:** (1) Press Ctrl+K, Ctrl+Q in the editor. (2) Press Tab six times. (3) Press Escape. (4) Open the dialog again, save with Enter and go on typing.
- **Expected:** Tab stays inside the dialog, Escape closes it, and typing continues in the query afterwards, as in Versions and Who has access.
- **What happens:** After Save, Tab goes to the page behind the dialog (Editor, Saved queries, Snippets) and Escape no longer closes it. After saving, opening from the picker, or any answer to Saved meanwhile, focus is on the page body, so what the person types is lost until he clicks in the editor.
- **Measured:** Tab order: Name, Folder, Description, Cancel, Save, body, nav-editor, nav-saved. Focus after a save, a pick and a conflict answer: body.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibrarySaveDialog.razor:121-126, LibraryConflictDialog.razor:41-46 and LibraryOpenPicker.razor:67-72 only focus the first control; stashFocus, trapTab and restoreFocus are used in LibraryVersionsDialog.razor:123 and FolderGrantsEditor.razor:116 only.
- **Suggested fix:** Use the same stashFocus / trapTab / restoreFocus calls in these three dialogs.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/01-after-save.png](../../.playwright-mcp/dec29/library/01-after-save.png)

<a id="lq-6"></a>
#### LQ-6 (Medium) In Open saved query, typing a name and pressing Enter quickly opens a different query

- **Now:** Fixed. Enter finishes the search for what you typed and opens its first match; a query with exactly that name comes first. When nothing matches, nothing opens.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+O &gt; type &gt; Enter, light, 1440x900, dev.
- **Steps:** (1) Press Ctrl+K, Ctrl+O. (2) Type Products list. (3) Press Enter right after the last letter.
- **Expected:** Products list opens, as in a command palette.
- **What happens:** The most recently changed query opens ("My scratch query"), because the list still shows what was there before typing. The tab name is the only hint. Someone who runs it without looking runs the wrong SQL.
- **Measured:** Enter up to about 160 ms after the last letter: wrong query (5 of 5). From about 210 ms: right query (6 of 6). A slow network or a slow search makes the window longer.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:81 waits 200 ms before searching, and :105-106 opens _items[_active] from the old list.
- **Suggested fix:** When Enter arrives while the text has changed since the last result, finish the search first and then open its first match (or nothing).
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/22-picker-wrong.png](../../.playwright-mcp/dec29/library/22-picker-wrong.png)

<a id="lq-7"></a>
#### LQ-7 (Medium) In Open saved query, pressing Enter on the Cancel button opens a query instead of cancelling

- **Now:** Fixed. Enter on Cancel closes the list and opens nothing. Only Enter in the search box opens the marked query.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+O &gt; Tab to Cancel &gt; Enter, light, 1440x900.
- **Steps:** (1) Press Ctrl+K, Ctrl+O. (2) Press Tab to reach Cancel. (3) Press Enter.
- **Expected:** The dialog closes and nothing opens.
- **What happens:** The marked query opens in the editor.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:13 and 105: the key handler is on the whole dialog, so Enter on any button inside it also picks the marked query.
- **Suggested fix:** Put the key handler on the search box, or ignore Enter when the focus is on a button.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/17-picker-cancel-enter.png](../../.playwright-mcp/dec29/library/17-picker-cancel-enter.png)

<a id="lq-8"></a>
#### LQ-8 (Medium) In Open saved query, the arrow keys move the mark out of sight in a long list

- **Now:** Fixed. The arrow keys scroll the list with the mark, so the marked query stays in sight. The search box and Cancel stay in place.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+O &gt; ArrowDown, 1440x900, dev2 with 300 queries.
- **Steps:** (1) Press Ctrl+K, Ctrl+O and type bulk. (2) Press ArrowDown 25 times.
- **Expected:** The list scrolls so that the marked query stays visible.
- **What happens:** The list does not scroll. After 17 rows the person no longer sees which query Enter will open.
- **Measured:** After 25 presses the marked row is at y 926-954; the visible list ends at y 702 and nothing is scrolled.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:99-104 change _active only; nothing scrolls the marked item into view.
- **Suggested fix:** Call scrollIntoView({ block: "nearest" }) on the active item after each move.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/17-picker-arrows.png](../../.playwright-mcp/dec29/library/17-picker-arrows.png)

<a id="lq-9"></a>
#### LQ-9 (Medium) In "Save to Saved queries", the name you are typing is overwritten when the server is not instant

- **Now:** Fixed. The dialog opens at once with the tab's name selected, and nothing replaces what you type. The folders follow a moment later; Save pressed before that waits for them.
- **Where:** /editor &gt; View &gt; Save to Saved queries… &gt; Name, light theme, 1440x900, dev, round trip of 200 ms or more.
- **Steps:** (1) Reach the server with a 200 ms round trip (100 ms each way) (2) View &gt; Save to Saved queries…; the dialog opens with an empty Name and an empty Folder and the caret in Name. (3) Type "Monthly report 100" at normal speed and press Save.
- **Expected:** The dialog opens with the tab's name selected and never changes what the user types.
- **What happens:** About one round trip after the dialog opens, the default name replaces the text typed so far and the rest is added to it. The queries were stored as "SQLQuery2thly report 100", "SQLQuery3onthly report 200" and "SQLQuery4y report 400".
- **Measured:** Wrong name in 3 of 3 saves at 200, 400 and 800 ms round trip; the dialog itself opens after 311, 827 and 1344 ms without any sign of work (3.3 s at 1.6 s round trip)
- **Cause:** src/AkmlSql.Web/Shared/Library/LibrarySaveDialog.razor:83-93: OnInitializedAsync awaits library.TreeAsync(), and Blazor calls OnParametersSet (:110-119, which sets _name, _folderId and _touched) only after that await, although the form is already on screen.
- **Suggested fix:** Load the tree after the first render (OnAfterRenderAsync, then StateHasChanged) instead of in OnInitializedAsync, so OnParametersSet fills the form before it is shown.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/26-savename-200.png](../../.playwright-mcp/dec29/resilience/26-savename-200.png)

<a id="lq-10"></a>
#### LQ-10 (Medium) Ctrl+S on a saved query with no changes writes a new, identical version

- **Now:** Fixed. Ctrl+S without changes saves nothing, and the status bar says "No changes to save" with the version number. When a colleague has saved a newer version, a message says so and how to load it. **Left:** With a script of several megabytes the answer can take about 2 seconds, and nothing is shown meanwhile.
- **Where:** / (editor) &gt; Ctrl+S on a tab linked to a saved query, light.
- **Steps:** (1) Open a saved query. (2) Press Ctrl+S twice without typing. (3) Open Versions.
- **Expected:** Nothing is saved, or "No changes to save".
- **What happens:** Each press makes a version with the same text. Habitual Ctrl+S pushes real versions out of the 100 that are kept, and every colleague who has the query open gets "Saved meanwhile" for a change that changed nothing.
- **Measured:** Two presses: version 1 to 3, all 9 characters.
- **Cause:** src/AkmlSql.Web/Services/LibraryEditorFlow.cs:52-63 has no check for a modified tab, and src/AkmlSql.Engine/Team/Library/LibraryStore.cs:436-446 does not compare the text.
- **Suggested fix:** Skip the request when the tab is unmodified, and let the engine return the current version when text, name and description are the same.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/12-versions-long.png](../../.playwright-mcp/dec29/library/12-versions-long.png)

<a id="lq-11"></a>
#### LQ-11 (Medium) A person with view access is told to copy the query to keep their changes, but the copy does not hold them

- **Now:** Fixed. Saving says "Your changes are not saved" and why, and offers "Save to Saved queries…". That saves the text of the tab, with your changes, as a query of your own.
- **Where:** / (editor) &gt; Ctrl+S on a view-only shared query; /saved-queries &gt; Copy to My queries, analyst, 1440x900.
- **Steps:** (1) As analyst open Customers by country from Team reports and add a line. (2) Press Ctrl+S and read the message. (3) Go to Saved queries and press Copy to My queries on that row, as the message says. (4) Open the copy.
- **Expected:** The advice leads to a saved copy that contains the changes, or the message offers that action itself.
- **What happens:** The copy holds the shared text; the added line is only in the tab, marked with \*. If the person now closes the tab, the work is gone. The way that works (Save as &gt; To Saved queries…) is not named anywhere in the message.
- **Measured:** Copy text is the 4 original lines; the added line is missing.
- **Cause:** src/AkmlSql.Engine/Team/Library/LibraryStore.cs:27 (ViewOnly text), and the same promise in src/AkmlSql.Web/Pages/SavedQueries.razor:122; CopyToMineAsync (SavedQueries.razor:593-599) duplicates the version on the server.
- **Suggested fix:** Say "Use Save as &gt; To Saved queries to keep your changes in My queries", or put a Save a copy button in the message.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/17-copy-without-edits.png](../../.playwright-mcp/dec29/library/17-copy-without-edits.png)

<a id="lq-12"></a>
#### LQ-12 (Medium) When a query you are editing is deleted or your access is removed, saving only says that it "does not exist"

- **Now:** Fixed. The message says that the query "was deleted, or you no longer have access to it", and that your changes are still in the tab. "Save to Saved queries…" keeps them. If you can restore the query, it says from where instead. **Left:** A Saved queries page that is already open in another window shows the lost query until you press Refresh or use that query.
- **Where:** / (editor) &gt; Ctrl+S and Close tab &gt; Save, dev2, light.
- **Steps:** (1) As dev2 open a query from Team reports and change it. (2) As dev remove dev2 in Who has access (or delete the query). (3) As dev2 press Ctrl+S. (4) Close the tab and choose Save.
- **Expected:** A message that says access was removed or that the query was deleted, that your text is still in this tab, and how to keep it.
- **What happens:** The same short error for both cases, untrue when only the access was removed, and no next step. Close tab &gt; Save shows the error again and the tab stays open. The list in Saved queries keeps the lost rows until Refresh. The text itself is not lost: Save as &gt; To Saved queries… works.
- **Cause:** src/AkmlSql.Engine/Team/Library/LibraryStore.cs:24 (NotFound for both cases) and src/AkmlSql.Web/Services/LibraryEditorFlow.cs:182-186, which shows reply.Message only.
- **Suggested fix:** For a linked tab, add the next step: "You can no longer save to this query. Your text is still here: use Save as to keep it", and unlink the tab or offer Save as directly.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/04-access-removed.png](../../.playwright-mcp/dec29/library/04-access-removed.png)

<a id="lq-13"></a>
#### LQ-13 (Medium) Search shows only the first 200 matches, and Open saved query only 50, without saying so

- **Now:** Fixed. When a list is cut, a line says how many of the matches it shows, with "Type more to narrow the list." This is so in the search of Saved queries and in "Open saved query".
- **Where:** /saved-queries &gt; search; Ctrl+K, Ctrl+O, dev2 with 300 queries.
- **Steps:** (1) With about 297 queries whose names start with "Bulk query", search for bulk query. (2) Scroll to the end.
- **Expected:** All matches, or a line such as "Showing 200 of 296".
- **What happens:** The list simply ends at Bulk query 0210. A person looking for 0250 concludes that it does not exist.
- **Measured:** 200 rows of about 296; no count or limit text. Picker: 50 of 296.
- **Cause:** src/AkmlSql.Web/Services/ILibraryService.cs:37 (limit 200) and src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:84-87 (50); the engine returns Total (src/AkmlSql.Engine/Team/Library/LibraryStore.cs:140) and src/AkmlSql.Web/Pages/SavedQueries.razor:132-135 does not use it.
- **Suggested fix:** Show "First 200 of N. Type more to narrow the list" when Total is larger than the rows shown.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/17-search-end.png](../../.playwright-mcp/dec29/library/17-search-end.png)

<a id="lq-14"></a>
#### LQ-14 (Medium) Deleting a folder permanently does not say that everything in it goes too, including queries deleted earlier

- **Now:** Fixed. The dialog says how many queries and subfolders are deleted with the folder, with all their versions, and how many of the queries were deleted earlier. It also says that the folder cannot be restored afterwards.
- **Where:** /saved-queries &gt; Recently deleted &gt; folder &gt; Delete permanently, dev.
- **Steps:** (1) Make a folder with two queries. (2) Delete one query: it appears in Recently deleted. (3) Delete the folder: the query disappears from Recently deleted, only the folder is listed. (4) Press Delete permanently on the folder and confirm.
- **Expected:** The dialog says that the folder, its subfolders and all queries in it are removed for good, with their number.
- **What happens:** The dialog says only "Delete Bin 48271 permanently? It cannot be restored afterwards, and its versions go with it." Afterwards both queries are gone for good, including the one deleted on its own, which was no longer visible anywhere.
- **Measured:** 2 of 2 queries destroyed; the dialog names 0.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:805-819 uses one text for queries and folders; src/AkmlSql.Engine/Team/Library/LibraryStore.cs:227-240 lists a deleted query only while its folder is not deleted.
- **Suggested fix:** For a folder say "This removes the folder and the N queries in it, including queries deleted from it earlier."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/15-purge-folder.png](../../.playwright-mcp/dec29/library/15-purge-folder.png)

<a id="lq-15"></a>
#### LQ-15 (Medium) With nested folders or a long folder name, the fields of Save to Saved queries run out of the dialog on both sides

- **Now:** Fixed. The boxes stay inside the dialog. A long path is cut in its box and written out in full below it.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+Q, all themes, 1440x900, dev with an 8-level folder and a 100-character shared folder.
- **Steps:** (1) Have a folder whose full path is longer than about 55 characters. (2) Press Ctrl+K, Ctrl+Q.
- **Expected:** The three boxes end inside the dialog, and a long path is cut inside its box.
- **What happens:** The folder box grows to its longest option and pulls Name and Description with it. The right end of every box, the arrow of the folder list and the left margin are cut off, and the dialog scrolls sideways.
- **Measured:** Dialog 500-940; Name and Folder 501-2306 (1805 px wide); body scrollWidth 1837 for clientWidth 438.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/library.css:154: .akml-library-form is a grid whose only column cannot get narrower than the widest option. The same fault was corrected in both access dialogs (TV2) but not here.
- **Suggested fix:** grid-template-columns: minmax(0, 1fr) on .akml-library-form, and width: 100%; min-width: 0 on its select.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/27-save-geometry.png](../../.playwright-mcp/dec29/library/27-save-geometry.png)

<a id="lq-16"></a>
#### LQ-16 (Medium) Renaming a saved query makes the person who renamed it the author of the last text

- **Now:** Fixed. A rename changes only the name. The list and Versions still show who wrote the text, and when. **Left:** Where an earlier rename had already replaced the author, the wrong name stays.
- **Where:** /saved-queries &gt; Versions, shared folder, dev and dev2.
- **Steps:** (1) As dev2 change and save a shared query (version 2 is listed "By Dawood Developer"). (2) As dev rename the query. (3) Open Versions.
- **Expected:** Version 2 still says Dawood Developer.
- **What happens:** Version 2 now says Dina Developer and has the time of the rename. The next save stores this for good, so the team can no longer see who wrote that SQL.
- **Cause:** src/AkmlSql.Engine/Team/Library/LibraryStore.cs:484: Rename writes modified_by and modified_utc, and Versions (:164) and SaveNewVersion (:463-465) read these as the author of the current text.
- **Suggested fix:** Leave modified_by and modified_utc alone on a rename, or keep the author of the text in its own column.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/05-versions-author.png](../../.playwright-mcp/dec29/library/05-versions-author.png)

<a id="lq-17"></a>
#### LQ-17 (Medium) In high contrast, the row under the mouse in Open saved query is black text on black

- **Now:** Fixed. The query under the mouse keeps its colours and gets a dashed outline, so its name can be read.
- **Where:** / (editor) &gt; Ctrl+K, Ctrl+O, high contrast, 1440x900.
- **Steps:** (1) Set the high contrast theme. (2) Press Ctrl+K, Ctrl+O. (3) Move the mouse over any row but the first.
- **Expected:** The name under the mouse is readable.
- **What happens:** The row turns solid black and its name disappears, exactly on the row about to be clicked.
- **Measured:** Background rgb(0,0,0), text rgb(0,0,0): contrast 1:1.
- **Cause:** src/AkmlSql.Web/Pages/Editor.razor:578 (.akml-picker-item:hover) changes only the background; library.css:160-161 inverts the text for .is-active but not for :hover.
- **Suggested fix:** Add .akml-picker-item:hover and its .akml-picker-code to the high-contrast rule in library.css:160-161.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/27-hc-hover.png](../../.playwright-mcp/dec29/library/27-hc-hover.png)

<a id="lq-18"></a>
#### LQ-18 (Medium) At 200% zoom Saved queries leaves only a strip for the folders and one row for the queries

- **Now:** Fixed. The page scrolls, and the folders, the queries and the text keep a usable height. What you choose is brought into view. On a very narrow screen everything stands in one column.
- **Where:** /saved-queries at 200% zoom on a 1440x900 screen (720x450 CSS px), dark and light, dev.
- **Steps:** (1) Open Saved queries in a 1440x900 window. (2) Zoom the browser to 200%.
- **Expected:** The page scrolls, and the folder list and the query list keep a usable height.
- **What happens:** The three panels are stacked but still squeezed into the window height. The folder list shows one and a half folders and the query list one query, each in its own small scroll box, although 'No saved query selected' below them takes more room than either. Shared folders and Recently deleted are out of sight with nothing that shows they exist.
- **Measured:** Folder list 48 px of 135 px, query list 57 px of 96 px, empty preview 84 px.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/library.css:49 (.akml-library height: 100%) with :69-71 (at 960 px or less the panels become rows of the same fixed height)
- **Suggested fix:** Under 960 px let the page grow (height: auto on .akml-library, no inner scroll on the tree and the list), as the Administration pages do.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/zoom-dev_saved-queries-dark.png](../../.playwright-mcp/dec29/visual/zoom-dev_saved-queries-dark.png)

<a id="lq-19"></a>
#### LQ-19 (Low) Two very quick Ctrl+S presses on a saved query raise a version conflict with the user's own first save

- **Now:** Fixed. The second Ctrl+S waits for the first and saves again only when you typed something since. Pressing it twice quickly no longer brings up "Saved meanwhile".
- **Where:** /editor &gt; Ctrl+S on a tab linked to a saved query, light theme, 1440x900, dev.
- **Steps:** (1) Open a saved query from Saved queries and change its text. (2) Press Ctrl+S two times within 150 ms.
- **Expected:** One save, or a second save that waits for the first.
- **What happens:** A "Saved meanwhile" dialog says the query "was saved again after you opened it: version 3 is newer than your version 2" and offers Save as a copy / Save mine as the newest version, as if somebody else had saved it. It takes the keyboard while the user is still typing. Nothing is lost.
- **Measured:** A small script next to the server: only when the two presses are almost at the same moment. With a 200 ms round trip: also at 150 and 300 ms apart. With a 2 MB script: 31 of 32 double presses.
- **Cause:** src/AkmlSql.Web/Services/LibraryEditorFlow.cs:52-63 and 138-146: SaveAsync has no guard for a save in progress and sends the old BaseVersion again; src/AkmlSql.Engine/Team/Library/LibraryStore.cs:55,463-475 keeps 100 versions and does not compare the text.
- **Suggested fix:** Keep one save per tab in flight (let the second wait for it), and send nothing when the text equals the saved baseline.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/14-ctrls-linked.png](../../.playwright-mcp/dec29/resilience/14-ctrls-linked.png)

<a id="lq-20"></a>
#### LQ-20 (Low) Recently deleted does not let you read a deleted query, and shows the last change instead of the deletion date

- **Now:** Fixed. A click on a deleted query shows its text, and its row says when it was deleted and from which folder. The message after Restore names the folder it went back to.
- **Where:** /saved-queries &gt; Recently deleted, dev.
- **Steps:** (1) Delete a query. (2) Open Recently deleted and click the row.
- **Expected:** The text can be read before choosing Restore or Delete permanently, and the row says when it was deleted and from which folder.
- **What happens:** Clicking does nothing, although the pane beside it says "Select a saved query to see its text here." (or keeps the text of another query). The row shows version and last change; only folders show "Deleted …", so the 30 days cannot be judged. After Restore, the message does not say where the query went.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:484-496: the row is a span without a click handler and prints ModifiedUtc.
- **Suggested fix:** Print "Deleted &lt;date&gt; from &lt;folder&gt;", and let a click show the text read-only.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/18-deleted-list.png](../../.playwright-mcp/dec29/library/18-deleted-list.png)

<a id="lq-21"></a>
#### LQ-21 (Low) Search results and the picker do not show the folder, so two queries with the same name look identical

- **Now:** Fixed. Each search result and each row of "Open saved query" shows the path of its folder. "Open saved query" also shows the date and, in Team mode, the author.
- **Where:** /saved-queries &gt; search; Ctrl+K, Ctrl+O, 1440x900.
- **Steps:** (1) Keep a query of the same name in My queries and in a shared folder (or two copies in one folder). (2) Search for it, or open the picker.
- **Expected:** Each result says where it is.
- **What happens:** Search results show version, date and author but no folder. The picker shows only the name, and next to it often the same name again; no folder, date or author. The picker's search box is also only 180 px wide in a 440 px dialog.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:32-33 and src/AkmlSql.Web/Pages/SavedQueries.razor:433 (Meta has no folder).
- **Suggested fix:** Add the folder path to the meta line of a search result and to the right side of the picker row.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/02-picker.png](../../.playwright-mcp/dec29/library/02-picker.png)

<a id="lq-22"></a>
#### LQ-22 (Low) Importing while Recently deleted or Shared folders is shown puts the files in My queries without saying so

- **Now:** Fixed. The message names the folder the files went to, and the page shows that folder. The tooltip of "Import .sql files" names it before you choose the files.
- **Where:** /saved-queries &gt; Recently deleted &gt; Import .sql files.
- **Steps:** (1) Open Recently deleted. (2) Import one .sql file.
- **Expected:** The message names the folder, and the page shows it.
- **What happens:** The message says "Imported 1." and the list does not change. The tooltip promises "into the folder shown". The file is in My queries.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:825 passes no folder and the engine uses My queries; the text comes from src/AkmlSql.Web/Services/ILibraryService.cs:132-138.
- **Suggested fix:** "Imported 1 to My queries.", and select that folder after the import.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/11-import-on-deleted.png](../../.playwright-mcp/dec29/library/11-import-on-deleted.png)

<a id="lq-23"></a>
#### LQ-23 (Low) Choosing more than 500 files to import does nothing and says nothing

- **Now:** Fixed. A message says that 500 files at a time is the limit, how many you chose, and that nothing was imported. While an import runs, the button says "Importing…".
- **Where:** /saved-queries &gt; Import .sql files, 501 files.
- **Steps:** (1) Press Import .sql files. (2) Select 501 files.
- **Expected:** The first 500 are imported, or a message gives the limit.
- **What happens:** No message and no change. The page raises an unhandled error that only the browser console shows.
- **Measured:** Console: "The maximum number of files accepted is 500, but 501 were supplied."
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:828: GetMultipleFiles(500) throws and ImportAsync does not catch it.
- **Suggested fix:** Check e.FileCount first and say "Choose up to 500 files at a time."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/11-501.png](../../.playwright-mcp/dec29/library/11-501.png)

<a id="lq-24"></a>
#### LQ-24 (Low) Saved queries forgets the open folder and the place in the list after a visit to the editor

- **Now:** Fixed. The page comes back to the folder, the search words and the place in the list where you left it, also with Back. Refresh leaves the list where it is.
- **Where:** /saved-queries &gt; Open &gt; back to Saved queries.
- **Steps:** (1) Open a shared folder and scroll down. (2) Press Open on a query. (3) Go back to Saved queries.
- **Expected:** The same folder and place.
- **What happens:** My queries at the top. Working through the queries of one folder means finding the folder again each time. Refresh also scrolls the list to the top.
- **Measured:** Scroll position 9000 to 0.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor keeps the selected folder (_node) only in the page component.
- **Suggested fix:** Keep the folder in the address (?folder=…), which also makes a link to a folder possible.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/02-opened.png](../../.playwright-mcp/dec29/library/02-opened.png)

<a id="lq-25"></a>
#### LQ-25 (Low) The Move to menu cuts the end of folder paths, so different folders read the same, and cut folder names have no tooltip

- **Now:** Fixed. A long path is shortened in the middle, so the last folder can be read; only a very long name loses its end. The tooltip shows the whole path, and folder names in the tree have a tooltip too.
- **Where:** /saved-queries &gt; More &gt; Move to; folder tree, 1440x900.
- **Steps:** (1) Have folders nested three or more levels deep. (2) Open More &gt; Move to on a query.
- **Expected:** The last folder of the path is readable.
- **What happens:** Six targets read "My queries / Level 1 of the nesting test folder / …". No tooltip in the menu or on cut names in the tree.
- **Measured:** 310 px shown of 493 to 1766 px needed; title empty on 8 of 8.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/shell.css:461 (menu label) and src/AkmlSql.Web/Shared/Library/LibraryTree.razor:67 (no title).
- **Suggested fix:** Give both a title with the full text, and shorten the path in the middle, not at the end.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/30-move-menu.png](../../.playwright-mcp/dec29/library/30-move-menu.png)

<a id="lq-26"></a>
#### LQ-26 (Low) After a rename or a change of folder, the text pane still shows the old query, and focus jumps to another query's button

- **Now:** Fixed. The text pane takes the new name at once, and the keyboard stays on the renamed query. When you choose another folder, the pane is empty.
- **Where:** /saved-queries &gt; text pane, dev.
- **Steps:** (1) Select a query and rename it. (2) Look at the text pane and press Enter or Space. (3) Select another folder or Recently deleted.
- **Expected:** The pane shows the new name, focus stays on the renamed query, and the pane empties with the folder.
- **What happens:** The pane keeps the old name. Focus is on More actions of a different query. In another folder the pane still shows the query of the first folder.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:567-577 reloads the list only; _preview is not refreshed; rows without @key (424-428) hand the button to another query.
- **Suggested fix:** Update the preview after a rename, clear it when the folder changes, and key the rows.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/04-after-rename.png](../../.playwright-mcp/dec29/library/04-after-rename.png)

<a id="lq-27"></a>
#### LQ-27 (Low) While reviewing someone, Shared folders says there are none and suggests a button that is not there

- **Now:** Fixed. In a review the Shared folders entry is gone. A line below the folders says "Shared folders are not part of a review." and links to Administration.
- **Where:** /saved-queries &gt; Whose saved queries: Dina Developer &gt; Shared folders, owner.
- **Steps:** (1) As owner choose Dina Developer in the review list. (2) Select Shared folders.
- **Expected:** Something like "Shared folders are not part of this review".
- **What happens:** "No shared folders. New shared folder makes one and lets you choose who can use it.", although she owns three shared folders and the New shared folder button is hidden.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:139-142 and 525-528: SharedEmptyReason does not look at _forUserId.
- **Suggested fix:** Leave the Shared folders node out during a review, or say that shared folders are listed in Administration.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/14-review-shared.png](../../.playwright-mcp/dec29/library/14-review-shared.png)

<a id="lq-28"></a>
#### LQ-28 (Low) A reviewed query opened in the editor carries no sign that it belongs to someone else

- **Now:** Fixed. The tab has "(copy)" after its name. A message says whose query it is, that Save downloads it as a file, and that the original does not change.
- **Where:** /saved-queries review &gt; Open &gt; editor, owner.
- **Steps:** (1) As owner review Dina Developer and press Open on My scratch query. (2) Type and press Ctrl+S.
- **Expected:** The tab or status bar says whose query it is and that it is a copy.
- **What happens:** The tab reads "My scratch query" like any other and no message appears. Ctrl+S downloads a file, with no reason given.
- **Cause:** src/AkmlSql.Web/Services/LibraryEditorFlow.cs:221-222 opens the text unlinked, without a notice.
- **Suggested fix:** Set a status message: "Opened a copy of Dina Developer's query. Saving does not change hers."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/14-review-opened.png](../../.playwright-mcp/dec29/library/14-review-opened.png)

<a id="lq-29"></a>
#### LQ-29 (Low) Administration &gt; Shared folders: "Open Saved queries" does not open the folder, and saving access gives no confirmation

- **Now:** Fixed. "Open in Saved queries" opens that folder. Saving access is confirmed with the folder's name, and the column is called "Who has access", like the button and the dialog.
- **Where:** /admin/folders, owner, light, 1440x900.
- **Steps:** (1) Press Open Saved queries in the Payroll drafts row. (2) Go back, press Who has access, change it and save.
- **Expected:** The folder opens, and a message confirms the change, as in Saved queries ("Saved who has access to the folder.").
- **What happens:** The link lands on the administrator's own My queries. Saving access closes the dialog without a message. The column is called "Grants" while the button and the dialog say "Who has access".
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminFolders.razor:16 (Grants), :25 (href="saved-queries") and :77 (SavedAsync).
- **Suggested fix:** Link to the folder, show the same message, and name the column "Who has access".
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/19-admin-folders-after.png](../../.playwright-mcp/dec29/library/19-admin-folders-after.png)

<a id="lq-30"></a>
#### LQ-30 (Low) The suggested name in the save dialogs is not selected, so typing a name gives "SQLQuery1Top customers"

- **Now:** Fixed. The suggested name is selected in both save dialogs, so what you type replaces it.
- **Where:** / (editor) &gt; Save to Saved queries and Save as, all themes.
- **Steps:** (1) Press Ctrl+K, Ctrl+Q in a new query. (2) Type a name at once.
- **Expected:** The suggestion is replaced, as in other save dialogs.
- **What happens:** The new name is added after "SQLQuery1", and Enter saves it that way.
- **Measured:** Result: "SQLQuery1Top customers".
- **Cause:** src/AkmlSql.Web/Shared/Library/LibrarySaveDialog.razor:124 and src/AkmlSql.Web/Shared/DialogHost.razor:213 focus the box without selecting its text.
- **Suggested fix:** Select the text when the box gets its first focus.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/01-save-dialog.png](../../.playwright-mcp/dec29/library/01-save-dialog.png)

<a id="lq-31"></a>
#### LQ-31 (Low) The "Saved meanwhile" dialog does not say who saved, and "Save as a copy" drops the description

- **Now:** Fixed. The dialog says when the newer version was saved, and in Team mode also who saved it. "Compare the two texts" shows both side by side. "Save as a copy" keeps the description, and the query's connection and database, or those of the tab when it is connected through a saved connection.
- **Where:** / (editor) &gt; Ctrl+S &gt; Saved meanwhile, light.
- **Steps:** (1) Give a saved query a description. (2) Save it from another place, then change and save it in the first tab. (3) Choose Save as a copy. (4) Select the copy in Saved queries.
- **Expected:** The dialog names the person and time and lets you see the other text; the copy keeps the description.
- **What happens:** The dialog gives only version numbers, so the choice is made blind. The copy has no description, and no database or connection when the tab is not connected.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryConflictDialog.razor:16 and src/AkmlSql.Web/Services/LibraryEditorFlow.cs:164-176 (SaveAs request without Description).
- **Suggested fix:** Return who and when with the conflict and offer Compare; let the engine duplicate the header fields for the copy.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/04-conflict.png](../../.playwright-mcp/dec29/library/04-conflict.png)

<a id="lq-32"></a>
#### LQ-32 (Low) Deleting or moving a folder gives no message, and nothing says that a shared folder disappears for everyone

- **Now:** Fixed. Before a delete, the question says how many queries go with the folder and, for a shared folder, that everyone who has access loses it. Afterwards a message says where the folder went; a move has such a message too.
- **Where:** /saved-queries &gt; Folder actions &gt; Delete folder…, Move to; Recently deleted, dev and dev2.
- **Steps:** (1) Delete a folder and confirm. (2) As dev2 (edit access) choose Delete folder… on Team reports.
- **Expected:** A message such as "Moved X to Recently deleted", as for a query, and a warning that everyone with access loses the folder.
- **What happens:** The page jumps to My queries without a message and keyboard focus falls to the page. An editor gets the same dialog for the team's whole shared folder as for a private one. (The owner can restore it with its access list.)
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:779-793 (DeleteFolderAsync), :775-777 (move) and :805-819 (PurgeAsync) call only LoadAsync.
- **Suggested fix:** Add the same message as DeleteAsync, and for a shared folder the line "N people and roles lose access to it."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/15-editor-delete-root.png](../../.playwright-mcp/dec29/library/15-editor-delete-root.png)

<a id="lq-33"></a>
#### LQ-33 (Low) The message about a linked connection you cannot use is wrong for someone who never had it, and is cut off

- **Now:** Fixed. A message that can be read in full says "Opened without a connection" and why, for example that the connection "was deleted, or you do not have access to it". It stays for 20 seconds and asks you to connect the tab. **Left:** The message does not say which of the two it is, not even to an administrator, and by design it gives only the database of a connection you have no access to, not its name.
- **Where:** / (editor) after Open, status bar, 1440x900, user arabic.
- **Steps:** (1) As dev save a query linked to the AutoTest sandbox connection in Team reports. (2) As arabic, who was never given that connection, open it.
- **Expected:** "Opened without a connection: you do not have access to AutoTest sandbox."
- **What happens:** "Opened without a connection: you no longer have access to Northwind_AutoTest." It names the database, not the connection, says "no longer", and the status bar cuts it before the name. It disappears after about 12 seconds and the Schema pane says only "Not connected to a database."
- **Measured:** Message needs 503 px, 390 px shown; gone after 13 s.
- **Cause:** src/AkmlSql.Web/Services/LibraryEditorFlow.cs:47 and 247-252: the browser does not know the connection's name, so the database name is used.
- **Suggested fix:** Say "you do not have access to the connection it is linked to (database Northwind_AutoTest)", as a normal message instead of the status bar. The present sentence and its place are written in contracts/web-ui.md section 6, so change that too.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [library/28-arabic-at.png](../../.playwright-mcp/dec29/library/28-arabic-at.png)

<a id="lq-34"></a>
#### LQ-34 (Low) A double click on Open, Delete or Copy does the action twice or shows a false error

- **Now:** Fixed. One press does one thing. A double click opens one tab, deletes once without a false error, and makes one copy of a role; the button does not react again until the answer is there.
- **Where:** /saved-queries &gt; Open and Delete (dev); /admin/roles &gt; Copy (owner), light theme, 1440x900, localhost.
- **Steps:** (1) Saved queries: double click Open on a query. (2) Saved queries: double click Delete on a query. (3) Administration &gt; Roles: double click Copy on a role.
- **Expected:** One tab, one deletion, one copy; the button is busy until the answer.
- **What happens:** Open gives two tabs linked to the same saved query (by the code, a save in one will then conflict in the other; that step was not run). Delete succeeds but a red message says "The saved query or folder does not exist." next to "Moved … to Recently deleted.". Copy opens the editor with "A role with this name already exists." behind it, and on a slow link two copies are made ("Copy of Res role", "Copy of Res role (2)").
- **Measured:** 2 tabs from one double click; 1 false error per delete; 2 roles at 800 ms each way, 1 role plus an error on localhost.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:441,552 (OpenAsync, no busy flag; the delete button likewise) and src/AkmlSql.Web/Pages/Admin/AdminRoles.razor:140-146 (CopyAsync, no busy flag)
- **Suggested fix:** Ignore a second click while the first request runs (the busy flag Add user and Save role already have)
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/38-delete-dbl.png](../../.playwright-mcp/dec29/resilience/38-delete-dbl.png)

<a id="lq-35"></a>
#### LQ-35 (Low) In Versions, one failed Compare or Restore replaces the list with the error until the dialog is closed

- **Now:** Fixed. The reason stands above the list, which stays with your ticks, and it goes with the next try. When the versions cannot be read at all, "Try again" reads them again.
- **Steps:** (1) As dev2 (Edit on Team reports) open Saved queries, Team reports, Versions of a query, and tick an older version. (2) Meanwhile dev sets dev2 to View in the sharing of the folder. dev2 presses Restore this version. (3) For Compare: tick two versions, press Compare and let the connection drop before the answer. When the page is connected again press Compare, then Back to the list.
- **Expected:** The error stands above the list, the list and the ticks stay, and the error goes away with the next action that works.
- **What happens:** Restore: the table is gone and only "You have view access to this shared folder. Copy the query to My queries to save your changes." is left. Restore this version stays enabled for a tick nobody can see, and nothing changes after dev gives Edit back. Compare: only "Can't reach the AKML server." is left. The second Compare works, but Back to the list shows "Can't reach the AKML server." again instead of the list, although the page is connected.
- **Also:** After the failure the focus is gone, and Escape no longer closes the dialog.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryVersionsDialog.razor:194.
- **Suggested fix:** Show the message above the table instead of in place of it when versions are loaded, and set `_message = null` at the start of CompareAsync and RestoreAsync.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/9-run1-5-back-to-list.png](../../.playwright-mcp/dec29/xsnip/9-run1-5-back-to-list.png)

<a id="lq-36"></a>
#### LQ-36 (Low) Clearing the name in "Save to Saved queries" gives a red box and a grey Save button, and the form does not say why

- **Now:** Fixed. "Enter a name." stands under the Name box as soon as the box is empty.
- **Steps:** (1) In the editor choose View, Save to Saved queries… (or press Ctrl+K, Ctrl+Q). (2) Delete the suggested name. (3) Click the grey Save button, then press Tab in the Name box to leave it.
- **Expected:** "Enter a name." stands under the Name box as soon as the box is marked invalid.
- **What happens:** The box gets a red border and Save turns grey. No text appears, also not after clicking Save or leaving the box. "Enter a name." is only the tooltip of the grey button. It appears on the form only after Enter is pressed in the Name box.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibrarySaveDialog.razor:26.
- **Suggested fix:** Set `_touched = true` in the name's oninput handler, so that the message, aria-invalid and aria-describedby appear together.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/11-run1-1-cleared.png](../../.playwright-mcp/dec29/xsnip/11-run1-1-cleared.png)

<a id="lq-37"></a>
#### LQ-37 (Low) Saved queries for an administrator: the box that picks a person is as wide as the longest name and runs off small screens

- **Now:** Fixed. The box has a normal width on every screen and cuts a long name.
- **Where:** /saved-queries &gt; 'My saved queries' select (owner; 1440, 768 and 375 px)
- **Steps:** (1) Have an account with a long display name and username. (2) Sign in as the owner and open Saved queries at 768 or 375 px.
- **Expected:** The box keeps a normal width and cuts the long name; History's box does this.
- **What happens:** The box takes the width of its longest option. It dominates the header at 1440 px and leaves the window at 768 and 375 px, so its arrow is out of sight.
- **Measured:** 774 px wide at every size: right edge 798 at 768 and at 375 px.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:38 (class akml-select, no max width); History has max-width: 16rem on .akml-hist-select (Pages/History.razor:323-325)
- **Suggested fix:** Give #akml-library-review max-width: min(16rem, 100%) and text-overflow: ellipsis.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/review-saved-light-375.png](../../.playwright-mcp/dec29/visual/review-saved-light-375.png)

<a id="lq-38"></a>
#### LQ-38 (Low) Open saved query: the search box fills less than half of the dialog and touches the first row

- **Now:** Fixed. The search box is as wide as the list, with a gap below it.
- **Where:** /editor &gt; Ctrl+K, Ctrl+O (all themes)
- **Steps:** (1) Press Ctrl+K, Ctrl+O in the editor.
- **Expected:** The search box is as wide as the list, with a gap below it, as in the command palette.
- **What happens:** The box is 177 px wide in a 440 px dialog, and its focus ring lies on the first row.
- **Measured:** 177 px of 406 px available; 0 px between box and list.
- **Cause:** src/AkmlSql.Web/Shared/Library/LibraryOpenPicker.razor:16 (class akml-input without a full width); library.css has no rule for it.
- **Suggested fix:** Give the picker's input width: 100% and a bottom margin of 8 px.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/hc-picker-hover.png](../../.playwright-mcp/dec29/visual/hc-picker-hover.png)

<a id="lq-39"></a>
#### LQ-39 (Low) The single classic user sees 'by Owner' on every saved query

- **Now:** Fixed. Without Team mode no author is shown: not in the list, in Versions, in "Open saved query" or in the messages.
- **Where:** /saved-queries, classic mode without accounts.
- **Steps:** (1) Save a query. (2) Open Saved queries.
- **Expected:** No author where there is only one user.
- **What happens:** Each row reads 'Version 1 · 12/29/2026 20:07 by Owner'.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:533 adds the author whenever the engine sends one.
- **Suggested fix:** Leave 'by ...' out while Team mode is off.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/saved-queries-item.png](../../.playwright-mcp/dec29/classic-ai/saved-queries-item.png)

<a id="sn"></a>
### SN: Snippets, format styles and synced settings

<a id="sn-1"></a>
#### SN-1 (High) In Team mode, a snippet with a shortcode you already use replaces your other snippet for good, although the page says "Saving keeps both"

- **Now:** Fixed. Both snippets are kept, also when one is for SQL Server and the other for PostgreSQL, and when the second comes from a file. When 2 for the same kind of server share a shortcode, the page points it out and the editor offers both. **Left:** In SSMS, typing a shortcode that 2 of your SQL Server snippets share always expands the same one; to type the other, give it a shortcode of its own.
- **Steps:** (1) Team mode on, signed in as a normal user. Open Snippets, press New, shortcode mysels, title "First mysel", body SELECT 1 AS first_snippet; and Save. (2) Press New again, shortcode mysels, title "Second mysel", another body. Read the hint under Shortcode. Save. (3) Other database kind: filter SQL Server, New, save myselx. Filter PostgreSQL, New, type myselx with another body, Save. Then choose All databases. (4) File import: with your own snippet myself in the list, press Import and choose an .akmlsnippet file whose shortcode is also myself.
- **Expected:** Both snippets are kept, as the page says and as classic mode does. Otherwise the save is refused, or the page asks before it replaces one.
- **What happens:** Same kind: the hint says "Another of your snippets already uses “mysels”. Saving keeps both; choose another shortcode to tell them apart." After Save the status is "Saved 'mysels'." and only "Second mysel" is in the list. Other kind: no hint at all, status "Saved 'myselx'.", and the SQL Server snippet is gone. File import: status "Imported 'myself'." and your own snippet is replaced by the one in the file, with no question.
- **Cause:** src/AkmlSql.Engine/Snippets/SnippetLoader.cs:93.
- **Suggested fix:** In HandleSave, when {shortcode}.akmlsnippet already holds a snippet with a different id, write to a file name that includes the id (or the dialect and the id) instead of overwriting it. Until then, refuse the save and correct the page text.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/0-run1-same-2-warning.png](../../.playwright-mcp/dec29/xsnip/0-run1-same-2-warning.png)

<a id="sn-2"></a>
#### SN-2 (Medium) Importing this browser's data at first sign-in replaces account snippets that have the same shortcode

- **Now:** Fixed. Nothing in the account is replaced. A snippet whose shortcode is taken gets a free one, for example mysel_2, and the message after the import names it.
- **Steps:** (1) Case A: in a browser that was used in classic mode, have a snippet mysel ("Old one from this PC"). (2) On another browser sign in to the Team account and save a snippet mysel ("Current one"). (3) Sign in to the same account from the first browser and choose Import in "Bring this browser's data into your account?". Open Snippets. (4) Case B: in a classic browser have topn for SQL Server and topn for PostgreSQL, and two SQL Server snippets twin. Sign in to a Team account, choose Import and open Snippets.
- **Expected:** Nothing in the account is replaced without a question. A snippet whose shortcode is taken gets another name, as styles do, or is counted as skipped.
- **What happens:** Case A: the message is "Imported 1 items; 0 skipped." and the account now holds "Old one from this PC"; "Current one" is gone from the account. Case B: the message is "Imported 4 items; 0 skipped." and only two snippets are listed: topn (PostgreSQL) and twin ("Twin one").
- **Cause:** src/AkmlSql.Web/Services/ILegacyImport.cs:111.
- **Suggested fix:** Before saving, list the account's own snippets and give a colliding shortcode a free one (for example mysel_2), as styles already get "(imported N)". Fixing the engine's file naming would also stop the overwrite.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/1-b1-3-snippets.png](../../.playwright-mcp/dec29/xsnip/1-b1-3-snippets.png)

<a id="sn-3"></a>
#### SN-3 (Medium) In Team mode, changing a snippet's shortcode can put the old text back, or bring the old snippet back later

- **Now:** Fixed. The snippet has the new shortcode and the new text, and the old shortcode is gone. A deleted snippet stays deleted. **Left:** Old copies that earlier versions left behind are listed as snippets of their own; delete them by hand.
- **Steps:** (1) Team mode on. In Snippets save a new snippet zsel with body SELECT 1 AS old_text;. (2) Change the shortcode to asel and the body to SELECT 2 AS new_text; and press Save. (3) Look at the form and the list, reload the page, and type asel in the editor. (4) Other direction: save asel2, change it to zsel2 with a new body and Save. Then press Delete and confirm.
- **Expected:** The snippet has the new shortcode and the new text, the old shortcode is gone, and a deleted snippet stays deleted.
- **What happens:** zsel to asel: the status says "Saved 'asel'." while the list and the form show zsel with SELECT 1 AS old_text; again. After a reload it is still zsel. In the editor asel gives no suggestion and zsel still does. asel2 to zsel2: the save looks right, but after "Delete the snippet “zsel2”? This cannot be undone." the status is "Deleted 'zsel2'." and asel2 with the old text is in the list.
- **Also:** The same leftover file brings an old snippet back in the owner's account when Team mode is turned on after a rename in single-user mode.
- **Cause:** src/AkmlSql.Engine/Snippets/SnippetRequestHandler.cs:170.
- **Suggested fix:** In HandleSave, read the file path tracked for the snippet's id before saving. When the shortcode changed, delete that old file in the personal folder after the new one is written.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xsnip/2-run1-down-2-after.png](../../.playwright-mcp/dec29/xsnip/2-run1-down-2-after.png)

<a id="sn-4"></a>
#### SN-4 (Medium) "Publish to team" says "Published to team." but the team gets the last saved version, not what is on the screen

- **Now:** Fixed. With unsaved changes the page asks first, and "Save and publish" gives the team what is on your screen. If the save fails, nothing is published. This holds for snippets and for styles.
- **Where:** /snippets &gt; Publish to team and /styles &gt; Publish to team, light, 1440x900, pub (role with "Publish team content")
- **Steps:** (1) As pub create a snippet with body SELECT 1 AS Version; and press Save. (2) Change the body to SELECT 2 AS Version; and do not save. (3) Press Publish to team, then open Snippets as analyst in another browser and read the team snippet. (4) Same on Format styles: save a copy of Default, set Spaces per tab to 7, do not save, press Publish to team.
- **Expected:** The version on screen is published (saved first), or the page says that there are unsaved changes and asks.
- **What happens:** The page answers "Published to team." while the editor still shows version 2. The team receives version 1, and the style with 4 spaces instead of 7. On a new snippet that was never saved the button answers "Choose a style or snippet name without a path.", although a name was typed.
- **Measured:** snippet: screen SELECT 2, team SELECT 1; style: screen 7 spaces per tab, team 4.
- **Cause:** src/AkmlSql.Web/Pages/Snippets.razor:207 (PublishAsync) and src/AkmlSql.Web/Pages/Styles.razor:345 send only the id or name and never look at the unsaved state; src/AkmlSql.Engine/Team/Content/TeamContentService.cs publishes the stored file, and its SafeName check gives the "without a path" text for an empty name.
- **Suggested fix:** While there are unsaved changes, disable Publish to team with the reason "Save first", or save and then publish.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/13b-published-tcust2.png](../../.playwright-mcp/dec29/member/13b-published-tcust2.png)

<a id="sn-5"></a>
#### SN-5 (Medium) After a snippet's shortcode is changed, Publish to team still gives the team the old one

- **Now:** Fixed. The team gets the snippet with its new shortcode and text, in place of the one published before.
- **Steps:** (1) Team mode on, signed in with the right to publish. In Snippets save apub with body SELECT 1 AS old_text;. (2) Change the shortcode to zpub and the body to SELECT 2 AS corrected_text; and Save. The list and the form show zpub with the new text. (3) Press Publish to team and open the new entry in the Team group.
- **Expected:** The team gets the snippet as it is on screen: zpub with the corrected text.
- **What happens:** The status says "Published to team.", but the Team group shows apub with the old text beside your own zpub with the new text. Everything was saved before publishing.
- **Cause:** src/AkmlSql.Engine/Team/Content/TeamContentService.cs:36: the rename leaves two files with one id, and publishing takes the first one.
- **Suggested fix:** Remove the old file on rename (the same fix as for changing a shortcode).
- **New in this PR:** yes. **Checked:** seen live twice by one tester. **Screenshot:** [xsnip/x-publish-run1.png](../../.playwright-mcp/dec29/xsnip/x-publish-run1.png)

<a id="sn-6"></a>
#### SN-6 (Medium) "Remove from team" deletes a team snippet or style for everybody on one click, without a question and without a way back

- **Now:** Fixed. Removing asks first, names the item and says that it disappears for everyone. Whoever used a removed style is told that it is gone and that Format now uses Khamis Style; whoever published it keeps their own copy. **Left:** In a page another member has open, a removed snippet is still offered for about a minute, and a removed style is used until the page is loaded again.
- **Where:** /snippets and /styles &gt; Remove from team, admin2 (Administrator) on an item published by pub; analyst as a user of the style.
- **Steps:** (1) As pub publish a snippet and a style to the team. As analyst press "Use in editor" on the team style. (2) As admin2 (snippet) or pub (style) select the item and press Remove from team once. (3) As analyst reload the editor and look at the style box.
- **Expected:** A confirmation that names the item and says it disappears for the whole team; and the people who used the style are told that it is gone.
- **What happens:** One click removes it at once ("Removed from team."), also an item somebody else published. The file is deleted; nothing keeps a copy. After a reload the analyst's editor formats with "AKML Default", which is not the style they had before (Khamis Style), and nothing says so.
- **Measured:** dialogs 0; style box: "House style 2" before, "AKML Default" after the reload; messages 0.
- **Cause:** src/AkmlSql.Web/Pages/Snippets.razor:207 and src/AkmlSql.Web/Pages/Styles.razor:345 call the unpublish action straight from the button; UnpublishStyle/UnpublishSnippet in src/AkmlSql.Engine/Team/Content/TeamContentService.cs end in File.Delete.
- **Suggested fix:** Ask through the existing confirm dialog ("Remove X for everyone in the team?") before the unpublish call.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [member/13b-admin-removed-tcust2.png](../../.playwright-mcp/dec29/member/13b-admin-removed-tcust2.png)

<a id="sn-7"></a>
#### SN-7 (Low) Snippets keeps two columns on a phone, so the form is too narrow to use

- **Now:** Fixed. On a narrow window the list stands above the form, and both use the full width. Duplicate and Export are in reach, and a long shortcode is cut off instead of covering the title.
- **Where:** /snippets &gt; a snippet selected (375x812)
- **Steps:** (1) Open Snippets at 375 px. (2) Choose a snippet.
- **Expected:** List and form are stacked, as on Saved queries, History and Settings.
- **What happens:** The list keeps at least 280 px, the form gets about 59 px, and Duplicate and Export are outside the window.
- **Measured:** Form about 59 px wide; content reaches 512 px in a 375 px window.
- **Cause:** src/AkmlSql.Web/Pages/Snippets.razor:164 (grid-template-columns: minmax(280px, 32%) 1fr, no rule for narrow windows)
- **Suggested fix:** Under 720 px use one column.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/snippets-selected-high-contrast-375.png](../../.playwright-mcp/dec29/visual/snippets-selected-high-contrast-375.png)

<a id="ad"></a>
### AD: Administration

<a id="ad-1"></a>
#### AD-1 (High) On the Security page, a second change is not saved, and nothing says so

- **Now:** Fixed. One click on Save stores the change, also after a refused value or an earlier save. The answer, "Saved." or the reason, stands beside the button, so the button stays in place while you press it.
- **Where:** /admin/security &gt; Save, light, 1440x900, owner.
- **Steps:** (1) Open Administration &gt; Security. (2) Type 2 in "Failed sign-ins before lockout" and click Save: the page answers "must be between 3 and 20". (3) Type 4 in the same field and click Save with the mouse (one click). (4) Reload the page. The same happens after a successful Save: change another field and click Save once.
- **Expected:** The click saves the value and the page says "Saved."
- **What happens:** Nothing is saved and nothing is said. The error (or "Saved.") disappears, the field keeps showing the new value, and after a reload the old value is back. A second click, or Enter in the field, does save. Because the error vanishes at the click as if the value had been accepted, an administrator can leave believing the lockout rule was changed.
- **Measured:** Lost 7 of 7 first clicks (4 after a corrected error, 3 on a second change); a second click saved (tried once). Save moves from y=578 to y=554 between mouse-down and mouse-up.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminSecurity.razor:27 (@onchange fires on the blur caused by the mouse-down), :90-92 (Set clears _saved and _problems) and :32-45 (both messages are rendered above the button, so the button jumps up and the browser sends no click).
- **Suggested fix:** Render the problems and "Saved." below the Save button (or keep their height reserved), so that the button cannot move while it is being pressed.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/19-corrected-lost.png](../../.playwright-mcp/dec29/admin-people/19-corrected-lost.png)

<a id="ad-2"></a>
#### AD-2 (High) "Require password change" says "at the next sign-in" but locks the person out at once, with wrong messages

- **Now:** Fixed. The administrator is asked first and reads whether the person must change the password now or at the next sign-in. Someone who is working sees "Choose a new password" at once, with the reason, and finds the work as it was afterwards. **Left:** A statement, a Parse or a grid change sent at that moment is not repeated; the person runs it again.
- **Where:** /admin/users &gt; Require password change (owner); then Editor, Saved queries, History, Snippets of the signed-in member (dev, dev2), light, 1440x900.
- **Steps:** (1) A developer is signed in and connected to Northwind reports. (2) The owner clicks Require password change on that person. There is no question; the note says "dev must change their password at the next sign-in." (3) The developer clicks Execute on a SELECT, then opens Saved queries, History and Snippets.
- **Expected:** Either nothing changes until the next sign-in, or the developer is taken to "Choose a new password" straight away and told why.
- **What happens:** Every request is refused from that moment, but the page stays as it was. Execute says "The engine connection dropped; the statement may still have run." while the status says Live. That is false: the statement was refused. Saved queries shows "This folder is empty." without My queries. History says "No history yet". Snippets stays on "Loading snippets…" with a red bar "Something went wrong. Reload the page to try again." Only a reload shows the change-password page.
- **Measured:** 3 s after the click the member's page has not changed; the refusal comes back in 0 ms. One click, 0 dialogs.
- **Cause:** src/AkmlSql.Engine/Handlers/Team/UserAdminHandler.cs:41 (no notice is sent, unlike :85) with src/AkmlSql.Engine/Team/Access/AccessGuard.cs:133-134 (refuses at once); text src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:313. Wrong run message: src/AkmlSql.Web/Services/IQueryExecutionService.cs:237-240 treats EngineRefusedException (IEngineBridge.cs:155) as a lost connection. Snippets: src/AkmlSql.Web/Services/ISnippetStore.cs:261 lets the refusal escape.
- **Suggested fix:** Send PermissionsChanged after RequirePasswordChange so the gate shows the change-password page, word the note "must change their password now", and let QueryExecutionService show the refusal's own text.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/20-run-after-require.png](../../.playwright-mcp/dec29/admin-people/20-run-after-require.png)

<a id="ad-3"></a>
#### AD-3 (High) A new backup passphrase is typed once, hidden and unchecked, so one typing mistake makes later backups unusable

- **Now:** Fixed. The page asks for the new passphrase twice and refuses one that is too short or typed differently. It also says "If you change it, the backups made before still need the previous passphrase."
- **Where:** /admin/backups &gt; Backup passphrase &gt; Set passphrase; light, 1440x900, owner.
- **Steps:** (1) Open Administration &gt; Backups when a passphrase is already set. (2) Type a new passphrase with a typing mistake and press Set passphrase. (3) Press Back up now. (4) On the server, restore that backup with the passphrase you meant to type.
- **Expected:** The passphrase is asked for twice, as in the first setup, or can be shown; the page says that older backups still need the old passphrase.
- **What happens:** The new passphrase is set at once ("Backup passphrase set."). The backup then cannot be restored with the intended passphrase: "The passphrase is not correct or the backup file is damaged." It restores only with the mistyped one. Nobody finds out until the day a restore is needed. Nothing says that backups made before the change still need the old passphrase.
- **Measured:** First setup: 2 entries compared. Change: 1 masked entry, 0 confirmations. Restore exit code 6.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminBackups.razor:29-37 has one password field and SavePassphraseAsync (line 161) sends it as typed; the first setup compares two (src/AkmlSql.Web/Shared/Settings/TeamModeSection.razor:31-34,88).
- **Suggested fix:** Add the "Confirm backup passphrase" field and the same mismatch check, and one line: "Backups made before this change still need the previous passphrase."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/16-passphrase-typed.png](../../.playwright-mcp/dec29/admin-ops/16-passphrase-typed.png)

<a id="ad-4"></a>
#### AD-4 (Medium) Edit user loses what you typed when the engine reconnects, and Save then still says "Saved"

- **Now:** Fixed. The dialog keeps the name, e-mail and roles you typed while the server reconnects or your own roles change, and Save stores them.
- **Where:** /admin/users &gt; Edit… dialog, light, 1440x900, owner and a delegated user manager.
- **Steps:** (1) Open Edit… on a user; change the display name, add an e-mail and tick another role. (2) Before saving, let the engine restart (about a second). The page shows "Reconnecting to the AKML server… Your work on this page is kept." (3) When the page is back, click Save. (4) Second trigger: another administrator changes a role that the editing administrator holds.
- **Expected:** The typed values are still in the dialog, as the message promises.
- **What happens:** All three changes are back to the stored values without a word. Save closes the dialog with "Saved ap_target." although nothing changed; taking a role away from someone would be lost the same way. It also happens when the administrator's own roles are changed meanwhile and, by the code, when someone saves the access list of a shared connection the administrator can use. Add user, the role editor and Security kept their input in the same test.
- **Measured:** Name "Tarek Typed Name" became "Tarek Target", the e-mail became empty, Developer became unticked. The interruption lasted about 1.2 s.
- **Cause:** src/AkmlSql.Web/Shared/Admin/UserEditorDialog.razor:220-228 (OnParametersSet copies the user into the fields on every parent render); the renders come from src/AkmlSql.Web/Shared/Admin/AdminPage.razor:135.
- **Suggested fix:** Copy User into the fields only when the dialog opens (OnInitialized, as RoleEditor.razor:116 does) or when the User id changes.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/25-overlay-3.png](../../.playwright-mcp/dec29/admin-people/25-overlay-3.png)

<a id="ad-5"></a>
#### AD-5 (Medium) The audit log does not say whose account or access was changed, only an internal id

- **Now:** Fixed. An entry names the person, role, folder or saved query it is about, below the event. Details lists who was added or removed and with which access, and the CSV file has the names in 2 columns of their own. **Left:** You cannot filter by the person an entry is about, and older entries can still show only the id of a folder, a saved query or a deleted role.
- **Where:** /admin/activity &gt; Details of User disabled, User enabled, Password reset, Password change required, Account locked, Connection access changed, Folder access changed, Saved query opened; light, 1440x900, auditor and owner.
- **Steps:** (1) Sign in as owner, disable a user, reset that user's password, and give a user access to a shared connection. (2) Sign in as auditor, open Administration &gt; Activity. (3) Open Details on "User disabled", "Password reset" and "Connection access changed".
- **Expected:** The row or its details name the person: "Target: Nora Newbie (newbie)", "Added: Amal Analyst (analyst), read only".
- **What happens:** The row shows only who did it. The details show "Target user:&lt;32 hex characters&gt;" and, for access changes, a before/after JSON list of "id": "ee5571cc3e124187a31f60fbf84efa8c". No page shows these ids, there is no "about this user" filter, and the CSV has the same ids. This goes beyond the known label question (TA7): the event is in words now, but the person is missing. An auditor cannot answer "whose password was reset?" or "who got access to this connection?".
- **Measured:** None of the events listed names the person or role; 5 of the 8 were opened on screen, the others write the same id.
- **Cause:** src/AkmlSql.Web/Shared/Admin/AuditTable.razor:71 prints entry.Target as stored although the component already receives Users (line 62); src/AkmlSql.Engine/Handlers/Team/SharedConnectionAdminHandler.cs:142 writes grants as type, id and level only; src/AkmlSql.Engine/Team/Accounts/AccountStore.cs:378,562,572 write "user:" + id only.
- **Suggested fix:** In AuditTable.Facts, turn user:&lt;id&gt; into the name from Users (keep the id for a deleted account), and write the principal's name beside its id in the grant details.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/22-access-detail.png](../../.playwright-mcp/dec29/admin-ops/22-access-detail.png)

<a id="ad-6"></a>
#### AD-6 (Medium) "Who can use it" says "No one" while the list loads or fails to load, and Save then removes everyone's access

- **Now:** Fixed. Until the list has been read, the dialog shows "Loading…" or the reason with "Try again", and you can neither add nor save. The access dialog of a shared folder works the same way.
- **Steps:** (1) Administration &gt; Connections, a connection granted to Administrator, Analyst and Developer. (2) Click "Who can use it" and let the link to the server drop before the answer arrives (I cut it with a proxy). (3) The link comes back. Click Save, with or without adding a role first. Open the dialog again.
- **Expected:** Until the list has been read, the dialog says so and Save and Add are disabled, as in the dialog for shared folders.
- **What happens:** The dialog shows "No one can use this connection yet.", "Can't reach the AKML server." and an enabled Save, and stays like that when the link is back. Save closes it with the green message "Saved who can use XC Victim one. Anyone who lost it was disconnected." All three grants are gone.
- **Cause:** src/AkmlSql.Web/Shared/Admin/ConnectionGrantsEditor.razor:149.
- **Suggested fix:** Use the same _loaded flag as FolderGrantsEditor: disable Add and Save until the grants were read, and show a loading or failure text instead of "No one can use this connection yet.".
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/g1-3-back.png](../../.playwright-mcp/dec29/xconn/g1-3-back.png)

<a id="ad-7"></a>
#### AD-7 (Medium) "Who can use it": choosing a person and pressing Save gives nobody access but says it was saved

- **Now:** Fixed. Save also adds the person or role you chose without pressing Add, with read-only access, and the message says who was added. Shared folders do the same, with view access.
- **Where:** /admin/connections &gt; Who can use it (it opens by itself after adding a connection); light, 1440x900, owner.
- **Steps:** (1) Add a connection. The "Who can use" dialog opens. (2) Choose Developer (or a user) in the list. Do not press Add. (3) Press Save. (4) Open "Who can use it" again.
- **Expected:** Save includes the chosen person, or stops and says "Press Add to add Developer first."
- **What happens:** The dialog closes and the message says "Saved who can use &lt;name&gt;. Anyone who lost it was disconnected." Opened again, the dialog says "No one can use this connection yet." The person never sees the connection, and the administrator believes it was shared.
- **Measured:** 1 chosen, 0 saved, 1 success message.
- **Cause:** src/AkmlSql.Web/Shared/Admin/ConnectionGrantsEditor.razor:213-225: SaveAsync sends only _rows and never looks at _adding (line 131).
- **Suggested fix:** In SaveAsync, when _adding is not empty, call Add() first.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/02-grants-picked-not-added.png](../../.playwright-mcp/dec29/admin-ops/02-grants-picked-not-added.png)

<a id="ad-8"></a>
#### AD-8 (Medium) When two administrators edit who can use a connection, the last Save quietly gives back access the other one just removed

- **Now:** Fixed. The second administrator's save is refused with "Who can use this connection was changed after you opened this list, so nothing was saved." The button "Load the current list" shows it as it is now, and shared folders work the same way. With 500 accounts the save takes less than a second; it took 39 to 80 seconds.
- **Where:** /admin/connections &gt; Who can use it; light, 1440x900, owner and admin2.
- **Steps:** (1) Owner and admin2 both open "Who can use it" for the same connection. Amal Analyst has access. (2) Owner removes Amal Analyst and saves. (3) admin2 adds Rami Reader and saves. (4) Open "Who can use it" again.
- **Expected:** admin2 is told that somebody else changed the access, as editing the connection itself does.
- **What happens:** admin2's save succeeds with no warning and Amal Analyst has access again. Neither administrator is told.
- **Measured:** After both saves: Dina, Rami and Amal; Amal had been removed seconds before.
- **Cause:** src/AkmlSql.Engine/Team/Connections/SharedConnectionStore.cs:253-275: SetGrants deletes and rewrites the whole list with no version check; SharedConnectionAdminRequest (src/AkmlSql.Core/Ipc/Messages/TeamAdminMessages.cs:253-265) carries no version for grants. Update checks RowVersion at line 190.
- **Suggested fix:** Send the row version read with the grants, refuse when it moved, and raise it on SetGrants.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/04-grants-lost-update.png](../../.playwright-mcp/dec29/admin-ops/04-grants-lost-update.png)

<a id="ad-9"></a>
#### AD-9 (Medium) After a "Someone else changed this" conflict, the advice to close and open the user or role again does not work

- **Now:** Fixed. After a refused save the page reads its list again, so opening the user or role once more shows the colleague's change, and saving works. A user or role that a colleague deleted leaves the list, with a message.
- **Where:** /admin/users &gt; Edit… and /admin/roles &gt; Edit, two administrators (owner, admin2), light, 1440x900.
- **Steps:** (1) Two administrators open the same user (or role). (2) The first saves. The second saves and is told "Someone else changed this account. Close this and open it again to see the change." (3) The second does exactly that, sees the old values, edits and saves again.
- **Expected:** Opening it again shows the other person's change, and saving works.
- **What happens:** The dialog shows the old values again and every further save gives the same conflict. Only a reload of the page, or leaving it and coming back, helps. For roles the text says "Reload it and try again." with nothing to reload. A role that the other administrator deleted stays in the list; Copy and Delete on it answer "The role was not found." and the row stays.
- **Measured:** Users: 3 reopen-and-save rounds failed in each of 2 runs. Roles: 2 rounds failed in each of 2 runs.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:122 and src/AkmlSql.Web/Pages/Admin/AdminRoles.razor:85 (Cancel only closes the dialog, the list is not read again); AdminRoles.razor:143 and :167 (no reload after a refusal). The reply already carries the current record (src/AkmlSql.Engine/Handlers/Team/UserAdminHandler.cs:114-115) but UserEditorDialog.razor:280-282 ignores it.
- **Suggested fix:** Call LoadAsync() when the dialog is cancelled and after every refusal on both pages.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/03-user-conflict-again.png](../../.playwright-mcp/dec29/admin-people/03-user-conflict-again.png)

<a id="ad-10"></a>
#### AD-10 (Medium) After "Someone else changed this connection", the administrator cannot get out of the conflict without leaving the page

- **Now:** Fixed. The dialog offers "Load the current version", what you typed stays until you press it, and Edit opens the current values too. A connection that a colleague deleted leaves the list, with a message.
- **Where:** /admin/connections &gt; Edit; light, 1440x900, two administrators.
- **Steps:** (1) Two administrators have the Connections page open. The first edits a connection and saves. (2) The second edits the same connection and saves: "Someone else changed this connection. Reload it and try again." (3) Press Cancel, then Edit again, change it and press Save.
- **Expected:** The dialog offers "Load the current version", or Edit opens with the current values after the conflict.
- **What happens:** There is nothing to reload in the dialog. Cancel and Edit reopen the same old values and conflict again every time, until the page is reloaded or left. A connection another administrator deleted behaves alike: the row stays, "Who can use it" still opens a full editor with "The connection was not found.", and Delete says "not found" and leaves the row.
- **Measured:** 3 conflicts in 3 tries; the first try after a page reload saved.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminConnections.razor:66 OnCancel only closes the dialog, and LoadAsync (line 94) runs only after a success (lines 115, 127, 143).
- **Suggested fix:** Call LoadAsync when the editor closes after a conflict or "not found", and after a failed Delete.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/04-conflict-retry1.png](../../.playwright-mcp/dec29/admin-ops/04-conflict-retry1.png)

<a id="ad-11"></a>
#### AD-11 (Medium) A conflict on the Security page replaces what you typed, and the next Save says "Saved." without your change

- **Now:** Fixed. What you typed stays in the fields. The page names each value the other administrator changed, beside what you typed, and the next Save stores your change.
- **Where:** /admin/security &gt; Save, two administrators, light, 1440x900.
- **Steps:** (1) Two administrators open Security. (2) The first changes "Lockout minutes" and saves. (3) The second types 4 failed sign-ins and a minimum length of 14, and saves. (4) The second reads the message and clicks Save again.
- **Expected:** The typed values stay, or the page says that they were replaced.
- **What happens:** The message is "Someone else changed the policy. Reload it and try again.", and at the same moment the fields change from 4 and 14 to the stored 5 and 12. The second Save answers "Saved." and stores 5 and 12.
- **Measured:** Typed 4 / 14; after the conflict 5 / 12; stored after "Saved." 5 / 12.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminSecurity.razor:123 (_policy = reply.Policy runs before Ok is checked); text src/AkmlSql.Engine/Team/TeamPolicyStore.cs:78.
- **Suggested fix:** On a conflict keep the typed values and take only the new version, or say "The fields now show their values; enter your change again."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/04-policy-conflict-second-save.png](../../.playwright-mcp/dec29/admin-people/04-policy-conflict-second-save.png)

<a id="ad-12"></a>
#### AD-12 (Medium) After a user or role disappears or moves in the list, the keyboard focus lands on the same button of another person

- **Now:** Fixed. The focus stays with the same person or role when the row moves, and goes to the search box on Users or to the list on Roles when the row is gone. A refused action is also shown as a notification.
- **Where:** /admin/users and /admin/roles &gt; row buttons, keyboard, light, 1440x900, owner.
- **Steps:** (1) Tab to Delete… of a user, press Enter, choose what happens to the queries and confirm. (2) Look where the focus is. Do the same after renaming a user (the list is sorted by name) and after deleting a role. (3) Refusal case: another administrator deletes a user while your list is open; press Enter on "Require password change" of that user, then Enter again.
- **Expected:** Focus stays with the same person, or goes to a neutral place such as the search box or the heading.
- **What happens:** After a deletion the focus is on "Delete…" of the next person or role. After a rename it is on "Edit…" of a different person, and Enter opens that one. In the refusal case the second Enter required a new password from member0269, who had nothing to do with it, without a question. The refusal itself is written at the top of the page, out of sight, with no notification.
- **Measured:** Refusal text 18,850 px and 19,680 px above the visible area.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:59-62 and src/AkmlSql.Web/Pages/Admin/AdminRoles.razor:40-43 (rows have no @key, so the focused row is reused for someone else); refusal at AdminUsers.razor:34-37 and :302.
- **Suggested fix:** Add @key="user.Id" / @key="r.Id" to the rows, move the focus to the search box when the row is gone, and send the refusal as a notification as well.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/16-refused-deep-2.png](../../.playwright-mcp/dec29/admin-people/16-refused-deep-2.png)

<a id="ad-13"></a>
#### AD-13 (Medium) Delete user does not say that snippets, styles and connections are erased and that shared folders become yours

- **Now:** Fixed. The dialog says that the snippets, format styles, settings and personal connections are erased, that shared folders become yours, and how long the history stays.
- **Where:** /admin/users &gt; Delete… dialog, light, 1440x900, owner.
- **Steps:** (1) Have a user who owns a shared folder and has saved a snippet. (2) Open Delete… and read the dialog. (3) Transfer the queries to a colleague, delete, then look at Shared folders and at the user's content.
- **Expected:** The dialog lists everything that is erased or handed over, because "This cannot be undone."
- **What happens:** It speaks only of the account, history and private queries. The shared folder silently becomes the property of the administrator who pressed Delete, not of the chosen colleague, and the user's snippets are erased. By the code, their styles, settings and personal connections are erased too.
- **Measured:** 2 folders changed owner; the user's snippet file existed before the deletion and was gone after it.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:134-156 (text) against src/AkmlSql.Engine/Team/TeamUserDeletion.cs:27, :71-74, :84-87 and :89-93.
- **Suggested fix:** Add one sentence: "Their snippets, styles, settings and personal connections are erased. Shared folders they own become yours."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/17-dialog.png](../../.playwright-mcp/dec29/admin-people/17-dialog.png)

<a id="ad-14"></a>
#### AD-14 (Medium) The Users list can show a 32-character code instead of a role's name

- **Now:** Fixed. A role that a colleague just made shows its name, and one the page cannot name reads "Unknown role". If a ticked role was deleted meanwhile, the dialog names it and unticks it.
- **Where:** /admin/users &gt; Roles column and Edit… dialog, two administrators, light, 1440x900.
- **Steps:** (1) Keep Users open. (2) Another administrator adds a role and gives it to a user. (3) Do anything on Users that refreshes the list, for example edit someone.
- **Expected:** The new role's name.
- **What happens:** The Roles column shows the raw id of 32 letters and digits, and the edit dialog does not list that role at all. The other way round, a role that was deleted meanwhile is still offered, and Save answers "One of the roles does not exist." without naming it, also after opening the dialog again.
- **Measured:** 32-character id in the Roles column.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:219-225 (roles are read once), :263-269 (LoadAsync reads only users) and :272 (falls back to the id).
- **Suggested fix:** Read the roles together with the users in LoadAsync, and show "Unknown role" rather than the id.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/08-role-id-1.png](../../.playwright-mcp/dec29/admin-people/08-role-id-1.png)

<a id="ad-15"></a>
#### AD-15 (Medium) A locked-out colleague shows as "Active" with no Unlock button until you leave the page and come back

- **Now:** Fixed. "Refresh" beside the search box reads the list again, and the row then shows "Locked until" with the time and an Unlock button. The search box also finds a status, such as locked or disabled.
- **Where:** /admin/users, light, 1440x900, owner.
- **Steps:** (1) Open Users. (2) A colleague locks their account with wrong passwords and calls the administrator. (3) Look at their row and search for "locked".
- **Expected:** The row says Locked and offers Unlock, or a Refresh button is there, as on History and Snippets.
- **What happens:** The row still says "Active" and has no Unlock. Searching for "locked", "disabled" or "password change due" says that no user matches, although the Status column uses these words. Unlock appears only after opening another page and coming back, or after another action on the list.
- **Measured:** Still "Active" 20 s after the lockout. 0 results for "disabled", "password change due", "active" and "locked".
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:263-269 (the list is read only on opening and after an own action), :26-32 (no Refresh) and :211-215 (the search ignores the status).
- **Suggested fix:** Add a Refresh button beside the search box and include StatusText(u) in the search.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/21-stale-lock.png](../../.playwright-mcp/dec29/admin-people/21-stale-lock.png)

<a id="ad-16"></a>
#### AD-16 (Medium) Security says "The policy applies to the next sign-in", but a shorter idle time signs colleagues out within seconds

- **Now:** Fixed. The fields say beforehand that a shorter time signs people out and that older audit entries are deleted. After Save the page says when each changed rule applies, for example "The session limits apply now: people already past them are signed out."
- **Where:** /admin/security &gt; Idle minutes before sign-out, light, 1440x900, owner; member analyst in the Editor.
- **Steps:** (1) A member has not touched the keyboard for 6 minutes (idle limit 120). (2) The owner sets "Idle minutes before sign-out" to 5 and saves.
- **Expected:** What the page says: the member stays signed in until the next sign-in.
- **What happens:** The member is signed out at once with "Your session has ended because it was idle too long." Several people reading results can lose their session in the middle of the day although the administrator was told that nothing changes now. By the code, a shorter audit retention also removes old entries within a day.
- **Measured:** Signed out within 1 s and within 3 s of Save.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminSecurity.razor:42 (text) against src/AkmlSql.Engine/Handlers/Team/TeamPolicyHandler.cs:42-43 (Sessions.Sweep() on save).
- **Suggested fix:** Word it "Saved. Password rules apply to new passwords; session limits apply now, and people who are idle longer are signed out."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/14-idle-member-2.png](../../.playwright-mcp/dec29/admin-people/14-idle-member-2.png)

<a id="ad-17"></a>
#### AD-17 (Medium) Editing a shared connection stops other people's running queries, and they read "Query was cancelled by user."

- **Now:** Fixed. If the change will cut people off, the editor says so before you save, for example "When you save this change, the people using this connection are disconnected and their running queries stop." Their Messages tab says that the query was stopped because an administrator changed the connection.
- **Where:** /admin/connections &gt; Edit &gt; Save, and the editor of a connected user; light, 1440x900, owner and dev.
- **Steps:** (1) dev connects with a shared connection and runs a statement that takes 20 seconds. (2) owner edits that connection, changes the server and presses Save. (3) Look at both browsers, and at dev's again after 5 seconds.
- **Expected:** The administrator is told before saving that people are connected and will be cut off, as Delete tells them. dev's Messages tab says that an administrator changed the connection.
- **What happens:** The editor and its success message say nothing about connected people. dev's query is stopped. The Messages tab and the red status text say "Query was cancelled by user.", which is not true. The real reason ("An administrator changed &lt;name&gt;. Connect again to use it.") is a message that goes away after 4 seconds, so someone who looked away never sees it.
- **Measured:** Statement stopped after 2,025 ms; notice visible 4 s; 0 warnings to the administrator.
- **Cause:** src/AkmlSql.Web/Services/QueryTabs.cs:226-233 only shows a notice; src/AkmlSql.Web/Services/INotificationService.cs:58 (4 s); src/AkmlSql.Web/Services/IWorkspaceStatus.cs:167 the cancelled text; src/AkmlSql.Web/Pages/Admin/AdminConnections.razor:110-116 OnSavedAsync.
- **Suggested fix:** Put the revocation text in the stopped run's Messages and status instead of "cancelled by user", and add to the editor: "People using this connection are disconnected when you change its server, sign-in or databases."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/21-dev-after-toast.png](../../.playwright-mcp/dec29/admin-ops/21-dev-after-toast.png)

<a id="ad-18"></a>
#### AD-18 (Medium) Changing the backup passphrase or the backup folder leaves no trace in the audit log

- **Now:** Fixed. Activity lists "Backup passphrase changed" and "Backup folder changed" with the person and the time. Details shows the old and the new folder, never the passphrase.
- **Where:** /admin/backups, /admin/activity; light, 1440x900, owner.
- **Steps:** (1) Open Backups, set a new passphrase, then save a new folder. (2) Open Activity and look at the newest rows.
- **Expected:** "Backup passphrase changed" and "Backup folder changed", with who and when (never the passphrase itself).
- **What happens:** Nothing is recorded. Backup made, failed, downloaded and restored are. An administrator can send the backups to another folder under a passphrase only they know, and nobody can find out who did it. (The screenshot shows the Backups page after both changes; the missing rows are in Activity.)
- **Also:** The design only asks for backups made, failed, restored and downloaded to be logged, so this is a gap in the design and not a broken promise.
- **Measured:** 0 new audit rows after 2 changes.
- **Cause:** src/AkmlSql.Engine/Team/Backup/BackupService.cs:75-88: the SetPassphrase and SetFolder cases never call Audit (the made, failed and downloaded paths do, lines 196, 205, 244).
- **Suggested fix:** Call Audit in both cases when they succeed, with the old and new folder in the details.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/17-backups-light.png](../../.playwright-mcp/dec29/admin-ops/17-backups-light.png)

<a id="ad-19"></a>
#### AD-19 (Medium) Refused statements show an internal id as the connection, and filtering by the connection leaves them out

- **Now:** Fixed. The row shows the connection's name, and Details the server and the database, as for a statement that ran. The connection filter finds it, and the CSV file has all 3. **Left:** Refusals recorded before this version still show the id.
- **Where:** /admin/activity &gt; Connection column and Connection filter; light, 1440x900, auditor.
- **Steps:** (1) As dev, run a statement the connection does not allow. It is refused. (2) As auditor open Activity and look at the "Statement refused" row. (3) Type the connection's name in Connection and press Apply filters.
- **Expected:** The row says "Northwind reports", and the filter finds the refusal with that connection's other rows.
- **What happens:** The Connection column shows b94d6dd342b948729f7d49a0f90729bf. Filtering by "Northwind reports" returns the runs but not the refusals; only the id finds them. The CSV has the id too. Refusals are the rows an auditor looks for first.
- **Measured:** Filter by name: 5 rows, 0 refusals. Filter by id: 2 refusals.
- **Cause:** src/AkmlSql.Engine/Team/Statements/StatementGuard.cs:198 writes ConnectionName = session?.SharedConnectionId; src/AkmlSql.Engine/Execution/ExecutionAudit.cs:32 looks the name up for a run.
- **Suggested fix:** At line 198, use the ConnectionName function that this class already has (line 54; it is set in src/AkmlSql.Engine/EngineHandlerRegistry.cs:387).
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/09-activity.png](../../.playwright-mcp/dec29/admin-ops/09-activity.png)

<a id="ad-20"></a>
#### AD-20 (Medium) The Connection filter in Activity finds nothing unless the full name is typed exactly, capitals included

- **Now:** Fixed. The box is called "Connection contains" and finds any part of the name, in capitals or small letters.
- **Where:** /admin/activity &gt; Connection; light, 1440x900, auditor.
- **Steps:** (1) Open Activity. (2) Type "Northwind" in Connection and press Apply filters. (3) Then try "northwind reports".
- **Expected:** Rows for "Northwind reports", as "Statement contains" beside it finds part of a text; or a list of connections to choose from.
- **What happens:** "No matching audit entries" both times. Only "Northwind reports" finds the rows. An empty result reads as "nobody used this connection".
- **Measured:** Northwind: 0. northwind reports: 0. Northwind reports: 6.
- **Cause:** src/AkmlSql.Engine/Team/Audit/AuditLog.cs:149 compares connection_name=$connection.
- **Suggested fix:** Compare without case and by part, as the statement text filter does, or make the field a list of the known names.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/11-connection-partial.png](../../.playwright-mcp/dec29/admin-ops/11-connection-partial.png)

<a id="ad-21"></a>
#### AD-21 (Medium) Failed sign-ins cannot be filtered; they are listed as "Signed in"

- **Now:** Fixed. A failed attempt reads "Sign-in failed", with the reason below it, such as "Wrong password". The new Outcome filter "Failed or refused" lists only what went wrong.
- **Where:** /admin/activity; light, 1440x900, auditor.
- **Steps:** (1) Task: find this week's failed sign-ins. (2) Open Activity &gt; Events. There is no "Sign-in failed" and no Outcome filter. (3) Choose "Signed in", press Apply filters and read the Outcome column.
- **Expected:** A "Sign-in failed" event or an Outcome filter.
- **What happens:** A failed attempt is the event "Signed in" with the outcome "Failed", mixed with every successful sign-in. The auditor has to read all rows on all pages. The reason is behind Details as { "reason": "wrong_password" }.
- **Measured:** 35 rows to read to find 8 failures.
- **Cause:** src/AkmlSql.Core/Ipc/Messages/TeamAdminMessages.cs:518-535 (AuditSearchRequest has no outcome), src/AkmlSql.Web/Shared/Admin/AuditLabels.cs:16, the filter form in src/AkmlSql.Web/Pages/Admin/AdminActivity.razor.
- **Suggested fix:** Add an Outcome filter (All, Succeeded, Failed, Refused) and show the event as "Sign-in" or "Sign-in failed".
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/09-failed-signins.png](../../.playwright-mcp/dec29/admin-ops/09-failed-signins.png)

<a id="ad-22"></a>
#### AD-22 (Medium) After a restore, everyone is told their session ended "because you signed out"

- **Now:** Fixed. Everyone reads that the Team data was restored from a backup and that "Anything saved after that backup is gone, including a new password." This also holds for people who signed in after the backup was made.
- **Where:** /signin after team restore; light, 1440x900, owner on /admin/connections and dev in the editor.
- **Steps:** (1) Make a backup. After it, sign in as owner and as dev, and leave both pages open. (2) Stop the engine, restore the backup with the support tool, start the engine. (3) Look at both browsers.
- **Expected:** "Your session has ended because the Team data was restored from a backup. Sign in again."
- **What happens:** Both browsers show "Your session has ended because you signed out. Sign in again." Nobody signed out, and nothing says that work saved after the backup is gone. The right sentence exists in the product, but it reaches only sessions that were already in the backup.
- **Measured:** Shown in 4 of 4 browsers, about 10 s and 18 s into the watch, as soon as the restarted engine answered.
- **Cause:** src/AkmlSql.Engine/Team/Sessions/TeamSessions.cs:150-161 and src/AkmlSql.Engine/Team/Access/StoreSessionCheck.cs:26: a session the restored store does not know is reported as signed_out; the "restored" text is in src/AkmlSql.Engine/Handlers/Team/TeamDtos.cs:54.
- **Suggested fix:** Give an unknown session its own reason ("the server no longer knows this session, for example after a restore"), or "restored" when the store epoch changed since the session began.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/23-dev-10s.png](../../.playwright-mcp/dec29/admin-ops/23-dev-10s.png)

<a id="ad-23"></a>
#### AD-23 (Medium) Restoring a backup answers with the wrong reason when the file name or the moment is wrong

- **Now:** Fixed. The support tool checks the file before it asks for the passphrase. A missing file, a file that is no backup, one that was cut off and a Team store still in use each get their own answer. When the passphrase is right and the backup is damaged, it says so. The Backups page shows the command with the full path, and the tool asks for it when needed. **Left:** When a small backup is damaged inside, the tool cannot tell that from a wrong passphrase and names both.
- **Where:** AkmlSql.Engine.exe team restore; the command shown on /admin/backups.
- **Steps:** (1) Run team restore with only the file name, as the Backups page lists it. (2) Run it with a full path that has a typing mistake, and the right passphrase. (3) Run it while the engine still uses the store.
- **Expected:** "Give the full path of the backup file", "The file was not found" (before asking for the passphrase), and "The engine is running. Stop it and try again."
- **What happens:** File name only: the general usage text, with no word about the path. Missing file: it asks for the passphrase, then says "The passphrase is not correct or the backup file is damaged." Store still in use: "Restore could not be completed. The previous Team store has been kept.", with no reason. On the installed service the tool stops the service itself, so that last case needs something else to hold the files. In an emergency the first thing an administrator will doubt is a correct passphrase.
- **Also:** The Backups page shows the restore command with a file name only, which is exactly the form that prints the usage text.
- **Measured:** Exit codes 1, 6 and 6.
- **Cause:** src/AkmlSql.Engine/Team/Support/TeamSupportCommand.cs:233 (not a full path gives the usage text), :258-259 (every IOException, so also "not found", gets the passphrase text), :283-284; the page's example is src/AkmlSql.Web/Pages/Admin/AdminBackups.razor:64.
- **Suggested fix:** Check that the file exists before asking for the passphrase and say so; accept a name relative to the current folder; name the running engine as a possible cause; show a full path on the page.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/01-backups.png](../../.playwright-mcp/dec29/admin-ops/01-backups.png)

<a id="ad-24"></a>
#### AD-24 (Medium) The rule against network shares as a backup folder can be passed by mixing slashes

- **Now:** Fixed. Every mix of slashes is refused with "Choose a folder on a disk of this computer, not a network share or drive.", and the server no longer contacts the other computer.
- **Steps:** (1) Sign in as owner, open Administration, Backups. (2) Enter \\localhost\akml-no-such-share\x in "Backup folder on the server" and click Save folder. (3) Enter /\localhost\akml-no-such-share\x (first slash forward) and click Save folder; then \/localhost/akml-no-such-share/x.
- **Expected:** All spellings get "Choose a folder on a disk of this computer, not a network share or drive." and the engine never contacts the host.
- **What happens:** The \\ and // spellings get that text. Both mixed spellings pass the check and get the general text "Choose an absolute, writable backup folder outside the web root and Team store.", which appears only after the engine has tried the share.
- **Cause:** src/AkmlSql.Engine/Team/Backup/BackupService.cs:145.
- **Suggested fix:** Run the check on the normalised path as well: call IsNetworkPath on Path.GetFullPath(path), which only normalises the text, before the first file-system call.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xgrid/r2-backup-mixed1.png](../../.playwright-mcp/dec29/xgrid/r2-backup-mixed1.png)

<a id="ad-25"></a>
#### AD-25 (Medium) The Events filter in Activity runs off the screen on narrower windows and is hard to leave with the keyboard

- **Now:** Fixed. The list stays inside the window at every width. Escape and a click elsewhere close it, and after Escape or Done the focus is back on the Events box.
- **Where:** /admin/activity &gt; Events; light, 1024x768 and 768x1024, auditor and owner.
- **Steps:** (1) Open Activity at 1024 px wide. (2) Click Events. (3) Try to press Done, then press Escape, then click elsewhere on the page. (4) With the keyboard, Tab from the Events box to Done and press Enter.
- **Expected:** The list stays inside the window. Escape and a click outside close it. Focus returns to the Events box.
- **What happens:** The panel passes the right edge: Done is cut in half at 1024 px, and at 768 px "Accounts and roles", "Statements", All events and Done are out of view until the page is scrolled sideways. Escape and a click outside do nothing. Done is 40 Tabs away, and closing with it drops the focus to the top of the page.
- **Also:** The list also stays open over the results after Apply filters.
- **Measured:** Panel right edge 1053 px at 1024, 1012 px at 900, 1058 px at 768; 40 Tabs.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:97-99: the panel starts at the box's left edge (left: 0) with width min(560px, 100vw - 32px), so it overflows when the box is not at the left; line 28 is a plain &lt;details&gt; with no key or outside-click handling.
- **Suggested fix:** Limit the panel to the space right of the box, or open it from the right edge below 1100 px; close it on Escape and outside click and return the focus to the summary.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/14-picker-1024.png](../../.playwright-mcp/dec29/admin-ops/14-picker-1024.png)

<a id="ad-26"></a>
#### AD-26 (Medium) On Activity and Backups, every action drops the keyboard focus to the top of the page

- **Now:** Fixed. The button you pressed keeps the focus. After Next below the table the focus goes to the Next above it, so Enter still opens the following page. A held Enter or a double click makes only one export or one backup.
- **Where:** /admin/activity &gt; Apply filters, Export CSV, Previous, Next; /admin/backups &gt; Set passphrase, Save folder, Back up now, Download; both themes, keyboard only.
- **Steps:** (1) Go to Activity with the keyboard and press Enter on Next. (2) Press Enter again for the following page.
- **Expected:** Focus stays on Next, so Enter goes on to the next page.
- **What happens:** Focus goes to the page body and the second Enter does nothing. The keyboard user tabs from the top of the page again for each page, export or backup.
- **Also:** On Activity, Tab and Shift+Tab continue near the pager, so the place is not lost completely, but pressing Enter again on Next does nothing.
- **Measured:** activeElement = body after 7 of 7 actions tried.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:70,71,77,79 and AdminBackups.razor:36,43,49,50,61 set disabled="@_busy" on the button that has the focus; the browser then drops it. The connection dialogs already use aria-disabled for this reason.
- **Suggested fix:** Use aria-disabled with the existing "if (_busy) return" guard, as ConnectionEditor and ConnectionGrantsEditor do.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/25-after-next.png](../../.playwright-mcp/dec29/admin-ops/25-after-next.png)

<a id="ad-27"></a>
#### AD-27 (Medium) All row buttons on Users have the same names, so a screen reader hears 'Edit…, Disable, Delete…' without a person

- **Now:** Fixed. A screen reader hears the person with every button in a row, for example Edit Dina Developer or Delete Dina Developer, and the username too when two accounts share a display name.
- **Where:** /admin/users &gt; row buttons (all themes)
- **Steps:** (1) Open Administration &gt; Users with a screen reader or read the accessibility tree. (2) List the buttons of the page.
- **Expected:** 'Edit Dina Developer', 'Delete Dina Developer', as Roles ('Delete Auditor') and Connections ('Edit AutoTest sandbox') do.
- **What happens:** Each row has buttons called only 'Edit…', 'Disable', 'Reset password…', 'Require password change', 'Sign out everywhere', 'Delete…'. In a list of buttons a destructive action cannot be tied to an account.
- **Measured:** 72 x 'Edit…', 71 x 'Disable', 71 x 'Delete…' and so on for 72 accounts.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:79-102 (no aria-label on the buttons)
- **Suggested fix:** Add aria-label="@($"Edit {user.DisplayName}")" and so on, as on Roles and Connections.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [recheck2/92-users.png](../../.playwright-mcp/dec29/recheck2/92-users.png)

<a id="ad-28"></a>
#### AD-28 (Low) Adding a second user silently replaces the first user's once-only temporary password

- **Now:** Fixed. Each new person has a line with the temporary password, Copy and Done, and it stays until you press Done. Leaving the page, signing out or reloading asks first while a password was neither copied nor closed.
- **Where:** /admin/users &gt; Add user, light, 1440x900, owner.
- **Steps:** (1) Add user A; the panel says "Temporary password for A — shown only now" (2) Without pressing Done, add user B.
- **Expected:** Both passwords stay until Done, or the page warns before the first one goes.
- **What happens:** The panel now shows only B's password. A's is gone, and the administrator has to reset A's password. Adding several people in a row is the usual first task on this page.
- **Also:** After the account is deleted, its password panel is still shown.
- **Measured:** 2 users added, 1 password left on the page.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:178 and :365-370: _temporary holds one pair and ShowTemporary overwrites it.
- **Suggested fix:** Keep a list of temporary passwords and show one line for each, with its own Copy and Done.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [first-run/96-second-temp.png](../../.playwright-mcp/dec29/first-run/96-second-temp.png)

<a id="ad-29"></a>
#### AD-29 (Low) A role with only "Manage users" can help almost nobody, and the role editor does not warn about it

- **Now:** Fixed. Under Manage users the role editor says "People with this role can only change accounts and give roles whose permissions they have too. Tick those as well." Manage roles has a similar hint.
- **Where:** /admin/roles &gt; Add role; then /admin/users as helpdesk, light, 1440x900.
- **Steps:** (1) As owner, add a role with only Manage users (the obvious helpdesk role) and give it to a colleague. (2) Sign in as that colleague and try to reset an Analyst's password or add an Analyst.
- **Expected:** The role editor says that such a person can only act on accounts and give roles whose permissions they hold themselves.
- **What happens:** All rows but a few say "Has permissions you don't have.", and in Add user nearly every role is greyed out. The rule was decided on purpose, and its refusal texts are clear, but the owner learns it only when the helpdesk calls back.
- **Measured:** helpdesk could act on 2 of 316 accounts (another Helpdesk user and one without permissions).
- **Cause:** src/AkmlSql.Web/Shared/Admin/RoleEditor.razor:42-46 (only a note about the editor's own limits); rule in src/AkmlSql.Core/Team/TeamDelegation.cs and specs/048-web-user-management/contracts/authorization.md 2a.
- **Suggested fix:** Under "Manage users" add the hint "They can only help people whose permissions they also have. Tick those permissions too."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/12-helpdesk-users.png](../../.playwright-mcp/dec29/admin-people/12-helpdesk-users.png)

<a id="ad-30"></a>
#### AD-30 (Low) A delegated role manager can remove "Manage roles" from their own role without a warning and shuts themselves out

- **Now:** Fixed. Saving asks "Take permissions away from yourself?", lists what you lose and says that another administrator has to give it back. Nothing is saved unless you choose "Save anyway".
- **Where:** /admin/roles &gt; Edit own role &gt; Manage roles, light, 1440x900, account with a custom Manage-roles role.
- **Steps:** (1) Sign in as someone whose role gives Manage roles. (2) Edit that same role, untick Manage roles, Save.
- **Expected:** A question such as "This is your own role. You will lose access to this page.", or a refusal, as Users refuses changing one's own roles.
- **What happens:** It saves at once and the page is replaced by "Roles needs the Manage roles permission, which your account does not have." Someone else has to repair it.
- **Cause:** src/AkmlSql.Web/Shared/Admin/RoleEditor.razor:42-46 (no own-role check).
- **Suggested fix:** Ask for confirmation when the save removes an administration permission that the signed-in person holds only through this role.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/21-own-role-untick.png](../../.playwright-mcp/dec29/admin-people/21-own-role-untick.png)

<a id="ad-31"></a>
#### AD-31 (Low) A user's private queries can be handed to a disabled account, and the list does not mark it

- **Now:** Fixed. The list is in name order, and disabled accounts stand at the end under "Disabled accounts". If you choose one, a note says that the queries can't be opened until the account is enabled again. **Left:** An account that a colleague disabled after you opened the page is marked only after "Refresh".
- **Where:** /admin/users &gt; Delete… &gt; Transfer private queries to…, light, 1440x900, owner.
- **Steps:** (1) Disable an account. (2) Delete another user, choose Transfer private queries to… and look for the disabled account.
- **Expected:** Disabled accounts are left out or marked "(disabled)".
- **What happens:** The disabled account looks like all others and the transfer goes through with "Deleted …". Nobody can open those queries until the account is enabled again. The list shows display names first but is ordered by username, so with about 300 users it looks unsorted.
- **Measured:** 317 entries in the list.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:146-149 (filters only deleted accounts, no order).
- **Suggested fix:** Leave out disabled accounts and order the list by display name, as the table is.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/23-transfer-disabled.png](../../.playwright-mcp/dec29/admin-people/23-transfer-disabled.png)

<a id="ad-32"></a>
#### AD-32 (Low) Deleting a role gives no confirmation message, while deleting a user does

- **Now:** Fixed. A message says "Deleted the role" with the role's name, and screen readers announce it.
- **Where:** /admin/roles &gt; Delete… &gt; Delete role, light, 1440x900, owner.
- **Steps:** (1) Delete a role that nobody holds and confirm.
- **Expected:** A note such as "Deleted the role X.", as for users and for saving a role.
- **What happens:** The dialog closes and the row is gone. Nothing is said, also not to a screen reader.
- **Measured:** 0 notifications.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminRoles.razor:166-168.
- **Suggested fix:** Add Notifications.Notify($"Deleted the role {role.Name}.", NotificationKind.Success) after a successful delete.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/04-role-deleted-by-b.png](../../.playwright-mcp/dec29/admin-people/04-role-deleted-by-b.png)

<a id="ad-33"></a>
#### AD-33 (Low) A double click on Copy makes two roles, and the dialog that opens mixes them up

- **Now:** Fixed. One press on Copy makes one role, also with a double click or a held Enter, and the dialog shows that copy.
- **Where:** /admin/roles &gt; Copy, high contrast and light, 1440x900, owner and admin2.
- **Steps:** (1) Double-click Copy on a role. (2) Read the title and the Name field of the dialog, then press Cancel.
- **Expected:** One copy, and a dialog about that copy.
- **What happens:** Two roles are created, "Copy of X" and "Copy of X (2)". The dialog is titled "Edit Copy of X (2)" but its Name field says "Copy of X". Both roles stay after Cancel. (That one copy stays after Cancel was already known.)
- **Measured:** 5 of 11 double clicks made two roles; with 60 ms between the clicks 3 of 3.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminRoles.razor:140-146 (no busy flag).
- **Suggested fix:** Ignore Copy while a copy is running.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/24-two-copies.png](../../.playwright-mcp/dec29/admin-people/24-two-copies.png)

<a id="ad-34"></a>
#### AD-34 (Low) When Add user refuses a value, the cursor does not go to the wrong field and screen readers are not told

- **Now:** Fixed. The first wrong field takes the focus, is marked, and its message is read out, in Add user, Edit user, the role editor and Security. The username rule says "letters A to Z, digits 0 to 9". **Left:** In a very low window with several wrong fields, the last messages can be partly behind the status bar; the field with the focus is marked and in view.
- **Where:** /admin/users &gt; Add user / Edit…, /admin/roles &gt; Add role, /admin/security; light, 1440x900.
- **Steps:** (1) Open Add user and press Enter with everything empty. (2) Add a user whose username exists in other letter case. (3) On Security save a value out of range.
- **Expected:** Focus moves to the first wrong field and the message is announced, with the field marked.
- **What happens:** The username, e-mail and role messages in Add user are plain text without an alert role, and focus stays where it was. "That username is taken." is announced, but it is written at the bottom, below the roles, and Username is not marked. A taken or empty role name is also only reported at the bottom, and on Security the focus stays on Save (the field is marked). The username rule says "letters" but Arabic letters are refused.
- **Measured:** 0 elements with role=alert after an empty Add user.
- **Cause:** src/AkmlSql.Web/Shared/Admin/UserEditorDialog.razor:245-258 (no focus move), :32 and :47 (no alert role), :122 (text), :282 (engine problems go to the bottom list); RoleEditor.razor:48-53.
- **Suggested fix:** Focus the first field with an error after Check() and show the engine's username problem under Username; write "letters A to Z".
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/11-duplicate.png](../../.playwright-mcp/dec29/admin-people/11-duplicate.png)

<a id="ad-35"></a>
#### AD-35 (Low) Changes on the Security page are lost without a question when you open another page

- **Now:** Fixed. Leaving the page with unsaved changes asks first: "Keep editing" stays, "Discard" leaves. The browser asks too when you reload or close the tab, and signing out asks and names what would be lost.
- **Where:** /admin/security &gt; another Administration page, light, 1440x900, owner.
- **Steps:** (1) Change "Minimum password length" to 14. (2) Click Roles in the Administration menu, then Security.
- **Expected:** A question about unsaved changes, or the value is still there.
- **What happens:** No question; the field is back to 12. Together with the lost Save click this makes it easy to believe that a rule was changed.
- **Measured:** Typed 14, back to 12, 0 dialogs.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminSecurity.razor (no NavigationLock).
- **Suggested fix:** Add a NavigationLock while a field differs from the stored policy.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/27-policy-unsaved.png](../../.playwright-mcp/dec29/admin-people/27-policy-unsaved.png)

<a id="ad-36"></a>
#### AD-36 (Low) After you rename your own account, the status bar keeps the old name until a reload

- **Now:** Fixed. The new name appears in the status bar and in Settings &gt; Account at once, in every open tab of that person.
- **Where:** /admin/users &gt; Edit… on own row &gt; Display name; status bar; light, 1440x900, helpdesk.
- **Steps:** (1) As helpdesk, open Users and Edit… on your own row. (2) Change the display name and save; look at the status bar.
- **Expected:** The new name.
- **What happens:** The list shows the new name, the status bar the old one. A reload corrects it.
- **Cause:** src/AkmlSql.Engine/Handlers/Team/UserAdminHandler.cs:84-85 (the account is notified only when its roles change).
- **Suggested fix:** Send PermissionsChanged also when the display name or username changed.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/12-self-rename.png](../../.playwright-mcp/dec29/admin-people/12-self-rename.png)

<a id="ad-37"></a>
#### AD-37 (Low) Usernames are split in the middle although the table has free room beside it

- **Now:** Fixed. A username has room for at least 14 characters, 16 in a wide window. A longer one goes on in the next line after a dot, hyphen, underscore or @. **Left:** A longer username that has none of these can still break in the middle.
- **Where:** /admin/users &gt; Username column, all themes, 1440x900.
- **Steps:** (1) Open Users with ordinary usernames of 9 or more letters.
- **Expected:** "member0036" and "ap_rolekeeper" on one line.
- **What happens:** They read "member00 / 36" and "ap_roleke / eper", so a username is easily misread when it is passed on. The page uses 1,200 of 1,440 px.
- **Measured:** Username column 82 to 88 px wide.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:64 with src/AkmlSql.Web/wwwroot/css/components/admin.css:59 (overflow-wrap: anywhere lets the column shrink to one letter).
- **Suggested fix:** Use overflow-wrap: break-word with a min-width of about 14ch from 1024 px up.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-people/22-users-dark.png](../../.playwright-mcp/dec29/admin-people/22-users-dark.png)

<a id="ad-38"></a>
#### AD-38 (Low) The connection test result stays on screen after the server or database it tested has been changed

- **Now:** Fixed. The result disappears as soon as you change something that was tested, and a running test says "Testing the connection…".
- **Where:** /admin/connections &gt; Add or Edit &gt; Test; light, 1440x900, owner.
- **Steps:** (1) Fill in a working server and press Test: "Connection test succeeded". (2) Change the server name. (3) Test a server that does not exist.
- **Expected:** The old result goes away when a tested value changes, and a running test says "Testing...".
- **What happens:** "Connection test succeeded: SQL Server 15.00.2220." stays under a server that was never tested. A test of an unreachable server shows only a dimmed button for 16 seconds.
- **Measured:** 16.1 s with no progress text.
- **Cause:** src/AkmlSql.Web/Shared/Admin/ConnectionEditor.razor:269-280: _test is cleared only in OnKindChanged and SetEngineWindows.
- **Suggested fix:** Clear _test when server, port, database, login, password or encryption changes; show "Testing the connection..." where the result goes.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/02-stale-test.png](../../.playwright-mcp/dec29/admin-ops/02-stale-test.png)

<a id="ad-39"></a>
#### AD-39 (Low) After Next in Activity you land at the bottom of the new page, and the only way through a long log is one page at a time

- **Now:** Fixed. A page opened from below the table is shown from its first row. First, Previous, Next and Last stand above and below the table.
- **Where:** /admin/activity &gt; Next; both themes, 1440x900, owner and auditor.
- **Steps:** (1) Open Activity with more than 100 events. (2) Scroll to the bottom and press Next.
- **Expected:** The new page starts at its first row; the pager is also above the table, with first and last.
- **What happens:** The view stays at the bottom: rows 81 to 100 of the new page are visible, and the newest rows of that page are above. The pager is only under the table and has only Previous and Next.
- **Measured:** Visible rows 81-100 of 101-200; 35 pages for 3,451 events.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:77-79 (pager) and NextAsync / PreviousAsync: neither scrolls.
- **Suggested fix:** Scroll the table's top into view after a page change.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/25-after-next.png](../../.playwright-mcp/dec29/admin-ops/25-after-next.png)

<a id="ad-40"></a>
#### AD-40 (Low) Table rows show through above the fixed table header while scrolling

- **Now:** Fixed. The header sits directly under the application bar, and no row shows above it.
- **Where:** /admin/activity and other long admin tables, scrolled; both themes, 1440x900.
- **Steps:** (1) Open Activity and scroll down. (2) Look between the application bar and the table header.
- **Expected:** The header sits directly under the application bar.
- **What happens:** A strip above the header shows the text of the rows passing behind it.
- **Measured:** 12 px strip: the scroll area starts at y = 44, the header sticks at y = 56.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/shell.css:233-236 (.akml-table th, sticky, top: 0) inside .akml-main, which has 12 px padding (src/AkmlSql.Web/Shared/MainLayout.razor:83-86). The rule was there before this PR; the long admin tables that show it are new.
- **Suggested fix:** Set top to calc(-1 \* var(--akml-scalar-spacing-m)) for tables that scroll with the page.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/25-after-next.png](../../.playwright-mcp/dec29/admin-ops/25-after-next.png)

<a id="ad-41"></a>
#### AD-41 (Low) Export CSV ignores filters that are chosen but not yet applied, so it can save everybody's activity

- **Now:** Fixed. Export CSV first applies the filters on the screen, so the file holds the rows they select. A date without a time is refused, and the message names the box.
- **Where:** /admin/activity &gt; Export CSV; light, 1440x900, auditor.
- **Steps:** (1) Open Activity. (2) Choose Dina Developer in User. Do not press Apply filters. (3) Press Export CSV and open the file.
- **Expected:** The file holds what the filters on screen say, or the page asks to apply them first.
- **What happens:** The file holds every event of every user, beside the note "Contains personal data".
- **Measured:** 3,161 rows exported; Dina has 23.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:202-210: ExportAsync uses _filter, the last applied one.
- **Suggested fix:** Apply the form's filters at the start of ExportAsync.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [recheck1/111-dev-chosen-not-applied.png](../../.playwright-mcp/dec29/recheck1/111-dev-chosen-not-applied.png)

<a id="ad-42"></a>
#### AD-42 (Low) Coming back from a person's history to Activity loses the tab and all filters

- **Now:** Fixed. Back, a reload or a bookmark shows the same tab, the applied filters and the same page of the log. **Left:** Very long filters, such as a long statement pasted into "Statement contains", are not kept.
- **Where:** /admin/activity &gt; History &gt; a person &gt; browser Back; light, 1440x900, auditor.
- **Steps:** (1) In Activity, filter by a user. (2) Open the History tab and click a person. (3) Press the browser's Back button.
- **Expected:** The History tab again, with the filters as they were.
- **What happens:** The Audit log tab with every filter cleared.
- **Measured:** 23 filtered rows before, 1-100 of 3,161 after.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:117,151: the tab and the filters are fields of the page and are not in the address.
- **Suggested fix:** Keep the tab and the filters in the query string, replaced on Apply.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [recheck1/112-after-back.png](../../.playwright-mcp/dec29/recheck1/112-after-back.png)

<a id="ad-43"></a>
#### AD-43 (Low) The list for choosing whose history or saved queries to review has no search and is one long column

- **Now:** Fixed. A "Find a user" box finds people by display name or username. The names stand in several columns in name order, with deleted accounts at the end.
- **Where:** /admin/activity &gt; History and Saved queries; light, 1440x900, auditor, 312 accounts.
- **Steps:** (1) Open Activity &gt; History on a server with 300 users. (2) Find one person.
- **Expected:** A search box, as Users has.
- **What happens:** All people are one bulleted column, each link a Tab stop. The keyboard needs up to 313 Tabs.
- **Measured:** 313 links, 6,066 px high.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminActivity.razor:84-88: a plain list of links.
- **Suggested fix:** Add a filter box above the list and show it in columns.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/24-history-300.png](../../.playwright-mcp/dec29/admin-ops/24-history-300.png)

<a id="ad-44"></a>
#### AD-44 (Low) "To" in the Activity filter leaves out the minute it names

- **Now:** Fixed. The time in To includes its whole minute, so the event you wanted to end on is listed.
- **Where:** /admin/activity &gt; To (UTC); light, 1440x900, auditor.
- **Steps:** (1) Filter by dev and note the newest event, for example 18:26:49. (2) Set To to 18:26 and press Apply filters.
- **Expected:** Events up to the end of 18:26.
- **What happens:** Everything after 18:26:00 is left out, also the event the user wanted to end on.
- **Measured:** 21 of 23 rows; earlier run 11 of 18.
- **Cause:** src/AkmlSql.Engine/Team/Audit/AuditLog.cs:151 (at_utc&lt;=$to); the field has minutes only (src/AkmlSql.Web/Pages/Admin/AdminActivity.razor, Utc(_to)).
- **Suggested fix:** Send To plus 59.999 seconds.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/11-to-minute.png](../../.playwright-mcp/dec29/admin-ops/11-to-minute.png)

<a id="ad-45"></a>
#### AD-45 (Low) Moving the backup folder empties "Available backups" without an explanation

- **Now:** Fixed. After a move the page says "Earlier backups are still in" the old folder, and an empty list says "No backups in this folder yet. Backups made in another folder stay there." It also says that new backups go to the default folder after a restore. **Left:** The line that names the old folder disappears when you leave the page.
- **Where:** /admin/backups &gt; Save folder; dark, 1440x900, owner.
- **Steps:** (1) On a page that lists backups, save another folder. (2) Look at Available backups.
- **Expected:** A line such as "Backups made before are still in &lt;old folder&gt;." and a text for the empty table.
- **What happens:** The list is an empty table header with no text; it looks as if all backups are gone. The old files are still in the old folder. By the code, a custom folder also goes back to the default after a restore, without a word on the page (not tried).
- **Measured:** 0 rows and 0 words of explanation after the change; the archives are still in the old folder.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminBackups.razor:55-63 has no empty state; src/AkmlSql.Engine/Team/Backup/RestoreOperation.cs:88 resets the folder on purpose.
- **Suggested fix:** Say in the success message where the earlier backups are, and add "No backups in this folder yet."
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/16-folder-saved.png](../../.playwright-mcp/dec29/admin-ops/16-folder-saved.png)

<a id="ad-46"></a>
#### AD-46 (Low) Deleting a shared connection gives no confirmation that it was deleted

- **Now:** Fixed. While it runs the button says "Deleting…"; then a message says "Deleted the connection" with its name. The focus goes to Edit in the next row, not to its Delete.
- **Where:** /admin/connections &gt; Delete; light, 1440x900, owner.
- **Steps:** (1) Delete a connection and confirm.
- **Expected:** A message "Deleted the connection &lt;name&gt;.", as saving, access changes and deleting a user have.
- **What happens:** The row disappears and nothing is said. The focus is on the Delete button of another connection, so one more Enter opens that one's delete question.
- **Measured:** 0 messages.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminConnections.razor:130-144: DeleteAsync never calls Notifications.Notify; lines 114 and 126 do for the others.
- **Suggested fix:** Notify after the reload and move the focus to Add connection.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/06-owner-deleted.png](../../.playwright-mcp/dec29/admin-ops/06-owner-deleted.png)

<a id="ad-47"></a>
#### AD-47 (Low) The support tool gives unhelpful answers in several places

- **Now:** Fixed. A missing, unknown or repeated option is named, and nothing is changed. Turning Team mode on asks for the owner's password, unlock says whether the account was locked, and any answer but RESTORE is explained. Status shows the store's folder and a readable time.
- **Where:** AkmlSql.Engine.exe team unlock, reset-password, status, on, restore (console)
- **Steps:** (1) team unlock without --user, or with a misspelled option. (2) team unlock --user for an account that is not locked. (3) team on on a server where Team mode was turned off. (4) team restore, answer "yes" instead of RESTORE. (5) team status.
- **Expected:** Each answer names the problem; a command that waits for a secret says so.
- **What happens:** Missing --user: "No account is named ''." Unknown options are ignored without a word (for --config that means another store is used). Unlock always says "is unlocked". "team on" waits with no prompt at all, so it looks frozen, while restore prompts. Answering "yes" ends with exit 1 and no text. Status prints "Last backup: 2026-12-29T18:28:38.2197012+00:00".
- **Measured:** team on: 0 characters printed in 4 s with the input open.
- **Cause:** src/AkmlSql.Engine/Team/Support/TeamSupportCommand.cs:431-442 (ParseOptions keeps unknown options), :390-396 (FindUser), :386 (Unlock), :312-313 (OnAsync reads without a prompt), :267 (silent return 1), :226 (raw timestamp).
- **Suggested fix:** Refuse unknown options and a missing --user with the verb's usage line, print the prompt restore already has, and say "Nothing was changed." when the confirmation is not RESTORE.
- **New in this PR:** yes. **Checked:** seen live by two testers or more.

<a id="ad-48"></a>
#### AD-48 (Low) While reviewing another person's saved queries, the page still calls them "My queries"

- **Now:** Fixed. The tree, the heading and the folder paths say whose queries they are, for example Dina Developer's queries, and the banner has the button "Back to my saved queries". The review of a person's history has the same banner and a button "Back to my history".
- **Where:** /saved-queries?review= and /history?user=; light, 1440x900, auditor.
- **Steps:** (1) Open Activity &gt; Saved queries &gt; Dina Developer. (2) Read the tree and the list heading. (3) Open Activity &gt; History &gt; Dina Developer.
- **Expected:** "Dina Developer's queries"; both review pages carry the same banner with a way back.
- **What happens:** The tree and the heading say "My queries" under a banner that says you are reviewing Dina's.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:277 (ListTitle uses the folder's own name) and Shared/Library/LibraryTree.razor; src/AkmlSql.Web/Pages/History.razor:55-57.
- **Suggested fix:** When _forUserId is set, show the reviewed person's name for the root folder.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/12-review-saved-dev.png](../../.playwright-mcp/dec29/admin-ops/12-review-saved-dev.png)

<a id="ad-49"></a>
#### AD-49 (Low) On a phone, "Who can use it" breaks the names into three-letter pieces

- **Now:** Fixed. Below 600 px each name has a line of its own, with its access and Remove below it. The dialog for shared folders does the same.
- **Where:** /admin/connections &gt; Who can use it; light and dark, 375x740, owner.
- **Steps:** (1) Open Who can use it for a connection with a few roles, at 375 px wide.
- **Expected:** Names readable, for example above their access box, as the table behind the dialog does at this width.
- **What happens:** "Administrator" reads "Adm / inistr / ator" and "Report reader" takes four lines.
- **Measured:** Name column 47 px (31 px of text) at 375; 197 px at 768.
- **Cause:** src/AkmlSql.Web/Shared/Admin/ConnectionGrantsEditor.razor:96 (overflow-wrap: anywhere) in a table that does not use .akml-table--stack.
- **Suggested fix:** Give the grants table the akml-table--stack class and data-label on its cells.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [admin-ops/14-grants-375.png](../../.playwright-mcp/dec29/admin-ops/14-grants-375.png)

<a id="ad-50"></a>
#### AD-50 (Low) On a slow link, Administration says "No shared connections yet" and "No shared folders yet" before the list arrives

- **Now:** Fixed. Every Administration page and Format styles shows "Loading…" until the answer is there, and says that a list is empty only when it is. When a list cannot be read, the page says so; on the Administration pages "Try again" reads it once more.
- **Where:** /admin/connections and /admin/folders (also /admin/users, /admin/security, /admin/backups, /styles), light theme, 1440x900, owner, 800 ms each way.
- **Steps:** (1) Reach the server with 800 ms latency each way. (2) Sign in as owner and open Administration &gt; Connections, then Shared folders, Users, Security and Backups.
- **Expected:** "Loading…" until the answer is there, as on History, Snippets, Saved queries and Team mode.
- **What happens:** Connections and Shared folders claim that nothing exists and ask to create one, then the real list replaces it. Users shows an empty table with headings, Security and Backups only a title, Format styles empty groups.
- **Measured:** Wrong "none yet" text for about 1.7 s; empty Users table for 3.3 s (round trip 1.6 s)
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminConnections.razor:35 and src/AkmlSql.Web/Pages/Admin/AdminFolders.razor:36 test only Count == 0; there is no loaded flag.
- **Suggested fix:** Start with a null list and show "Loading…" while it is null, in one shared place for the admin pages.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [resilience/23-loading-_admin_connections.png](../../.playwright-mcp/dec29/resilience/23-loading-_admin_connections.png)

<a id="ad-51"></a>
#### AD-51 (Low) When a permission is granted while the refused page is open, the page opens empty and says there is nothing there

- **Now:** Fixed. The page loads its content as soon as the permission is granted. When the button you were on goes away with the refusal, the page title takes the focus. A dialog or a question that was open when the permission was taken away does not come back.
- **Steps:** (1) Person A opens /admin/connections without the permission and sees "Connections needs the Manage shared connections and grants permission, which your account does not have. Ask an administrator for it if you need this page." (2) The owner gives A the role "Connection keeper" in Administration &gt; Users. (3) A watches the page, then reloads it.
- **Expected:** The page loads its content when it becomes available.
- **What happens:** Within half a second the refusal is replaced by the real page with "No shared connections yet. Add one, then choose who can use it." It stays like that. After a reload the connections are listed. The same on Users (role Helpdesk): an empty table, and the Add user dialog offers no roles.
- **Cause:** src/AkmlSql.Web/Shared/Admin/AdminPage.razor:135.
- **Suggested fix:** Have AdminPage raise a callback when it goes from refused to allowed, and let each page run its load from it.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/a4a-2-granted.png](../../.playwright-mcp/dec29/xconn/a4a-2-granted.png)

<a id="ad-52"></a>
#### AD-52 (Low) On Backups, a folder you typed but did not save is replaced by the old one when you press another button

- **Now:** Fixed. The folder you typed stays in the box until you save it or leave the page, also when you press Refresh or Back up now.
- **Steps:** (1) Administration &gt; Backups. Type another folder in "Backup folder on the server". (2) Click Refresh (or Back up now). (3) Click Save folder.
- **Expected:** The typed folder stays in the box until it is saved or the page is left.
- **What happens:** The box goes back to the old folder without a word. Save folder answers "Backup folder saved.", and the folder is still the old one, also after a reload.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminBackups.razor:132.
- **Suggested fix:** Set _folder from the reply only on the first load and after a successful SetFolder.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xconn/f2-2-after.png](../../.playwright-mcp/dec29/xconn/f2-2-after.png)

<a id="ad-53"></a>
#### AD-53 (Low) The label of "Open the Editor" almost disappears under the pointer on a refused Administration page

- **Now:** Fixed. The label keeps its white colour on the darker blue, without an underline, as on every other blue button.
- **Steps:** (1) Sign in as reader and open /admin/users: "Users needs the Manage users permission, which your account does not have." (2) Move the pointer onto "Open the Editor"
- **Expected:** White label on the darker blue, as on every other blue button.
- **What happens:** The label turns blue on blue and gets an underline. In the light theme it can hardly be seen; in the dark theme it is hard to read. High contrast is fine.
- **Cause:** src/AkmlSql.Web/Shared/Admin/AdminPage.razor:33.
- **Suggested fix:** Add `a.akml-btn--primary:hover { color: var(--akml-text-onaccent); text-decoration: none; }` to shell.css, with the same treatment of the underline for `a.akml-btn:hover`.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xai/refusal-1-light-hover.png](../../.playwright-mcp/dec29/xai/refusal-1-light-hover.png)

<a id="ad-54"></a>
#### AD-54 (Low) Moving through the Administration menu with the keyboard loses your place at every page

- **Now:** Fixed. "Skip to content" is now the first thing Tab reaches; it goes to the SQL editor or to the title of the page. The focus stays on the menu item you pressed, so Tab goes on from there, as in Settings. After a link on the page itself, the title of the new page takes the focus.
- **Where:** /admin/\* &gt; left menu (light and high contrast, owner)
- **Steps:** (1) Open Administration &gt; Users and Tab to 'Connections' in the left menu. (2) Press Enter, then Tab.
- **Expected:** Focus stays on the menu item, as it does in the Settings menu and the main menu, or moves to the new page's title.
- **What happens:** Focus falls back to the document. The next Tab starts again at "Users", so going on to the content of Backups means passing the whole menu again. A screen reader is told nothing: no focus, no announcement. There is no skip link either. The Settings menu keeps its focus, so the two menus behave differently.
- **Measured:** After Enter the focus is on the page body, and the next Tab goes to "Users". From there it is about 9 Tabs to the first field on Security.
- **Cause:** src/AkmlSql.Web/Shared/Admin/AdminPage.razor:23 and :45 (every page renders its own &lt;AdminNav&gt;, so the focused link is thrown away when the page changes)
- **Suggested fix:** Move AdminNav into a layout shared by the /admin pages, or focus the new page's h1 (tabindex=-1) after a menu navigation.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/admin-nav-focus-lost.png](../../.playwright-mcp/dec29/visual/admin-nav-focus-lost.png)

<a id="ad-55"></a>
#### AD-55 (Low) Add shared connection does not show which field is wrong

- **Now:** Fixed. Every wrong field is marked and has its message below it, and the first one takes the focus and scrolls into view. A name that is already used is reported at the Name box too.
- **Where:** /admin/connections &gt; Add connection &gt; Save with an empty form (dark 1440x900, light 375x812)
- **Steps:** (1) Open Administration &gt; Connections &gt; Add connection. (2) Press Save without filling anything in.
- **Expected:** Name is marked, gets the focus and carries its message, as in Add user.
- **What happens:** One line at the bottom says 'A connection name has 1 to 100 characters.'. Name is not marked. At 375 px the Name box is scrolled out of view, so nothing on screen shows where the problem is.
- **Measured:** aria-invalid absent; focus stays on Save.
- **Cause:** src/AkmlSql.Web/Shared/Admin/ConnectionEditor.razor:25 (name box without aria-invalid) and :122-125 (one list of problems at the bottom)
- **Suggested fix:** Mark the refused box with aria-invalid and move the focus to it.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/admin-connections-add-errors-light-375.png](../../.playwright-mcp/dec29/visual/admin-connections-add-errors-light-375.png)

<a id="ad-56"></a>
#### AD-56 (Low) A built-in role shows its permissions as pale grey ticks that are hard to read, worst in high contrast

- **Now:** Fixed. View shows a list in words, by group, with a check mark before each permission the role has and "None" for an empty group. The role's name is in the title.
- **Where:** /admin/roles &gt; View (all themes; worst in high contrast)
- **Steps:** (1) Open Administration &gt; Roles. (2) Click View on Administrator.
- **Expected:** It is clear at a glance which permissions the role has.
- **What happens:** Granted permissions are disabled checkboxes: a pale grey box with a white tick, close to the look of an empty box. The role's name sits in a normal text box, although nothing can be edited. This was item 8 of TV15.
- **Measured:** Ticks drawn by the browser's disabled style, light grey on white.
- **Cause:** src/AkmlSql.Web/Shared/Admin/RoleEditor.razor (the read-only view uses disabled inputs)
- **Suggested fix:** For a built-in role list the granted permissions as text with a check icon.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/hc-role-view-2.png](../../.playwright-mcp/dec29/visual/hc-role-view-2.png)

<a id="ad-57"></a>
#### AD-57 (Low) Checkboxes in the Team dialogs stand closer together than the accessibility minimum

- **Now:** Fixed. Every row with a checkbox is at least 24 px high, in the role editor, in Add user and in the list of events.
- **Where:** /admin/roles &gt; Edit, /admin/users &gt; Add user, /admin/activity &gt; Events (all themes)
- **Steps:** (1) Open Edit on a role, Add user, or the Events filter. (2) Measure the rows of checkboxes.
- **Expected:** Each target is at least 24 px high, or 24 px from the next (WCAG 2.5.8, level AA).
- **What happens:** The rows are 19 px high with 2 px between them, so on a touch screen the neighbouring permission or event is easily hit. The project's axe gate does not check this rule.
- **Measured:** Row 19 px, distance 21 px, in 3 of 3 lists.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/shell.css:181 (.akml-field-inline has no minimum height)
- **Suggested fix:** Give .akml-field-inline min-height: 24px.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/hc-role-view-2.png](../../.playwright-mcp/dec29/visual/hc-role-view-2.png)

<a id="ai"></a>
### AI: AI assistance in the browser

<a id="ai-1"></a>
#### AI-1 (Medium) A key shown for one agent is then displayed as the key of another agent

- **Now:** Fixed. A shown key belongs to its agent. When you select or delete another agent, the key is hidden again, and "Show" and "Copy" give the key of the agent on screen.
- **Where:** /settings/ai-assistance &gt; agent list, keyboard, light, 1440x900.
- **Steps:** (1) Add Alpha and Bravo, each with its own key. (2) Select Alpha and click Show. (3) Move focus to Bravo in the list and press Delete. (4) Press Escape in the dialog.
- **Expected:** Bravo's details with its key hidden.
- **What happens:** Bravo's details show Alpha's key in clear text with Copy and Hide. Copy would give the wrong key, and a key stays visible that the user believes is hidden.
- **Measured:** Bravo's API key line read ALPHA-SECRET-111; its stored key is BRAVO-SECRET-222. The screenshot is from the first run, with other agent names.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:324: the Delete key sets _selectedId directly; Select (:316) clears _shownKey and _detailTest, this path does not.
- **Suggested fix:** Call Select(id) before DeleteAsync, or clear _shownKey there.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-wrong-key-shown.png](../../.playwright-mcp/dec29/classic-ai/ai-wrong-key-shown.png)

<a id="ai-2"></a>
#### AI-2 (Medium) In high contrast, the chosen AI template and the one under the mouse are black pills with no readable name

- **Now:** Fixed. In high contrast the name of the chosen template and of the one under the mouse is in the opposite colour of the fill, so you can read it, also with a dark Windows contrast theme.
- **Where:** /settings/ai-assistance &gt; Start from a template (high contrast; also Windows contrast themes)
- **Steps:** (1) Settings &gt; General &gt; Theme: High contrast. (2) Open Settings &gt; AI assistance &gt; Add agent. (3) Look at the preselected OpenAI template, then move the mouse over Groq.
- **Expected:** White text on the black fill, as in the Settings menu and the agent list.
- **What happens:** The names 'OpenAI' and 'Groq' disappear: black on black. With a dark Windows contrast theme the pill is blank white. The selected agent in the list next to it is readable.
- **Measured:** #000000 on #000000 = 1:1 for .is-on and for :hover.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/settings.css:272-279 (.akml-agents__template:hover and .is-on set the fill but there is no high-contrast text colour)
- **Suggested fix:** Add [data-akml-theme="high-contrast"] .akml-agents__template:hover and .is-on { color: var(--akml-text-onaccent); }.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/hc-template-hover.png](../../.playwright-mcp/dec29/visual/hc-template-hover.png)

<a id="ai-3"></a>
#### AI-3 (Medium) Editing or deleting an agent while its test runs brings the old agent back and loses the new API key

- **Now:** Fixed. The result of a test is recorded only when the agent still exists with the same service, model and address. A saved change with its new key stays, a deleted agent stays deleted, and the running test is cancelled. **Left:** If only the key is changed in a second window while this one tests the agent, the status still shows the result for the old key.
- **Steps:** (1) Settings &gt; AI assistance: add a Custom agent "Company AI" whose server does not answer (https://wrong-host.example.test/v1, key FAKE-OLD-KEY-AAA) (2) Click Test connection; it shows "Testing…" and Edit and Delete stay available. (3) Click Edit, enter the right server (https://right-host.example.test/v1), model good-model and the new key FAKE-NEW-KEY-BBB, Save. (4) Wait until the test gives up after 30 seconds, then reload. (5) Second case: Delete the agent during the test and confirm.
- **Expected:** The saved changes stay; a deleted agent stays deleted; the late test result is dropped.
- **What happens:** Right after Save: "Saved Company AI.", new server, and Show displays FAKE-NEW-KEY-BBB. When the test ends the agent is back to https://wrong-host.example.test/v1, model hang, "Failed", and the API key line reads "None — this endpoint is called without one". Both the new key and the old key are gone, and there is no message about it. Delete: "Deleted Company AI." and the agent leaves the list, then it is back in the list, without a key, when the test ends. Both are still so after a reload.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:986.
- **Suggested fix:** After the test, read the agent again with Vault.GetConfigAsync(c.Id). Record LastCheck only if it still exists with the same provider, model and endpoint, and show _detailTest only if that agent is still selected.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xai/race-edit-1-2-test-ended.png](../../.playwright-mcp/dec29/xai/race-edit-1-2-test-ended.png)

<a id="ai-4"></a>
#### AI-4 (Medium) An agent is saved as 'Ready' for a model and key that were never tested

- **Now:** Fixed. As soon as you change the model, the key, the address or the provider, the test result goes away, and the agent is saved as "Not tested". A test that is still running is cancelled. **Left:** An agent that was marked Ready this way before the update keeps that status until you test it again.
- **Where:** /settings/ai-assistance &gt; agent form &gt; Test connection, light, 1440x900.
- **Steps:** (1) Add a Custom agent with a working model and key and click Test connection: Connected. (2) Change the key to a wrong one and the model to one that does not exist. (3) Click Save.
- **Expected:** Changing model, key or endpoint removes the test result; the agent is saved as Not tested.
- **What happens:** 'Connected - ok answered in 109 ms.' stays under the form, and the saved agent, now with model s404, carries a green Ready pill. It is still there after a reload.
- **Also:** The same happens when another template or agent is picked while the test is still running.
- **Measured:** list after reload: 'Stale Custom (OpenAI-compatible) · s404 Active Ready'.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:837 stores _formTest whatever changed since the test; OnApiKeyChanged (:589) and the Model box do not clear it.
- **Suggested fix:** Set _formTest to null when provider, model, endpoint or key changes.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-stale-test-saved.png](../../.playwright-mcp/dec29/classic-ai/ai-stale-test-saved.png)

<a id="ai-5"></a>
#### AI-5 (Medium) Test connection says 'Connected' when the address is not an AI service at all

- **Now:** Fixed. The test reads the reply. A web page, an error, a broken or an empty reply fails it, and the message names the server and says what to check. **Left:** An agent that was marked Ready before the update keeps that status until you test it again.
- **Where:** /settings/ai-assistance &gt; agent form &gt; Test connection, light, 1440x900.
- **Steps:** (1) Add a Custom agent whose endpoint answers 200 with an HTML page (a mistyped address, a proxy login page) (2) Click Test connection. (3) Repeat with an answer {"error":...}, broken JSON and an empty answer. (4) Save and ask a question in Chat.
- **Expected:** The test fails and says the server did not send an AI answer.
- **What happens:** All four say 'Connected - ... answered in N ms.' and are saved as Ready. In Chat, three of the four (HTML, error body, empty) then gave no answer and left the question in the box.
- **Measured:** 4 of 4 wrong answers reported as Connected.
- **Cause:** src/AkmlSql.Web/Services/IAiClientFactory.cs:370-375: any 2xx status is success; the body is read but not parsed.
- **Suggested fix:** Parse the body with the same ExtractText the real call uses and fail the test when there is no text.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-test-html-connected.png](../../.playwright-mcp/dec29/classic-ai/ai-test-html-connected.png)

<a id="ai-6"></a>
#### AI-6 (Medium) When the AI service does not answer, the question disappears after 100 seconds without any message

- **Now:** Fixed. After 100 seconds Chat and Actions say that the provider did not answer and offer "Retry"; Chat keeps your question in the box. An empty answer gets its own message, "The provider sent an empty answer." **Left:** Once a reply has started there is no time limit: after 60 seconds of silence the page says so, and "Stop" ends the wait.
- **Where:** Editor &gt; AI &gt; Chat and Actions, light, 1440x900.
- **Steps:** (1) Use an agent whose server accepts the call but never answers. (2) Ask a question in Chat and wait. (3) Do the same with Explain on the Actions tab. (4) Repeat in Chat with a server that returns an empty answer.
- **Expected:** A message such as 'No answer from the provider after 100 seconds' or 'The provider sent an empty answer', with Retry.
- **What happens:** Chat shows 'Asking ...', then the empty welcome screen returns and the question is back in the box. Actions goes back to the plain buttons. Neither shows an error or Retry. The empty answer looks like nothing was sent.
- **Measured:** Chat 100,116 ms and 100,279 ms; Actions 100,913 ms; toasts 0.
- **Cause:** src/AkmlSql.Web/Shared/AiChatPanel.razor:452-456 and Shared/AiPanel.razor:206-209 treat every OperationCanceledException as a newer request; HttpClient's 100 s timeout is one too. AiChatPanel.razor:490-498 removes the turns when the answer is empty.
- **Suggested fix:** If the token was not cancelled by the panel, or the stream ended with no text, set _lastError and offer Retry.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/chat-hang-end-2.png](../../.playwright-mcp/dec29/classic-ai/chat-hang-end-2.png)

<a id="ai-7"></a>
#### AI-7 (Medium) A running AI answer cannot be stopped without deleting the whole conversation

- **Now:** Fixed. While an answer runs, "Send" becomes "Stop", and Escape does the same. What arrived stays, marked as incomplete; a question without an answer goes back into the box. The Actions tab has a "Stop" button too. **Left:** "New chat" still clears the conversation at once, without a question.
- **Where:** Editor &gt; AI &gt; Chat while an answer streams; Actions has no stop at all.
- **Steps:** (1) Ask one question and get an answer. (2) Ask a second one of a slow agent. (3) Look for a way to stop it; try Escape. (4) Click New chat.
- **Expected:** Stop ends the answer and keeps what was said, or New chat asks first.
- **What happens:** Send is only disabled and Escape does nothing. New chat is the only way out: it removes the earlier question and answer too, with no question and no undo, also from storage. Note: spec 046 FR-042/043 decided that New chat stops the stream; it does not name a separate Stop for the web.
- **Measured:** 4 turns before, 0 after New chat; dialog none, toast none.
- **Cause:** src/AkmlSql.Web/Shared/AiChatPanel.razor:671-694 (NewChatAsync cancels, then ClearAsync deletes the stored history). AiPanel.razor has no cancel control.
- **Suggested fix:** Turn Send into Stop while busy (cancel _cts; the partial-answer handling already exists) and do the same on Actions.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/chat-streaming.png](../../.playwright-mcp/dec29/classic-ai/chat-streaming.png)

<a id="ai-8"></a>
#### AI-8 (Medium) 'Fully local' refuses an AI server that runs on this computer

- **Now:** Fixed. An agent on this computer, also one with the Custom provider, stays active under Fully local and answers in Chat, in Actions and as ghost text. Chat and Actions refuse an agent elsewhere and say why and what to do. Fully local chosen in one window holds in every window from the next request on, and an older Settings page no longer takes it back.
- **Where:** /settings/ai-assistance &gt; Privacy: Fully local, light, 1440x900.
- **Steps:** (1) Add a Custom agent with endpoint http://127.0.0.1:.../v1 (the 'Local server (vLLM, llama.cpp)' template makes the same kind); its details say 'runs on your machine'. (2) Set Privacy to Fully local. (3) Click Set as active. (4) Open Chat.
- **Expected:** The agent stays active: nothing leaves the computer.
- **What happens:** A toast says 'the cloud agent is no longer active', and Set as active says 'My local model uses a cloud provider and can't be active'. Chat then says 'No AI agent configured. Add an agent', although one exists.
- **Also:** A hint on the page says that only Ollama or LM Studio can be the active agent, so the rule may be meant. But the same page labels this agent "runs on your machine", so it contradicts itself.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:932, :960 and :1063 use AiProviders.IsLocal (only ollama and lmstudio); the subtitle (:375) uses RunsLocally (:216), which knows loopback endpoints.
- **Suggested fix:** Use RunsLocally(provider, endpoint) in the three checks, and in Chat name Fully local as the reason.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-fully-local-custom-2.png](../../.playwright-mcp/dec29/classic-ai/ai-fully-local-custom-2.png)

<a id="ai-9"></a>
#### AI-9 (Medium) Insert at caret on the AI Actions tab puts the whole answer, explanation included, into the SQL script

- **Now:** Fixed. The result is shown as in Chat: text as text, and each piece of SQL with its own "Copy" and "Insert at caret". Only that SQL goes into the script, on lines of its own, and a single Ctrl+Z takes it out again. **Left:** Where it is not clear where the SQL starts or ends, there is only "Copy".
- **Where:** Editor &gt; AI &gt; Actions &gt; Insert at caret, light, 1440x900.
- **Steps:** (1) Write SELECT \* FROM dbo.Customers; and click Explain. (2) The model answers with text and a fenced sql block. (3) Click Insert at caret.
- **Expected:** Only the SQL is inserted, on its own line, or each code block has its own Insert as in Chat.
- **What happens:** Prose, ## headings and ``` fences go into the script, starting on the same line as the existing statement: 'SELECT \* FROM dbo.Customers;Here are \*\*two\*\* ways...'. The panel also shows the raw markdown that Chat formats. The code comment says Ctrl+Z restores the text; that was not tried.
- **Measured:** 26 lines inserted, 2 of them SQL. The mock always answers in markdown; some prompts ask real models for plain text.
- **Cause:** src/AkmlSql.Web/Shared/AiPanel.razor:87 (&lt;pre&gt;@_lastResult&lt;/pre&gt;) and Pages/Editor.razor:2898-2901 (InsertAtCaretAsync of the whole text).
- **Suggested fix:** Show the result with ChatMessageView, as Chat does, so each code block has Copy and Insert.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-actions-inserted-2.png](../../.playwright-mcp/dec29/classic-ai/ai-actions-inserted-2.png)

<a id="ai-10"></a>
#### AI-10 (Medium) Keyboard focus is lost after almost every action on the AI assistance page

- **Now:** Fixed. Edit moves the focus into the form, Save and Cancel return it to the agent in the list, and Delete moves it to the next agent. Test connection and Set as active keep it.
- **Where:** /settings/ai-assistance, keyboard only.
- **Steps:** (1) Focus Edit and press Enter. (2) Press Tab. (3) Repeat with Cancel, Test connection and Set as active.
- **Expected:** Edit moves focus into the form; Cancel and Save return it to the agent; Test and Set as active keep it.
- **What happens:** Focus falls to the page body each time. After Edit the next Tab lands on a select box outside the form (Privacy), past the form just opened. Add keeps focus on the Add button.
- **Also:** The same happens with Show and Hide beside a stored key: a second Enter does not hide the key again.
- **Measured:** activeElement = BODY after Edit, Cancel, Test connection and Set as active (5 of 6 key presses tried)
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor: no FocusAsync call in the file; the likely reason is that the focused button is removed or disabled when the panel changes mode (not traced).
- **Suggested fix:** Focus the Name box when the form opens and the selected list item when it closes; keep busy buttons focusable with aria-disabled.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more.

<a id="ai-11"></a>
#### AI-11 (Low) The first-agent form starts on OpenAI, which cannot work in the browser

- **Now:** Fixed. The form starts with "Choose a provider…", and OpenAI and Azure OpenAI are marked "(desktop only)". Chat does not offer such an agent, and when it is the active one, Chat and Actions say "can't be used directly from the browser" before anything is typed.
- **Where:** /settings/ai-assistance with no agents, then Editor &gt; AI.
- **Steps:** (1) Open AI assistance as a new user. (2) Enter a model and an OpenAI key and click Save. (3) Open AI &gt; Chat and ask something.
- **Expected:** The form starts on a provider that works in the browser, or on none.
- **What happens:** The agent is saved, made active and marked 'Desktop only'. Chat answers "'openai' can't be used directly from the browser" and Actions says "openai can't be used...", with the internal id in place of the name. A small hint under the form does say so before saving.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:1118 (ProviderId = "openai"); raw id at Services/IAiClientFactory.cs:109 and in the notice of Shared/AiPanel.razor (&lt;strong&gt;@_activeProvider&lt;/strong&gt;).
- **Suggested fix:** Start with no template chosen, mark OpenAI and Azure OpenAI 'desktop only' in the template list, and use the display name in both messages.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-panel-openai.png](../../.playwright-mcp/dec29/classic-ai/ai-panel-openai.png)

<a id="ai-12"></a>
#### AI-12 (Low) Importing an older settings file can leave one service's API key on another service, and send it there

- **Now:** Fixed. A key follows its service and server. When an imported file gives an agent another service, the stored key is removed and a message names the agent and the service. If the new service needs a key, the agent says "Needs a key". **Left:** A key that an earlier import left on the wrong service stays there; enter the right key by hand.
- **Steps:** (1) Classic sandbox, Settings &gt; AI assistance: + Add agent, template Google Gemini, key FAKE-gemini-KEY-AAA, Save. (2) Export… the settings. (3) Edit the same agent: Provider Custom, endpoint https://api.groq.com/openai/v1, model llama-3.3-70b-versatile, key FAKE-GROQ-KEY-BBB, Save (the form says "The stored key belongs to Google Gemini and is removed. Enter a key for Groq.") (4) Import… the exported file. (5) Click Show beside the key, then Test connection, then send a chat message.
- **Expected:** As in the edit form: the key belongs to another service, so it is dropped and the agent says "Needs a key — click Edit and enter it".
- **What happens:** Toast "Imported 7 sections.". The agent is Google Gemini again and says "Stored, encrypted in this browser"; Show displays FAKE-GROQ-KEY-BBB. Test connection and an ordinary chat message both sent "Authorization: Bearer FAKE-GROQ-KEY-BBB" to generativelanguage.googleapis.com. The user reads only "Gemini refused the request (HTTP 400, INVALID_ARGUMENT)." Nothing says that the key of another service was used.
- **Cause:** src/AkmlSql.Web/Services/IAiKeyVault.cs:313.
- **Suggested fix:** Use `AiProviders.KeyFollows(existing.Config.ProviderId, existing.Config.Endpoint, config.ProviderId, config.Endpoint)` for every provider in UpsertConfigAsync, and drop the `!= Custom ||` part.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xai/import-gemini-1-key-shown.png](../../.playwright-mcp/dec29/xai/import-gemini-1-key-shown.png)

<a id="ai-13"></a>
#### AI-13 (Low) Choosing Ollama, LM Studio or Azure after a template keeps the template's cloud address

- **Now:** Fixed. When you choose another provider, the template's address goes away (Custom keeps it) and the template is no longer marked. An address you typed stays if the new provider takes one; Save refuses one that Ollama or LM Studio cannot be called at, and points to Custom.
- **Steps:** (1) + Add agent, click the Groq chip. (2) Change Provider to Ollama (local) (3) Look at the Endpoint box and the chips, then Save, Test connection and send a chat message.
- **Expected:** The template's address is cleared (the hint shows http://localhost:11434) and no chip stays selected, as already happens with the model.
- **What happens:** Provider "Ollama (local)", Endpoint "https://api.groq.com/openai/v1", the Groq chip still selected, and the hint "Ollama runs locally and does not use an API key." Save is accepted ("Added Ollama."). The details say "Ollama · runs on your machine" with the Groq address. Test connection: "The endpoint is not one this provider may use from the browser. Check the Endpoint." Chat: "AI provider 'ollama' is not allowed to fetch 'https://api.groq.com'. The browser refuses the request before it hits the network."
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:776.
- **Suggested fix:** In OnProviderChanged also clear the endpoint when it belongs to a template whose provider is not the new one, as is already done for the model.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xai/provider-ollama-1-1-form.png](../../.playwright-mcp/dec29/xai/provider-ollama-1-1-form.png)

<a id="ai-14"></a>
#### AI-14 (Low) Chat offers an agent that has no key and then blames the key

- **Now:** Fixed. An agent without its key is not offered in Chat. If it is the active one, Chat and Actions say that it "has no API key" and link to Settings, and nothing is sent. The service is named as in Settings, for example Groq.
- **Where:** Editor &gt; AI &gt; Chat agent picker, after a settings import.
- **Steps:** (1) Export settings with a Groq agent and import them in another browser. (2) Settings shows the agent as Needs key. (3) Open Chat and send a question.
- **Expected:** The agent is not offered, or Chat says it needs a key.
- **What happens:** The question is sent and Chat says 'Groq rejected the API key. Check the API key', though none is stored. The picker also calls it 'Groq · Custom · model' while Settings says 'Groq · model'.
- **Measured:** api.groq.com was stubbed inside the test browser; nothing was sent to the real service.
- **Cause:** src/AkmlSql.Web/Shared/AiAgentSelector.razor:68-69: IsUsable asks AiAgentResolver.RequiresApiKey(providerId), which lets the custom provider through; Settings uses AiProviders.KeyRequired(provider, endpoint) (AiAssistanceSection.razor:245).
- **Suggested fix:** Use AiProviders.KeyRequired in IsUsable, and the template label in the picker.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/groq-imported-chat.png](../../.playwright-mcp/dec29/classic-ai/groq-imported-chat.png)

<a id="ai-15"></a>
#### AI-15 (Low) Importing settings can go past the limit of 20 agents

- **Now:** Fixed. The import stops at 20 agents. A message names the ones that were left out and says how to add them. Agents you already have are still updated. **Left:** A list that already holds more than 20 from an earlier import is not cut.
- **Where:** /settings &gt; Import, then AI assistance.
- **Steps:** (1) Have 2 agents. (2) Import a settings file with 20 other agents.
- **Expected:** The import stops at 20 and says which agents were left out.
- **What happens:** The list reads '22 of 20' and the toast only says 'Imported 7 sections.'.
- **Measured:** 22 of 20; 23 agents in an earlier run.
- **Cause:** src/AkmlSql.Web/Services/Settings/SettingsSections.cs:346-366 (ImportAsync upserts every provider without a count check).
- **Suggested fix:** Count before each new agent and report the rest as skipped.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/after-import-22.png](../../.playwright-mcp/dec29/classic-ai/after-import-22.png)

<a id="ai-16"></a>
#### AI-16 (Low) The settings export says it holds no keys, but a key typed in the endpoint address is in the file

- **Now:** Fixed. The part of an address that can hold a key, after a question mark or before the @ sign, is left out of the file, and a message names the agent. The export also says that the addresses of AI agents are in the file. **Left:** A key inside the path of an address stays in the file; the export names the agent only when the path holds a long code.
- **Where:** /settings &gt; Export, with a Custom agent.
- **Steps:** (1) Add a Custom agent with endpoint http://127.0.0.1:48581/v1?api_key=TOPSECRET123. (2) Click Export. (3) Open the file.
- **Expected:** The query part of the endpoint is left out, or the message warns about it.
- **What happens:** The file contains TOPSECRET123, while the toast says 'The file holds no keys, passwords or connections.' Keys entered in the API key box are not in the file.
- **Cause:** src/AkmlSql.Web/Services/Settings/SettingsSections.cs:336 writes Endpoint as typed; toast at Pages/Settings.razor:211.
- **Suggested fix:** Drop the query string and user info from exported endpoints.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/export-toast.png](../../.playwright-mcp/dec29/classic-ai/export-toast.png)

<a id="ai-17"></a>
#### AI-17 (Low) Retry in Chat throws away the question the user has just rewritten

- **Now:** Fixed. Retry sends the question as it stands in the box when you have rewritten it. With an empty or unchanged box it asks the same question again.
- **Where:** Editor &gt; AI &gt; Chat after a failed answer.
- **Steps:** (1) Ask a question that fails (HTTP 500) (2) Rewrite the question in the box. (3) Click Retry.
- **Expected:** The rewritten text is sent, or kept.
- **What happens:** The first question is sent again and also replaces the rewritten text.
- **Cause:** src/AkmlSql.Web/Shared/AiChatPanel.razor:596 (_pending = message in RetryAsync).
- **Suggested fix:** If the box differs from the failed question, send the box text.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/chat-retry-overwrites.png](../../.playwright-mcp/dec29/classic-ai/chat-retry-overwrites.png)

<a id="ai-18"></a>
#### AI-18 (Low) Duplicating an agent with a 40-character name gives copies with the same name, which then cannot be edited

- **Now:** Fixed. The name is shortened before "(copy)" is added, so every copy has a name of its own. With the form open, another agent in the list opens; if you typed something, "Unsaved changes" asks first.
- **Where:** /settings/ai-assistance &gt; Duplicate.
- **Steps:** (1) Add an agent with a 40-character name. (2) Click Duplicate twice. (3) Edit a copy, change only the model, Save.
- **Expected:** The copy gets a name of its own, for example a shortened name plus (copy).
- **What happens:** Three agents have the same name; saving a copy is refused with 'Another agent is already named ...'. With the form open, clicking another agent in the list does nothing and says nothing.
- **Measured:** 3 identical names.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:801 cuts the suffix off with Substring(0, 40); :312 returns silently while the form is open.
- **Suggested fix:** Shorten the base name before adding the suffix.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-dup-long.png](../../.playwright-mcp/dec29/classic-ai/ai-dup-long.png)

<a id="ai-19"></a>
#### AI-19 (Low) Speaker names in Chat are slightly too pale to meet the contrast rule

- **Now:** Fixed. Speaker names and the copy button of a message use the normal text colour, so they are easy to read in light, dark and high contrast.
- **Where:** Editor &gt; AI &gt; Chat, 'You' in light and the agent name in dark.
- **Steps:** (1) Ask a question in Chat. (2) Run axe on the chat in the light and dark themes.
- **Expected:** At least 4.5:1.
- **What happens:** Two labels are below it.
- **Measured:** 'You' in light 4.23:1 (#2563eb on #dbeafe); agent name in dark 4.03:1 (#94a3b8 on #334155); 12 px bold.
- **Cause:** src/AkmlSql.Web/Shared/AiChatPanel.razor:191 and :201 (role label colours on the bubble fills).
- **Suggested fix:** Use the primary text colour for the labels.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/chat-dark.png](../../.playwright-mcp/dec29/classic-ai/chat-dark.png)

<a id="ai-20"></a>
#### AI-20 (Low) After a broken-off AI action the message says the result is above, but it is below

- **Now:** Fixed. The message says "The result below is incomplete." It stands above the result, only while there is one, and also comes after you stop an action.
- **Where:** Editor &gt; AI &gt; Actions.
- **Steps:** (1) Click Explain with a server that drops the connection in the middle of the answer.
- **Expected:** 'The result below is incomplete.'.
- **What happens:** 'The result above is incomplete.' stands above the result.
- **Measured:** message top 301.75 px, result top 458.97 px.
- **Cause:** src/AkmlSql.Web/Shared/AiPanel.razor:229; the error is rendered at :76, the result at :87.
- **Suggested fix:** Change 'above' to 'below'.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/ai-actions-trunc.png](../../.playwright-mcp/dec29/classic-ai/ai-actions-trunc.png)

<a id="ai-21"></a>
#### AI-21 (Low) Settings search finds nothing for 'api key', 'groq' or 'template'

- **Now:** Fixed. Searching for api key, template or the name of a service such as Groq, DeepSeek or Mistral finds the AI agents.
- **Where:** /settings &gt; Search settings.
- **Steps:** (1) Type api key in Search settings. (2) Try groq, then template.
- **Expected:** AI assistance is found.
- **What happens:** 'No setting matches'. 'agent' and 'privacy' do find it.
- **Measured:** 3 of 5 words tried find nothing.
- **Cause:** src/AkmlSql.Web/Services/Settings/SettingsCatalog.cs:108: the keywords have 'key' but not 'api key', and none of the new template names.
- **Suggested fix:** Add 'api key template custom groq openrouter deepseek mistral ...' to the keywords.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [recheck3/193-apikey.png](../../.playwright-mcp/dec29/recheck3/193-apikey.png)

<a id="ai-22"></a>
#### AI-22 (Low) If you are given AI while its settings page is open, the page shows "Loading…" for ever

- **Now:** Fixed. The agents and the other AI settings appear by themselves when an administrator gives you AI, without a reload. When AI is taken away, a key on screen goes with it.
- **Steps:** (1) Sign in as reader (role without AI) and open Settings &gt; AI assistance: "Your role does not include AI assistance." (2) As the owner, in another browser: Administration &gt; Users &gt; Edit reader, tick Analyst, Save. (3) Watch the page of reader.
- **Expected:** The AI agents and the other settings appear without a reload.
- **What happens:** After about 0.6 s the sentence goes away and the section shows "AI agents" with "Loading…", and nothing but the captions under Privacy and Ghost text. It was the same after 1, 5, 15 and 30 seconds. There is no message. After opening General and coming back, the section is complete.
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:287.
- **Suggested fix:** In OnTeamChanged, when AiAllowed is true and _configs is null, run the rest of the initialisation (feature settings, tester and agents) before StateHasChanged.
- **New in this PR:** yes. **Checked:** found in the code, then seen live twice. **Screenshot:** [xai/loading-2-2-stuck.png](../../.playwright-mcp/dec29/xai/loading-2-2-stuck.png)

<a id="ai-23"></a>
#### AI-23 (Low) A test result appears under whichever agent is selected when the test ends

- **Now:** Fixed. The result stays with the agent that was tested, and only that agent shows "Testing…". Another agent can be tested meanwhile.
- **Steps:** (1) Settings &gt; AI assistance with two agents, Alpha (Groq) and Bravo (DeepSeek) (2) Select Alpha and click Test connection. (3) While it runs, click Bravo in the list and wait.
- **Expected:** The result stays with the agent that was tested.
- **What happens:** While the test runs, Bravo's own Test button reads "Testing…" and is off. When it ends, "Connected — slow6 answered in 6110 ms." stands in green under Bravo, whose status says "Not tested".
- **Cause:** src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor:984 sets the result without checking that the tested agent is still selected.
- **Suggested fix:** Store the agent's id with the result, and show it only for that agent.
- **New in this PR:** no, it was there before. **Checked:** seen live twice by one tester. **Screenshot:** [xai/extra-test-under-other-1.png](../../.playwright-mcp/dec29/xai/extra-test-under-other-1.png)

<a id="ss"></a>
### SS: SSMS 22: AI agents in Options

<a id="ss-1"></a>
#### SS-1 (Medium) Pressing Escape to close the template list closes the whole Add AI agent window, and everything typed is lost

- **Now:** Fixed. The first Escape closes the open list, the second one closes the window.
- **Where:** Options &gt; AI assistance &gt; Agents &gt; Add…
- **Steps:** (1) Click Add… and type a name. (2) Open the "Start from a template" list. (3) Press Escape to close the list.
- **Expected:** Only the list closes. A second Escape closes the window.
- **What happens:** The whole window closes at once and the typed values are gone, with no question.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditorDialog.cs: PreviewKeyDown treats Escape as Cancel before an open list can use it.
- **Suggested fix:** Ignore Escape in the window while Keyboard.FocusedElement belongs to an open ComboBox (IsDropDownOpen).
- **New in this PR:** partly: the key handler is older, but the new template list is the first control with the focus. **Checked:** live in SSMS 22; also off-screen, where the provider list does the same. **Screenshot:** [ssms/live/02-list-open.png](../../.playwright-mcp/dec29/ssms/live/02-list-open.png)

<a id="ss-2"></a>
#### SS-2 (Medium) A key typed for one service stays in the box when another template is picked, and OK accepts it, so a Groq key can be sent to OpenRouter

- **Now:** Fixed. A typed key leaves the box when a template or the Provider list moves the form to another service, and the hint says so. It comes back when you return to its service. **Left:** If you type another service's address by hand in the Endpoint box, the key stays, so check it before OK.
- **Where:** Add AI agent.
- **Steps:** (1) Pick the Groq template and type a key. (2) Pick the OpenRouter template. (3) Click Show, or OK.
- **Expected:** The key box is emptied, as it already is for a stored key that was revealed.
- **What happens:** Name, model and address change to OpenRouter, the hint says "Paste the key from OpenRouter's console", but the box still holds the Groq key behind dots. OK saves it, and the next test or question sends it to OpenRouter.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditor.cs: ApplyTemplate drops only a revealed key, not one that was typed.
- **Suggested fix:** Clear a typed key when the template changes the server (the same AiProviderTemplates.SameServer rule as for a stored key).
- **New in this PR:** yes. **Checked:** live in SSMS 22. **Screenshot:** [ssms/live/03-openrouter-with-groq-key.png](../../.playwright-mcp/dec29/ssms/live/03-openrouter-with-groq-key.png)

<a id="ss-3"></a>
#### SS-3 (Medium) Changing the provider after picking a template keeps the template's address and model, and OK accepts the mix

- **Now:** Fixed. Changing the provider brings the new provider's address and model, or an empty box where it has none, and a suggested name changes too. What you typed by hand stays, unless the window knows it as another provider's.
- **Where:** Add AI agent.
- **Steps:** (1) Pick the Groq template. (2) Change Provider to Kimi, Azure OpenAI, Anthropic, OpenAI, Gemini, Ollama or LM Studio. (3) Type a key and click OK.
- **Expected:** Address and model change to the new provider's values, or are emptied.
- **What happens:** All 7 keep the name Groq, the model llama-3.3-70b-versatile and https://api.groq.com/openai/v1, and OK accepts them. By the code, a Kimi or Azure key is then sent to Groq, and an Anthropic, OpenAI or Gemini agent asks for a model that does not exist there.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditor.cs:390 (the Provider change handler never touches the endpoint, and keeps a model whose family it does not know).
- **Suggested fix:** When the change does not come from a template: clear an endpoint that belongs to a template of another provider, and replace a template's model with the new provider's default.
- **New in this PR:** yes. **Checked:** in the real dialog, run off-screen, for 7 providers.

<a id="ss-4"></a>
#### SS-4 (Low) Long agent names are cut without "…", so a duplicated agent looks exactly like the original in the list

- **Now:** Fixed. A name that is too long ends in …, but "(copy)" or a final number stays in sight, and the tooltip has the full name.
- **Where:** AI assistance &gt; Agents list.
- **Steps:** (1) Add an agent from the Qwen template. (2) Click Duplicate.
- **Expected:** The end is marked with "…", the full name is in a tooltip, and "(copy)" can be seen.
- **What happens:** Both rows read "Qwen (Alibaba Clou". Only the summary under the list tells them apart. The Provider column beside it does show "…".
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentListView.cs:319-326: the name is in a horizontal StackPanel, where TextTrimming never applies.
- **Suggested fix:** Use a Grid or DockPanel for the name cell, add a tooltip, and give Name more room than Status.
- **New in this PR:** the layout is older; the new "Qwen (Alibaba Cloud)" template meets it at the default size. **Checked:** live in SSMS 22. **Screenshot:** [ssms/live/06-after-duplicate.png](../../.playwright-mcp/dec29/ssms/live/06-after-duplicate.png)

<a id="ss-5"></a>
#### SS-5 (Low) With the key help open the window grows to 771 px and cannot be resized or scrolled, so OK and Cancel leave a small screen

- **Now:** Fixed. The window is never higher than the screen. The form scrolls, OK and Cancel stay in sight, and a refusal or the key help scrolls into view.
- **Where:** Add AI agent &gt; Where do I get a key?
- **Steps:** (1) Pick Groq, open "Where do I get a key?", click OK without a key.
- **Expected:** The form scrolls and the buttons stay in view.
- **What happens:** 771 px high at 100 % scaling, 789 px with a name error. A 1366 x 768 screen, or 1920 x 1080 at 150 % (about 680 units), has less room, and the window cannot be made smaller.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditorDialog.cs:32-35 (SizeToContent.Height, NoResize) and :82-87 (no ScrollViewer).
- **Suggested fix:** Put the form in a ScrollViewer and limit MaxHeight to the work area.
- **New in this PR:** yes. **Checked:** height measured live in SSMS 22 (771 px; 572 px without the help); this screen is 1032 px high, so the cut-off itself is calculated. **Screenshot:** [ssms/live/04-help-and-refusal.png](../../.playwright-mcp/dec29/ssms/live/04-help-and-refusal.png)

<a id="ss-6"></a>
#### SS-6 (Low) In Edit, the key help tells people to use "Start from a template", which is not there

- **Now:** Fixed. The key help names the template list only when you add an agent. The hint in the web form does the same.
- **Where:** Edit AI agent &gt; Where do I get a key?
- **Steps:** (1) Edit an agent and open the key help.
- **Expected:** The help names only what is on screen.
- **What happens:** "Groq, OpenRouter, DeepSeek, Mistral…: pick the service under Start from a template", but only Add has that list. The web form has the same kind of sentence ("every template above does") by the code.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditor.cs:698-704; web: src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor (the Custom hint).
- **Suggested fix:** Add that line only when a new agent is made.
- **New in this PR:** yes. **Checked:** in the real dialog, run off-screen. **Screenshot:** [ssms/light-5-edit-help.png](../../.playwright-mcp/dec29/ssms/light-5-edit-help.png)

<a id="ss-7"></a>
#### SS-7 (Low) The address for getting a key is plain text in the template hint and in the refusal

- **Now:** Fixed. The address in the template hint and in the refusal is a link that opens the key page in the browser, also with the keyboard.
- **Where:** Add AI agent.
- **Steps:** (1) Pick Groq and click OK without a key.
- **Expected:** The address opens in the browser when clicked, as in the key help.
- **What happens:** "Get a key at https://console.groq.com/keys." and "Groq needs an API key. Create one at https://console.groq.com/keys." can be neither clicked nor selected. The user has to find the help link.
- **Cause:** src/AkmlSql.Shell.Shared/Dialogs/Pages/AiAgentEditor.cs (TemplateHint and the error line are TextBlocks).
- **Suggested fix:** Make both addresses hyperlinks.
- **New in this PR:** yes. **Checked:** live in SSMS 22. **Screenshot:** [ssms/live/04-help-and-refusal.png](../../.playwright-mcp/dec29/ssms/live/04-help-and-refusal.png)

<a id="ss-8"></a>
#### SS-8 (Low) Test connection calls the service 'custom' instead of its name

- **Now:** Fixed. Test connection names the service, such as Groq, or the agent when the service is not a known one, both when it answers and when it refuses the key, the model or further requests.
- **Where:** Add AI agent &gt; Test connection.
- **Steps:** (1) Test an agent of the Custom provider with a right and a wrong key.
- **Expected:** "Groq answered in 193 ms", or the agent's name.
- **What happens:** "Connection succeeded — 'custom' answered in 193 ms using model 'mock-model'." and "The API key was rejected by 'custom' (HTTP 401)."
- **Cause:** The message is built from the internal provider id.
- **Suggested fix:** Use the template or agent name in the message.
- **New in this PR:** the text is older; it is now met with every template that is saved as Custom. **Checked:** live in SSMS 22. **Screenshot:** [ssms/live/05-test-401.png](../../.playwright-mcp/dec29/ssms/live/05-test-401.png)

<a id="ss-9"></a>
#### SS-9 (Low) In the dark theme the input boxes of the AI agent window have no visible edge

- **Now:** Fixed. Input boxes and lists have a clear edge in the dark theme, in this window and on the other pages of Options.
- **Where:** Add AI agent, dark theme.
- **Steps:** (1) Choose the dark theme and open Add AI agent.
- **Expected:** Boxes have an edge that can be seen, as in the light theme.
- **What happens:** The boxes differ from the background only by a slightly different fill.
- **Cause:** The box border uses a colour close to the fill in PageTheme.Dark.
- **Suggested fix:** Use the stronger border colour that the web edition got in its last round.
- **New in this PR:** no. **Checked:** the real dialog, drawn off-screen in the three themes. **Screenshot:** [ssms/dark-2-add-groq.png](../../.playwright-mcp/dec29/ssms/dark-2-add-groq.png)

<a id="va"></a>
### VA: Look, words and accessibility across screens

<a id="va-1"></a>
#### VA-1 (Medium) With a Windows contrast theme and Light or Dark chosen in AKML SQL, nothing shows which row, cell or tab is selected

- **Now:** Fixed. While a Windows contrast theme is on, the page uses its high-contrast theme, where the selected row, cell or tab can be seen. Your own choice comes back when the contrast theme is off; Settings and the command palette say so.
- **Where:** /editor results grid and tabs, /saved-queries, /history, /styles, Connect dialog (forced colours active, theme Light or Dark)
- **Steps:** (1) Turn on a Windows contrast theme (Playwright forcedColors: active). (2) In AKML SQL choose the theme Light (or Dark). With Team mode on this choice follows the account to every computer. (3) Select a result cell, a saved query, a history entry, a format style or a connection.
- **Expected:** The selection is visible, as it is when the AKML theme is System.
- **What happens:** The selected cells, query, folder, style, connection and history entry look like all others, because the browser removes their fill. Only the one active cell keeps a thin frame. Results, Messages and Problems are all underlined, so the open tab cannot be told either. With System the high-contrast theme is used and all is well (TH1 is fixed there).
- **Measured:** No fill, border or outline difference between selected and unselected rows in 5 screens.
- **Cause:** src/AkmlSql.Web/wwwroot/js/akml-theme.js:19 and akml-theme-boot.js:15 (only prefers-contrast is read, and only for System); src/AkmlSql.Web/wwwroot/css/components/shell.css:595-601 (the comment there leaves Light and Dark to the browser on purpose, for their text colours; the lost selection fill is not considered)
- **Suggested fix:** When (forced-colors: active) matches, use the high-contrast theme whatever is stored; or add one forced-colors rule that gives selected rows, cells and tabs the Highlight / HighlightText pair.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/grid-fc-light-Light.png](../../.playwright-mcp/dec29/visual/grid-fc-light-Light.png)

<a id="va-2"></a>
#### VA-2 (Low) The first letters of an Arabic query name are cut off, not the last

- **Now:** Fixed. A long Arabic name keeps its beginning and is cut at its end. This holds for the names of queries, folders, people, roles, connections, format styles, snippets, AI agents and query tabs.
- **Where:** /saved-queries &gt; query list (light, 1440x900)
- **Steps:** (1) Save a query called 'تقرير المبيعات الشهري (2026) - Monthly sales'. (2) Look at the row in the list.
- **Expected:** The start of the name stays readable and the end is cut.
- **What happens:** The row is laid out left to right, so the ellipsis falls on the beginning of the Arabic text: the first letters are missing.
- **Measured:** Name 270 px in a 174 px cell, direction ltr.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:432 (span .akml-library-row-name without dir) with src/AkmlSql.Web/wwwroot/css/components/library.css:119; the same pattern in Shared/Library/LibraryOpenPicker.razor:32 and Shared/AccountMenu.razor:25.
- **Suggested fix:** Add dir="auto" to the elements that show names typed by people.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/saved-delete-confirm-light.png](../../.playwright-mcp/dec29/visual/saved-delete-confirm-light.png)

<a id="va-3"></a>
#### VA-3 (Low) Saved queries, Versions and Settings &gt; Account write dates month first, all other pages write them year first

- **Now:** Fixed. Saved queries, Versions and Settings &gt; Account write dates like the other pages: year first with a 24-hour clock, such as 2026-12-29 19:56, in your own time zone. Administration, and a review of another person, use UTC and say so.
- **Where:** /saved-queries, Versions dialog, /settings/account (all themes)
- **Steps:** (1) Compare the date in a saved query's row with the same day in History or Administration.
- **Expected:** One date format everywhere.
- **What happens:** Saved queries: '12/29/2026 19:56'. History: '2026-12-29 19:53'. Administration: '2026-12-29 18:36' with '(UTC)'. On 3 December the first form reads '12/03/2026', which most readers outside the US take for 12 March.
- **Measured:** 5 places use the month-first form.
- **Cause:** src/AkmlSql.Web/Pages/SavedQueries.razor:532 and :539, Shared/Library/LibraryVersionsDialog.razor:56, Shared/Settings/AccountSection.razor:46-47 (ToString("g"); the app runs with InvariantGlobalization, AkmlSql.Web.csproj:13, so 'g' is always MM/dd/yyyy); older: Shared/Settings/PairedBrowsersList.razor:39.
- **Suggested fix:** Format with "yyyy-MM-dd HH:mm" through one shared helper, as History does.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/history-selected-high-contrast.png](../../.playwright-mcp/dec29/visual/history-selected-high-contrast.png)

<a id="va-4"></a>
#### VA-4 (Low) Sibling pages use different words and looks for the same thing

- **Now:** Fixed. Sibling pages now use the same words and marks. A button that opens a dialog ends in "…", every tab title ends in the product name, what ships with AKML is "Built-in", the server's Windows account has one name, and New, Import and Refresh have their icons on every page.
- **Where:** Administration, Saved queries, Snippets, Format styles, browser tab titles (all themes)
- **Steps:** (1) Go through the Administration pages, Saved queries, Snippets and Format styles one after the other.
- **Expected:** One wording and one look per element.
- **What happens:** 1. Row buttons: 'Edit… / Delete…' on Users, 'Edit / Delete…' on Roles, 'Edit / Delete' on Connections, although all of them open a dialog. 2. Tab titles: 'AKML SQL — Sign in' and 'AKML SQL — Change password', but 'Saved queries — AKML SQL' and 'SQLQuery1 - AKML SQL'. 3. The menu says 'History', the page 'SQL History'. 4. The same sign-in is 'This server's Windows account' on Connections and 'With the AKML server's Windows account' in the Connect dialog. 5. 'Built in' on Roles, 'built-in' on Snippets and Format styles. 6. In Snippets the headings Mine, Team and Built-in touch the panel's edge (x 120, rows 132), and an empty group shows only its heading; New, Import and Refresh have no icons, unlike Saved queries. (The sign-in title is written that way in contracts/web-ui.md section 1; the change-password title is not.)
- **Measured:** 6 differences, seen side by side.
- **Cause:** src/AkmlSql.Web/Pages/Admin/AdminUsers.razor:79, AdminRoles.razor, AdminConnections.razor; Pages/SignIn.razor and ChangePassword.razor &lt;PageTitle&gt;; Pages/Snippets.razor:64-65.
- **Suggested fix:** Take one form for each: 'Edit…' and 'Delete…', '&lt;page&gt; — AKML SQL', 'built-in', 'the AKML server's Windows account'; pad the snippet group headings like the rows and leave out empty groups.
- **New in this PR:** yes. **Checked:** seen live by two testers or more. **Screenshot:** [visual/snippets-list-focus-light.png](../../.playwright-mcp/dec29/visual/snippets-list-focus-light.png)

<a id="va-5"></a>
#### VA-5 (Low) In high contrast the buttons of a table row lose their outline when the mouse is on the row

- **Now:** Fixed. The buttons of the row keep their outline. The one under the mouse is inverted, so you can tell it from its neighbours.
- **Where:** /admin/users and /admin/connections &gt; Who can use it (high contrast)
- **Steps:** (1) Theme: High contrast. (2) Move the mouse over a row of Users.
- **Expected:** The buttons keep a visible edge.
- **What happens:** The row turns black and its six buttons become loose white words ('Edit… Disable Reset password… Require password change Sign out everywhere Delete…') without edges between them, just when the user aims at one.
- **Measured:** Button border #000000 on #000000 = 1:1.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/shell.css:541-549 (fill and text are inverted on a hovered row, the border is not; the rules are older than this PR, whose new tables with row buttons make the fault visible)
- **Suggested fix:** Add border-color: var(--akml-text-onaccent) to those rules.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/hc-users-hover.png](../../.playwright-mcp/dec29/visual/hc-users-hover.png)

<a id="va-6"></a>
#### VA-6 (Low) In high contrast the delete mark of the selected result row cannot be seen

- **Now:** Fixed. The x of the selected row can be read: it has the opposite colour of its row header. Under the mouse the two colours change places.
- **Where:** Editor &gt; results grid &gt; row header, high contrast, 1440x900.
- **Steps:** (1) Theme: High contrast. (2) Run a SELECT on a table with a key. (3) Click a cell and keep the mouse on that row.
- **Expected:** A readable x that deletes the row.
- **What happens:** The row header shows a plain light circle: the x is white on almost white.
- **Measured:** icon rgb(255,255,255) on rgb(240,240,240), contrast about 1.14:1.
- **Cause:** src/AkmlSql.Web/wwwroot/css/components/results-grid.css:426 turns every child of a selected cell white; .akml-rowmarker-btn (:244) keeps its light background.
- **Suggested fix:** In high contrast make the button background transparent inside a selected cell.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [classic-ai/hc-rowheader.png](../../.playwright-mcp/dec29/classic-ai/hc-rowheader.png)

<a id="va-7"></a>
#### VA-7 (Low) While a query runs, the Problems list fades below readable contrast although it is not out of date

- **Now:** Fixed. While a query runs, Problems and Messages keep their full colours. Only the rows of the last run are drawn in a quieter grey, which can still be read.
- **Where:** /editor &gt; Problems during a run (all themes)
- **Steps:** (1) Write a query with a finding and open Problems. (2) Run a query that takes some seconds.
- **Expected:** Problems stays readable; only old results are dimmed.
- **What happens:** The whole panel is drawn at 55% opacity, the findings included.
- **Measured:** Light 2.59:1, dark 2.75:1, high contrast 2.2:1 (4.5:1 needed); axe color-contrast serious.
- **Cause:** src/AkmlSql.Web/Shared/ResultsPaneComponent.razor:55 with src/AkmlSql.Web/wwwroot/css/components/results-grid.css:370 (.akml-results-stale { opacity: 0.55; })
- **Suggested fix:** Apply the stale class only to the Results tab.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/ed-running-light.png](../../.playwright-mcp/dec29/visual/ed-running-light.png)

<a id="va-8"></a>
#### VA-8 (Low) In dark, the History search box and the AI template buttons have almost no visible edge

- **Now:** Fixed. The search box and the template buttons have the same clear edge as the other fields, in dark and in light.
- **Where:** /history search box, /settings/ai-assistance templates (dark)
- **Steps:** (1) Theme: Dark. (2) Open History and compare the search box with the filter lists next to it.
- **Expected:** The same control border as every other field (3:1).
- **What happens:** The search box can hardly be seen beside the lists, and the templates read as plain words instead of buttons. The earlier fix (IT9, TH5) reached the lists but not these two.
- **Measured:** Search box and templates 1.28:1 (#303a4b on #1e293b); the lists next to it 3.43:1. Light: search box 2.56:1.
- **Cause:** src/AkmlSql.Web/Pages/History.razor:319 and src/AkmlSql.Web/wwwroot/css/components/settings.css:264 (both --akml-border-default)
- **Suggested fix:** Use --akml-border-control in both rules.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/review-history-dark.png](../../.playwright-mcp/dec29/visual/review-history-dark.png)

<a id="va-9"></a>
#### VA-9 (Low) The command palette fails the accessibility check in every theme

- **Now:** Fixed. The arrow keys at the bottom have words for a screen reader, and the shortcuts and key names have enough contrast to be read.
- **Where:** Command palette (Ctrl+P) &gt; footer (all themes)
- **Steps:** (1) Open the command palette. (2) Run axe.
- **Expected:** No violation, as on the other screens.
- **What happens:** The arrow keys in the footer are &lt;kbd aria-label="Up"&gt; and "Down"; aria-label is not allowed on kbd, so a screen reader may skip them.
- **Measured:** axe aria-prohibited-attr, serious, 2 nodes.
- **Cause:** src/AkmlSql.Web/Shared/CommandPalette.razor:101.
- **Suggested fix:** Remove the aria-label and add visually hidden text 'Up' and 'Down'.
- **New in this PR:** no, it was there before. **Checked:** seen live by two testers or more. **Screenshot:** [visual/ed-palette-dark.png](../../.playwright-mcp/dec29/visual/ed-palette-dark.png)

<a id="va-10"></a>
#### VA-10 (Low) The public guide names two labels that are nowhere in the product

- **Now:** Fixed. The guide uses the words the product shows: the labels of the role editor, with the technical name beside them in the table, and "The AKML server's Windows account".
- **What happens:** doc/topics/team-mode.md names "Windows account of the AKML engine" and "Review activity" in bold. The product shows neither, so a reader looks for something that is not there.
- **Cause:** doc/topics/team-mode.md:81.
- **Suggested fix:** Use the UI's words in the three topics, and add the role editor's label beside each id in the permission table.
- **New in this PR:** yes. **Checked:** from the code only; the guide and the product texts were compared.

<a id="as-designed"></a>
### Works as designed

The testers also reported these four. They happen as described, but the design documents of this PR ask for that behaviour, so they are not counted above.

| Report | What to do | Why |
| --- | --- | --- |
| Changing one setting in a second browser puts back older values of other settings | Needed your decision; decided on 30 December and changed | The design says that the whole settings document is saved and the last writer wins (ipc-team.md; web-ui.md section 12). In the test, browser A set the row limit to 777. Browser B, opened earlier, only changed word wrap, and the account was back at 1000 without a message. Saving only the changed setting would avoid it. |
| In the import question, "Not now" and Escape mean "never" | Wording only | web-ui.md section 12 says that the question is asked once per browser, whatever is chosen. "Not now" promises something else. "Don't import" would be true. |
| After publishing a style, its publisher sees an empty Team group and both "Publish to team" and "Remove from team" | Small wish | web-ui.md section 13 describes this: a private style of the same name comes first in the list. A "Published" mark on the row would explain it. |
| Twelve spaces, or the letter "a" twelve times, are accepted as a password | No change needed | The design asks for length and a list of common passwords only, following NIST SP 800-63B. |

<a id="earlier"></a>

## 5. Issues from the earlier rounds

147 earlier issues were tried again on this build: **118 are fixed, 24 are partly fixed, 2 are still there and 3 could not be checked.** The ids are those of `ui-test-report-2026-12-03.md` and of the three live QA cycles.

| Earlier issue | On 29 December | What was left | Now |
| --- | --- | --- | --- |
| O3 | still there | The SELECT INTO refusal for a read-only role still names only the data-change permission. | fixed: every missing permission is named |
| O4 | still there | When Team mode is turned off, a member's tab reloads into an empty workspace without a word: [SI-22](#si-22). | fixed: [SI-22](#si-22) |
| EG12 | partly fixed | The status bar still does not say that rows were capped, and the timeout sentence is unchanged. Both were known to be open. | fixed: the status bar says that more rows exist, and the sentence about the time limit says what to do |
| EG14 | partly fixed | Escape on the database menu still leaves the keyboard on no control. | fixed: the keyboard is back on the database box |
| IT9 | partly fixed | The search box in History still has almost no edge in dark (1.28:1): [VA-8](#va-8). | fixed: [VA-8](#va-8) |
| PS9 | partly fixed | Queries is fixed. The ghost-text boxes were only read in the code. | fixed: a number above the maximum is refused too |
| PS11 | partly fixed | In single-user mode, the same query name can still be saved twice without a warning. | fixed: the same warning as in Team mode |
| PS13 | partly fixed | The text about a reload is wrong: [CN-19](#cn-19). | fixed: [CN-19](#cn-19) |
| PS14 | partly fixed | A repeated shortcode is worse than first reported: [SN-1](#sn-1). | fixed: [SN-1](#sn-1) |
| PS15 | partly fixed | The search box edge: [VA-8](#va-8). | fixed: [VA-8](#va-8) |
| R17 | partly fixed | The workspace now stays, but pending edits can no longer be saved ([GR-7](#gr-7)) and Edit user is emptied ([AD-4](#ad-4)). | fixed: [GR-7](#gr-7), [AD-4](#ad-4) |
| R46 | partly fixed | With more than 600 ms of network delay each way, the empty workspace still shows for 0.3 to 1.2 seconds before the sign-in page. | fixed: [SI-16](#si-16) |
| TA4 | partly fixed | There is a search box, but no sorting, paging or count: 318 users make a table 26,403 px high. | fixed: a count, sorting, and pages of 50 |
| TA5 | partly fixed | Require password change still acts on one click, with a wrong text: [AD-2](#ad-2). | fixed: [AD-2](#ad-2) |
| TA7 | partly fixed | Support tool events and the details are still raw: [AD-5](#ad-5). | fixed: [AD-5](#ad-5) |
| TA11 | partly fixed | Several different refusals still share one sentence. | fixed: each refusal of a backup folder has its own sentence |
| TA12 | partly fixed | Copy still creates the role before Cancel, and a double click can make two: [AD-33](#ad-33). | fixed: [AD-33](#ad-33) |
| TA15 | partly fixed | The cursor does not go to the wrong field: [AD-34](#ad-34). | fixed: [AD-34](#ad-34) |
| TH5 | partly fixed | The History search box and the AI template buttons: [VA-8](#va-8). | fixed: [VA-8](#va-8) |
| TM4 | partly fixed | Choosing a command with Enter still goes wrong: [LQ-4](#lq-4). | fixed: [LQ-4](#lq-4) |
| TM7 | partly fixed | A wrong current password ([SI-5](#si-5)) and the Turn on Team mode form ([SI-9](#si-9)) still lose the cursor. | fixed: [SI-5](#si-5), [SI-9](#si-9) |
| TM10 | partly fixed | The History search box: [VA-8](#va-8). | fixed: [VA-8](#va-8) |
| TM14 | partly fixed | The toolbar keeps the old database name, and F5 after a reload never opens the dialog: [CN-6](#cn-6). | fixed: [CN-6](#cn-6) |
| TV4 | partly fixed | The History search box and the AI template buttons: [VA-8](#va-8). | fixed: [VA-8](#va-8) |
| TV14 | partly fixed | The change-password page and the Turn on Team mode form: [SI-20](#si-20). | fixed: [SI-20](#si-20) |
| TV15 | partly fixed | Button words still differ between pages ([VA-4](#va-4)), and built-in roles still show pale ticks ([AD-56](#ad-56)). | fixed: [VA-4](#va-4), [AD-56](#ad-56) |
| EG8 | not checked | The notice does not appear with this engine, and the SQL Server password form was not opened. | checked live at three window sizes: right, nothing changed |
| QA-05 | not checked | Logins with rights on single tables need new SQL logins, which were not allowed. | still not checked: it needs new SQL Server logins |
| R44 | not checked | It needs two engines. | fixed: Connect opens an engine this browser is signed in to with that sign-in |

Fixed and holding (118): C1, C2, C3, D2, EG1, EG2, EG3, EG4, EG5, EG6, EG7, EG9, EG10, EG11, EG13, EG15, H1, H2, H3, IT1, IT2, IT3, IT4, IT5, IT6, IT7, IT8, IT10, IT13, IT14, IT15, M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, PS1, PS2, PS3, PS4, PS5, PS6, PS7, PS10, PS12, QA-01, QA-03, R08, R14, R16, R19, R20, R21, R23, R25, R26, R31, R34, R37, R41, R42, R43, R45, R47, R48, R49, R50, R51, R52, R53, TA1, TA2, TA3, TA6, TA8, TA9, TA10, TA13, TA14, TH1, TH2, TH3, TH4, TH6, TH7, TH9, TH10, TH11, TH12, TH13, TH14, TM1, TM2, TM3, TM5, TM6, TM8, TM9, TM11, TM12, TV1, TV2, TV3, TV5, TV6, TV7, TV8, TV9, TV10, TV11, TV12, TV13.

## 6. What works well

- **First sign-in:** the temporary password is shown once, the password change is clear, and a locked account gets a clear message.
- **Permissions:** no write got past a read-only role in any test. A script with one refused statement is refused as a whole, with the right line.
- **Two people editing the same row:** the second one is told, and nothing is overwritten.
- **Administration tasks are short:** adding a colleague takes 5 clicks plus typing, and resetting a password takes 3.
- **Restarts:** the page comes back about 2 seconds after the engine does, and typed SQL is kept.
- **Large and unusual data:** 318 users, 300 saved queries, 100-character names, Arabic, emoji and script-like names are handled safely.
- **Accessibility:** nearly every screen passes the automatic check (axe) in light, dark and high contrast.
- **SSMS 22:** all 19 templates fill the form, keys are stored encrypted, a stored key is dropped when the server changes, and a failed test connection says why.

## 7. How it was tested

- **Browser:** eight testers used the product as different people (administrator, developer, analyst, auditor, helpdesk). Each had a private copy of the installed files, and they reported 194 findings. Four others then repeated all 194 from the start in new copies: 169 happened again, 21 were the same as another report, and 4 work as designed. The second look also lowered 7 severities.
- **Code review:** eight reviewers read the PR and reported 69 findings; a second reviewer tried to refute each one. The findings no browser tester had met were then tried live.
- **SSMS 22:** one live run of Options > AI assistance, plus the same windows drawn off-screen in three themes and at their largest size.
- **The PR's own tests:** core, web and engine: 8,599 passed, none failed, 147 skipped. One backup test (`An_unreadable_account_directory_fails_the_backup…`) fails when it is started from an administrator Git Bash window, because that shell switches on the Windows backup privilege. It passes from PowerShell.

- **Afterwards:** SQL Server had recorded no write to any Northwind table since it started that day, no test table or login was left, and the installed Team data and SSMS settings had the same checksums as before.

**Slips during testing.** Three things went beyond the rules set for this test. None changed your data.

- One tester sent `UPDATE dbo.akml_uitest_ops_none … WHERE 1 = 0` to the copy's Northwind connection, to see it refused. The engine refused it before it reached SQL Server, and that table does not exist.
- Two test connections used logins that do not exist, so the SQL Server log may show failed sign-ins for `akml_uitest_xconn_nologin` and `akml_uitest_xconn_nologin2`.
- Tests of the backup folder made the copy contact a share on this same computer that does not exist.

## 8. Not covered

- **PostgreSQL:** no server was running, so PostgreSQL screens were not tested and [GR-12](#gr-12) comes from the code only.
- **A second computer:** network use was imitated on this machine. Real HTTPS, certificates and pairing over a network were not tried.
- **SQL Server logins with a password:** creating logins was not allowed, so remembering a working password was not tested, and [CN-12](#cn-12) comes from the code only.
- **The installed service:** the copy ran as your Windows user, not as the Windows service. Setup, upgrade and the 02:00 backup were not tried.
- **Real AI services:** a local stand-in answered instead, so no key or question left this machine.
- **People:** no real screen reader, no touch screen and no ten-user session.
- **SSMS:** only the AI agents screens, which are what this PR changes there. High contrast was drawn off-screen, not seen live.

<a id="also-fixed"></a>

## 9. Also found and fixed on the way

Testers who repeated the issues, and reviewers who read the fixes, found 120 more problems. All are fixed. Comments in the code use these numbers.

| No. | What was wrong | Belongs to |
| --- | --- | --- |
| WD-1 | A second click on a busy button went through to what lies behind it and moved the keyboard focus. One shared rule now replaces nine. | [LQ-34](#lq-34), [AD-26](#ad-26) |
| WD-2 | At the first sign-in an imported snippet got another shortcode although the other snippet was for the other kind of database. | [SN-2](#sn-2) |
| WD-3 | Secondary text on a hovered table row was too faint in the dark theme, and some hovered rows were black on black in high contrast. | [AI-2](#ai-2), [LQ-17](#lq-17) |
| WD-4 | After a style or snippet was published, nothing in the list said so. It now has the mark "Published". | [SN-6](#sn-6) |
| HG-1 | History shows the runs of one query as one row but acted on the newest run only: "2 versions" opened an empty list, Delete brought the row back with one run less, and a star on an earlier run could not be removed. |  |
| LE-1 | Saving who can use a shared connection took 39 to 80 seconds with 500 accounts and then looked failed. It now takes less than a second. | [AD-8](#ad-8) |
| LE-2 | A dialog that went away with a lost permission came back with old values when the permission was given again. | [AD-51](#ad-51) |
| LE-3 | In Saved queries, "Who has access" of a folder that somebody else had deleted stayed open and could do nothing. |  |
| LE-4 | In a narrow window, tables shown as cards let the whole window scroll and took the menu out of view. |  |
| LE-5 | Arabic names of AI agents stood in the wrong direction in three sentences of the chat. | [VA-2](#va-2) |
| LE-6 | While the page asked for a new password, the keyboard could stay in a dialog under the cover, and an outage during the password change of a first sign-in cleared what was typed. |  |
| LE-7 | When the support tool changed Team mode at the moment an administrator did, open connections, sessions and pairings stayed as they were. |  |
| LE-8 | A test of the AI agent form failed now and then. The test was wrong, not the page. |  |
| CA-1 | Ghost text went on sending SQL to a cloud service after "Fully local" was chosen in another window. | [AI-8](#ai-8) |
| CA-2 | A Settings page open in an older window could undo "Fully local" and other settings chosen in a newer one. | [AI-8](#ai-8) |
| CA-3 | Chat offered an agent that cannot work in the browser and refused it only after Send. | [AI-11](#ai-11) |
| CA-4 | With the browser storage full, choosing a style, asking in Chat, deleting an agent and "Restore defaults" brought the red error bar. | [CN-11](#cn-11) |
| CA-5 | The log in Settings &gt; Diagnostics showed UTC without saying so, and one sentence of the AI guide about exported keys was wrong. | [VA-3](#va-3), [AI-16](#ai-16) |
| CA-6 | A word typed into the settings search took away an open form with unsaved text. |  |
| CB-1 | Every failed connection request began with "Could not reach the engine", also when the engine had answered. | [CN-16](#cn-16) |
| CB-2 | A reviewer of somebody's empty history was told to run a query, and had no button to go back. | [AD-48](#ad-48) |
| CB-3 | The status bar named the server instead of the shared connection until the editor was opened. |  |
| CB-4 | Counts such as "1 queries" and "1 rows", and the search words of Saved queries were lost on leaving the page. | [LQ-24](#lq-24), [LQ-31](#lq-31) |
| CB-5 | With one snippet open in two windows the last save won without a word, and a newly published snippet was offered only at the second try. | [SN-1](#sn-1) |
| CB-6 | Code that nothing used any more was removed from the command palette and from the status of a run. |  |
| CC-1 | An Administration list kept saying "Can't reach the AKML server." after the connection was back. | [AD-50](#ad-50) |
| CC-2 | A change whose answer was lost was reported as not sent, for example a password reset that had happened. | [AD-3](#ad-3) |
| CC-3 | The support tool gave one answer for a wrong passphrase and for a damaged backup. | [AD-23](#ad-23) |
| CC-4 | In Activity, buttons looked usable while a press was ignored, and entries that had arrived stayed hidden until the names of the users came. | [AD-39](#ad-39) |
| CC-5 | The Audit log did not say that the list of users could not be read. | [AD-50](#ad-50) |
| CC-6 | The question before somebody takes permissions away from themselves did not know what a colleague had changed meanwhile. | [AD-30](#ad-30) |
| CC-7 | Leaving Users dropped temporary passwords that nobody had copied, without a question. | [AD-28](#ad-28) |
| CC-8 | In SSMS, input boxes of several windows still had the faint edge in the dark theme. | [SS-9](#ss-9) |
| CC-9 | Counts such as "1 users" in Administration. |  |
| CD-1 | After "Try now" on the sign-in page, what was typed next was lost. | [SI-14](#si-14) |
| CD-2 | A second tab went on asking for a sign-in after the person had signed in in the first one. | [SI-12](#si-12) |
| CD-3 | After a click on the edge of the account menu, Escape and the arrow keys did nothing. | [SI-17](#si-17) |
| CD-4 | What an open page read after an administrator's change counted as use of the session. | [SI-21](#si-21) |
| CD-5 | There was no link that skips the menus. | [AD-54](#ad-54) |
| CD-6 | The message after a password change spoke of other sessions although there were none. | [SI-7](#si-7) |
| CX-1 | Surround selection changed the selected SQL: `$10` became an empty place, and `$1.50` became `.50` and still ran. |  |
| CX-2 | The Surround dialog could not be used by keyboard, and what was typed replaced the selected SQL behind it. |  |
| CX-3 | Two windows shared the text of one query tab, and the work of one was lost at its next reload. The second text now goes on as a tab of its own, and a message says so. |  |
| CX-4 | When only the password was missing after a reload, the cursor was in Display name, so the password was typed there in clear text. |  |
| CX-5 | Without the engine, suggestions after FROM began with columns, and Tab wrote `dbo.CustomerID`. |  |
| CX-6 | Choosing a suggestion after an opened bracket put the schema inside the brackets, for example `[dbo.Customers]`, or left the bracket open. The first also happened in SSMS. The web editor also offered keywords there, so Tab could write `[ORDER BY `. Inside brackets it now offers only names and data types. |  |
| HS-1 | With a filter, a row of History showed one version while the page and SSMS marked another, and Open, Copy and Re-execute could take the text of the other one. |  |
| HS-2 | One query tab that had run on SQL Server and on PostgreSQL was one row in the list and two for its versions, star and Delete: Delete also took the runs of the other server. A row is now the same runs everywhere. |  |
| HS-3 | The question before Delete in History counted only the runs that match the filter, but Delete takes all of them. |  |
| HS-4 | The star, the dot and the kind of server were hard to see in the chosen row of History. |  |
| HS-5 | Remove older in History removed every run from before the chosen one, also earlier versions of the chosen query itself and of newer ones, and the question did not say so. It now removes only queries that last ran before the chosen one, and the question names their number. |  |
| HS-6 | Export in the web History wrote nothing when one of the listed entries had been deleted meanwhile, and did not say why. A refresh lost the chosen query when it had run again. Both go on now and say which entries are gone. |  |
| HS-7 | In SSMS, a run that was recorded while the next page of History was being read could leave 100 rows out of the middle of the list. Only the newest answer is used now. |  |
| HS-8 | Leaving the web History while it exported gave no file and no word. The file is saved now also then. A very large export no longer holds the page: 300 entries of 200 KB took 43 seconds and take 9. |  |
| HS-9 | A run that was recorded while the question before Delete was open went too, although the question had named a smaller number. The question comes again now, with the new number. |  |
| HS-10 | A refresh of History lost the chosen query when it was the last one on the list and a new query had come. It stays now, in the browser and in SSMS. |  |
| LN-1 | Outside Administration, a save or delete whose answer was lost was reported as failed, and a second Save made a second query, snippet or connection. The page now reads the list again and says what happened. |  |
| LN-2 | When the line to the AKML server was dead but not closed, dialogs closed as if the save had worked, pages loaded for ever and the status bar said Live. |  |
| LN-3 | Connect in the status bar showed nothing until the server had answered. On a slow line the dialog opened seconds later, over what the person was doing by then. |  |
| FS-1 | With a full browser storage, signing out, signing in and turning on Team mode stopped halfway, and data that was to be removed stayed in the browser. Each step runs on its own now. The sign-in page names data that could not be removed and offers Try again; while another window still holds it, its owner cannot sign in there, and the page says why. |  |
| FS-2 | A password change whose answer was lost said that the AKML server cannot be reached, and the second try said that the current password is not correct. The page now says that the password may be changed already, looks again, and opens the workspace when it was. |  |
| FS-3 | A dialog that opened while the server was out of reach did not get the keyboard back: what was typed changed the query behind it. | [CN-8](#cn-8) |
| FS-4 | Cancel gave no sign that it had been pressed. |  |
| FS-5 | A reason of the server without a full stop ran into the next sentence. | [GR-6](#gr-6) |
| FS-6 | An edit of a `sql_variant` cell stored a number or a date as text, without a word. The cell keeps its type now, and letters that this type cannot store are refused. |  |
| ER-1 | A refused SELECT INTO named one of the two permissions it needs, so an administrator who granted it saw the next refusal. |  |
| ER-2 | The status bar said “1,000 rows” when more exist, and the sentence about the time limit of a script was hard to read. |  |
| ER-3 | The database list and the View menu opened by keyboard stood in the corner of the window, and a run started from the list left the keyboard on no control. |  |
| ER-4 | Rename and Move to gave no warning when the folder already has a query with that name. Only the save dialog did. |  |
| ER-5 | The Users page had no count, no sorting and no pages: 500 users made one table that opened in 2 to 4 seconds and was drawn again at every key in the search box. |  |
| ER-6 | Every refused backup folder gave the same sentence, whatever was wrong with it. Each reason has its own sentence now, also when a later backup fails because of the folder. |  |
| ER-7 | A number above the maximum of a setting was saved as the maximum without a word (999999 became 5000). A script that Parse could not check counted as a syntax error. Going back to an engine this browser is signed in to asked for the password again. All three are right now. |  |
| ER-8 | A result that was cut because it is too large said that it was cut at the row limit, and the advice to raise the limit did not help. It says now that the result, or the results of the run together, are too large, and what helps. |  |
| ER-9 | Connecting to another engine where the kept sign-in had ended left the browser on that engine's sign-in page, also after a reload. The page now asks that engine first and stays with its own. |  |
| ER-10 | The rows and timeout boxes of the editor toolbar changed a number over the maximum without a word, and the focus was lost after a refused number. They say it now, and keep the focus. |  |
| XC-1 | After a run with another number of result sets, changes in a grid that were not applied went away without a question. |  |
| XC-2 | The focus was lost when Execute, Parse or Cancel was pressed by keyboard, and a held Enter ran the query again and again. |  |
| XC-3 | nvarchar and nchar columns were shown with twice their length. |  |
| XC-4 | In History the same export could not be chosen twice in a row, and Delete by keyboard lost the place in the list. |  |
| XC-5 | The question about grid changes did not say which query tab has them. | [SI-1](#si-1) |
| XC-6 | Three texts named three different accounts for Windows authentication. |  |
| XC-7 | The last folder of a path was cut although there was room. | [LQ-25](#lq-25) |
| RT-1 | On a busy computer, what was typed in the first moment after the editor appeared was wiped when the page had read its stored query tabs. It is kept now: as the text of the first tab when that tab is empty, and in front of its text, where the caret is, when it is not. |  |
| RT-2 | After Apply had asked for a connection and the tab got another one, the grid said nothing. It now says that nothing was saved, because the connection these rows were read on has ended. |  |
| RT-3 | A new snippet that was started while the list was still loading was closed when the list arrived. |  |
| RT-4 | Screen readers did not hear "Connecting to the AKML server…" on the first page, and "Loading snippets…" was an entry of the list. |  |
| RT-5 | Without Team mode, a Connect or Pair pressed in the first two seconds was lost: the page showed "Connecting to the AKML server…" again and came back new. |  |
| RT-6 | When the server went back to an older version of AKML SQL, the page only advised a reload without the cache, which could never help. It now also says what to do then. | [CN-20](#cn-20) |
| RT-7 | A new query tab said that it had lost a shared connection, which only the tab before it had used. | [CN-3](#cn-3) |
| RT-8 | The help under Execute said "A query is running" long after the first run of a query tab. The help of a button now closes when its text is out of date. |  |
| RT-9 | F5 pressed while a cell was still open ran the query again, and the typed value was gone without a question. The value counts as a change now, and the page asks. | [GR-2](#gr-2) |
| RT-10 | The Versions window called an older version the current one when a colleague had saved a newer version, and would not restore it. The newest version is the current one now. |  |
| RT-11 | With only "Run data-change statements" missing, a read-only result named the other permission. It names the missing one now, and the role editor says that editing in the grid needs both. |  |
| RT-12 | A blank cell of a column that does not allow NULL still offered "set NULL". |  |
| RT-13 | After a lost connection, the line over a grid with unsaved changes said to run the query again, and that discards them. It now says to connect again and press Apply, which is enough. | [CN-5](#cn-5), [GR-7](#gr-7) |
| RT-14 | After Team mode was turned off, saving or deleting an old snippet in the browser did the same to the owner's newer snippet in the account. The account's snippets now stay as they are until Team mode is on again. | [SN-1](#sn-1) |
| RT-15 | In the toolbar's list of databases, each typed letter was looked up alone: typing a database name marked another database, and Enter switched to it. A typed name now marks that name. |  |
| RT-16 | The toolbar offered Delete for a team style that only a publisher can delete, and a refused or lost deletion replaced the page with "Something went wrong". The button is there only for a style you can delete, and a failure is one message. |  |
| RT-17 | After a backup was restored, Ctrl+S in a tab that was still open said "No changes to save (version 4)", although Saved queries held only version 3. It asks now, and says that the text in the tab may be the only copy. |  |
| RT-18 | Re-execute of a History row from the other kind of server opened the query on the server at hand. The message about it was gone after four seconds, and F5 then ran the query there. It now asks and goes to the server the query ran on, like every other row. | [GR-1](#gr-1) |
| RT-19 | The search box of History names `server:`, `db:`, `name:`, `kind:` and `starred:`, but only `kind:` did anything. All of them filter now. |  |
| RT-20 | The Server and Database boxes of History said "All servers" and "All databases" while a filter was still on and no row matched it, and could not be set back. The chosen name stays in its box now. |  |
| RT-21 | An administrator who edited an account twice in quick succession was told that someone else had changed it. |  |
| RT-22 | The import at the first Team sign-in made Khamis Style the active format style when another built-in style was active before. |  |
| RT-23 | A Connect dialog that was opened before the engine was reached went on saying "Can't reach the engine." and listed only master. It reads the databases again now. |  |
| RT-24 | Re-execute of a PostgreSQL query from before this version said that no saved connection goes to its server, also when one does. It now adds that History does not hold the port of that server. | [GR-1](#gr-1) |
| RT-25 | Letters that a varchar column cannot hold, such as Arabic text in a column with a Latin collation, were saved as question marks, and the page said "Applied 1 change." The edit is refused now, with its row and column and the reason. A column whose collation has the letters takes them. |  |
| RT-26 | Format styles said "That style could not be loaded: Bridge disconnected." when the line went while a style opened, and went on saying it when the line was back. It uses the words of the other pages now, and the message goes when the line is back. |  |
| RT-27 | F8 and Ctrl+R left the keyboard focus nowhere when it was in the panel they hide. It goes to the edge strip that stays. |  |
| RT-28 | After the import at the first Team sign-in the editor went on with 1,000 rows and 30 seconds until the page was loaded again. It takes the imported limits at once. |  |
| RT-29 | Back in the browser while a grid cell was still open left the editor without a question, and the typed value was lost. The value is taken first now, and the question about pending edits comes. |  |
| RT-30 | Connect to another engine in Settings moved the page to that engine before the browser asked about unsaved work. After "Stay" the list named the wrong engine as connected, and the next start went there. The page asks first now. |  |
| RT-31 | A style that was chosen while the deletion of another one was on its way was replaced by Khamis Style. It stays now. |  |
| RT-32 | After saving the first AI agent, the page showed it for a moment as not active, with a "Set as active" button that could be pressed. It shows only the final state now. |  |
| RT-33 | In SSMS, a dot could change what was typed: `WHERE o.` became `WHERE OrderID.`, `FROM [dbo].` became `FROM [dbo]dbo.`, and `FROM sys.` became `FROM dbo.sysdiagrams.`. A dot now completes only the name of a variable, and the option "Commit with Dot" says so. |  |
| RT-34 | In SSMS, the list after a dot could be the one for the word before the dot, and a quick Tab could write `dbo.dbo.Categories`. An answer of the engine is now used only for the name it was asked for. |  |
| RT-35 | In SSMS, the list of suggestions stayed open when the name was finished, so Enter wrote one more: `SELECT o.*` became `SELECT o.*OrderID`, `[Customers]` became `[Customers]dbo.Customers`, and `> 1.1` became `> 1.OrderID`. The list now closes after a star, an operator or a closing bracket and when the cursor leaves the name. Inside a number none opens. |  |
| RT-36 | In SSMS, `FROM` taken from the list with Tab was followed by keywords, so the next letter and Tab wrote `CROSS APPLY`. After `DELETE`, `INSERT` and `ALTER` it was the other way round: `FROM`, `INTO` and `TABLE` were missing, and `DELETE f` with Tab wrote the name of a view. Both work now. |  |
| RT-37 | In SSMS, "Loading…" stayed on the screen when the engine was not running, and Esc did not close it. The box closes now by itself and with Esc. |  |
| RT-38 | In SSMS, the list stayed open when the text changed without typing, and Enter then wrote the highlighted name over it. With `FROM dbo.` and an open list, Ctrl+Z brought `Customers` back, and Enter made `dbo.Orders` of it. An arrow key inside the name had the same effect: `dbo.Orders` became `dbo.Orderss`. The list now closes when it does not belong to the text at the cursor, also after a paste. |  |

<a id="choices"></a>

## 10. Choices you can change

The fixes had to choose in these places. The safer way is in the build. Tell me the number if you want the other one.

| | What it does now | The other way |
| --- | --- | --- |
| 1 | Signing out in one tab ends the session in every tab of that browser, and asks only about unsaved work in that tab. | Ask also when another tab has grid changes that are not applied. |
| 2 | Renaming, moving or deleting a shared saved query leaves no entry in the audit log. | Write these to the audit log. |
| 3 | The key that ties grid rows to their connection is kept on disk, encrypted by Windows, so rows read before an engine restart can still be applied. | Keep the key in memory only; after a restart the rows have to be read again. |
| 4 | An AI agent of the kind Custom with an address on localhost counts as "on this computer", so "Fully local" allows it. | Count only the local providers (Ollama, LM Studio). |
| 5 | An AI answer that goes silent waits until somebody presses Stop. | End it by itself after some minutes. |
| 6 | When a session ends while somebody types, the sign-in page ignores the keyboard until a click or Tab, so SQL never lands in the password box. | Put the cursor in the password box at once. |
| 7 | A statement, Parse or grid change that was refused because a new password was due is not repeated after the change. | Repeat it by itself. |
| 8 | On SQL Server the page asks once before pending changes go to a new connection, also when no transaction was open. | Ask the server about a transaction after each run (one more query each time). |
| 9 | With read-only access, `UPDATE T … FROM #work AS t` is refused because T could be a table; the message says how to write it. | Read whether the database tells T from t, and allow it where it does not. |
| 10 | "was deleted, or you do not have access to it" is the same sentence for everybody. | Tell administrators which of the two it is. |
| 11 | The question about importing at the first sign-in has a third button, "Ask me later". | Only "Import" and "Don't import". |
| 12 | In a narrow window the editor shrinks down to 240 px. | The page scrolls, as before. |
| 13 | Ctrl+S on an unchanged tab only says that a colleague saved a newer version. | Load the newer version at once. |
| 14 | An import that gives an AI agent another address on the same server drops the part of the old address that can hold a key, and says so. | Keep that part. |
| 15 | In SSMS, an address typed by hand stays when another provider is chosen. | Empty the box. |
| 16 | In the web History, Open puts a version into a new tab with the connection of the current tab. | Connect the new tab to the server and database of the version, as SSMS does. |
| 17 | In SSMS, Re-execute on a PostgreSQL query from History says that SSMS cannot run it, and to open or copy it. | Hide Re-execute for these queries. |
| 18 | In SSMS, Export in History writes every run of the rows the list shows, with its search and filters. | Export only the newest run of each row. |
| 19 | Reset editor session closes the query tabs of every window of this browser, and its question says so. | Close only the tabs of this window. |
| 20 | While another window of the browser still holds data that is being removed, its owner cannot sign in there. The sign-in page says so. | Sign in at once, and remove the data later. |
| 21 | Remove older in History removes only queries that last ran before the chosen one. A query still in use keeps all its earlier versions. | Remove also the old versions of queries still in use. |

<a id="open"></a>

## 11. Open points

The last testers also found these. They were there before the fixes or are rare, so they are not changed in this round.

| No. | Severity | What happens | How to see it | What to do |
| --- | --- | --- | --- | --- |
| 1 | Medium | The result of an AI action, or an answer that is still running, is gone after a visit to another page. The conversation in Chat stays. | Editor, AI, Actions: press Explain, wait for the result, open History, go back to the editor. The Actions panel is empty and says nothing. | Keep the last result for the page session in a service, as Chat does (`Shared/AiPanel.razor` keeps it in the component), or at least say that a running action was stopped. |
| 2 | Medium | After a restored backup, the same version number of a saved query can stand for two texts. Somebody whose tab is from before the restore can then save over a newer text of a colleague without the usual question. The text of the colleague stays in Versions. | Save version 4 of a shared query and leave its tab open. Restore a backup that holds version 3. Let a colleague save a new version 4. Change the text in the first tab and save. | Keep the time of the version in `LibraryLink`, send it with the save (a new optional last key of `LibraryActionRequest`) and compare it as well as the number in `LibraryStore.Save`, `NothingToSaveAsync` and `TakeNewestAsync`. |
| 3 | Medium | In SSMS, Enter directly after a one-letter alias writes a keyword over it and makes no new line. | Type `SELECT * FROM dbo.Orders o`, wait until the list is there and press Enter. The result is `SELECT * FROM dbo.Orders ON`. With Esc before Enter the alias stays. | After a table name and after AS, one letter is more likely an alias than a keyword. Open the list there without a highlighted row, so that Enter ends the line and Tab or the arrow keys still choose (`CompletionController` and `AkmlCompletionPopup`). |
| 4 | Medium | In SSMS, the list after FROM or a schema holds only the first 50 tables and views, and the letters you type search only these. A table outside them may not be offered, and Tab then writes another one whose name contains the letters. Ctrl+Space on the typed word finds the right one. | In Options set "Maximum suggestions" to 5, open a new query on Northwind and type `SELECT * FROM Order`. The list offers `dbo.Orders` and not `dbo.OrderDetails`. | Until it is fixed, set "Maximum suggestions" to 200. The engine already says that the list was cut (`CompletionResponse.IsIncomplete`), but SSMS does not read it. While it is set, ask again with every letter (`CompletionController.HandleTypedChar`) and show the newest answer, unless the user has moved the selection. |
| 5 | Medium | After a database and two dots, the list adds the schema to the name, and SQL Server then looks for another server. | Type `SELECT * FROM Northwind..Ord` and press Tab. The result is `Northwind..dbo.Orders`. | An empty part between two dots means the schema dbo. `CursorContextAnalyzer` (`AkmlSql.IntelliSense/Completion`) should look at the dot before the caret first and pass `dbo` on for the empty part. The autocomplete corpus needs a case with two dots. |
| 6 | Low | After a schema or an alias, a name with a space gets no suggestions while only one letter follows the space. | With a table `Order Details`, type `SELECT * FROM dbo.[Order D`. No list comes, also not with Ctrl+Space. With one more letter it comes, and without `dbo.` it comes at once. | The cause was not looked for. Start with how the typed name is read after a dot (`CompletionEngine` and the cursor context in `AkmlSql.IntelliSense/Completion`). |
| 7 | Low | Opening another snippet while a save is on its way asks whether to discard changes that are being saved. Nothing is lost, whichever button you press. | On a slow line, change a snippet, press Save and click another snippet at once. | `IsDirty` in `Pages/Snippets.razor` compares with the last saved text. While a save runs, it should compare with the text that was sent. |
| 8 | Low | After a visit to another page the caret is at the top of the script, while the status bar still shows the old line. Insert at caret then writes above line 1 (Ctrl+Z takes it out). | Put the caret in line 10 of a long script, open History, go back to the editor and look at the status bar. | The editor is made new on every visit with the text only (`Shared/EditorComponent.razor`). Keep the caret and the scroll position with the query tab, or at least report the caret after the first show. |
| 9 | Low | A backup folder with a typing error is created on the server without a word that it is new. | Administration, Backups: type a folder on an existing drive that does not exist, and save. | Say "This folder is new and was created" in the answer of the backup settings. |
| 10 | Low | A saved query that is linked to a private connection can be put into a shared folder without a word that nobody else can use that link. The reader is told when they open it. | Save a query with its connection, then move it into a shared folder. | Ask or say it in the save and move dialogs (`Shared/Library`). |
| 11 | Low | After a failed backup the Backups page gives the same reason three times, once with a link to the page itself. | Let a backup fail (for example with a full disk) and open Administration, Backups. | `Shared/Admin/AdminPage.razor`: leave the banner about the failed backup out on the Backups page. |
| 12 | Low | A field that this version does not know disappears from the settings that the browser stores, at the first change of that section. No setting is affected today; it counts when a person goes back to an older version. The settings of an account on the server keep such fields. | Add a field to a stored record of the browser, change one value of that section and read the record again. | The stores read a record into their class and write the class back. Keep the rest with `JsonExtensionData`, as the account settings do. |
| 13 | Low | When an account has ended on another Team engine that the browser already uses, its sign-in page has no way back to the engine that serves the page. | Connect the page to a second Team engine and sign in there. Let an administrator disable that account. The browser stays on the sign-in page of that engine, also after a reload. | `Pages/SignIn.razor`: offer "Back to the engine of this page" when the active engine is another one. |
| 14 | Low | In SSMS, the box beside the list of suggestions describes the word that was typed, not the highlighted suggestion. Its Script tab is right. | Type `SELECT * FROM Order` in a query on Northwind. Beside `dbo.Orders` the box says "Keyword: ORDER". | `CompletionController.FetchQuickInfo` sends only the position of the cursor. Send the name of the highlighted object too, as a new last key of `QuickInfoRequest`. |
| 15 | Low | In SSMS, `FROM` taken from the list with Tab at the very end of a script gets no space, so the list of tables comes only after you type one. With a line below, both come by themselves. | Type `SELECT * FR` at the end of the script and press Tab. | `CompletionController.CommitItem` treats the end of the text like a space. Treat it like the end of a line. |
| 16 | Low | In SSMS, three rare places still get suggestions that do not fit: a name with `$` typed without brackets (after `CRONUS$Cust`, Enter writes the whole name behind `CRONUS$`), the part after an unknown name (`Contoso.HR.` lists the schemas of the connected database), and MERGE or TRUNCATE TABLE below `USE ... GO` (databases are listed). | Found by reading the code, not seen in SSMS. | Count `$` as part of a name after its first letter (`CompletionController.IsIdentifierChar`), list nothing after an unknown first part (`ObjectProvider`), and end the statement at GO (`CursorContextAnalyzer.DetermineClauseType`). |
