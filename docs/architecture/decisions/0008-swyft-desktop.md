# ADR 0008: Swyft Desktop, a WebView2 shell for attended machines

<!-- File: 0008-swyft-desktop.md. Architecture decision record for an attended companion to the Agent Runner: a thin Windows shell that
     shows Console pages in WebView2, signs the user in, starts runs on this machine through the Platform API, and adds tray
     notifications and local Runner status. Companion to ADR 0005 (machines, amendment A1) and ADR 0006 (one installation URL). -->

- **Status:** Accepted in direction, mockup approved (owner, 2026-12-01). Not scheduled: needs `build-identity-provider` (Keycloak sign-in) and the ADR 0005 machine work (enrolment, groups, placement) first. Mockup: claude.ai artifact "Swyft Desktop". Reviewed 2026-12-02; the owner accepted the review: session helper instead of running the Runner in the user's session, token handling, the approval-wait rule, client machine ID not trusted, personal logins moved to phase 2, open questions 2–4 resolved.
- **Source of truth (owner, 2026-12-01):** "Create a new desktop exe ... Authenticate user, pull the workflows, agents, tools linked to a project on which the user has access. Trigger the workflows and agents in that machine with its unique runner id. They can see the logs and any pending approvals." Then: "Don't build the new UI, just the WebView2 shell over the UI. This way it does not require special deployment once it is rolled out to the users."
- **Related:** ADR 0005 (machines; amendment A1: desktop engine needs an interactive Windows session), ADR 0006 3.7 (a runner is bound to one installation URL), spec section 20 (identity), the run-origin chunk (fixed Runner ID).

## 1. Decision in one paragraph

Swyft Desktop is a small Windows program installed beside an attended Agent Runner. It has **no screens of its own**: it hosts the Console in Microsoft Edge WebView2, loaded from the installation the Runner is bound to, so every Console release reaches desktop users with no redeployment. The shell adds only what a browser tab cannot: system-browser sign-in, tray notifications for approvals and failed runs, local Runner status, and telling the Console which machine it is on so "Start on this machine" can target it. The user acts as **themselves**; the Runner stays a separate machine identity, and the shell never holds the Runner's keys.

## 2. Decisions

**2.1 A shell, not a second UI.**
- The shell is a .NET 8 Windows app (WinForms or WPF host) with the WebView2 control. No Electron, Tauri or other third-party UI framework.
- Its content is the Console from the installation URL (ADR 0006 3.7), read from the local Runner's configuration, never typed by the user.
- The Console gains a compact **desktop view** (a route, not a separate app): Workflows you can run, My runs, My approvals, This machine. The same pages also work in a browser.
- The shell updates rarely (sign-in, notifications, local status). Console features need no shell release.

**2.2 Sign-in.**
- OIDC authorization code with PKCE through the system browser and a loopback redirect (RFC 8252), against the installation's identity provider (Keycloak first).
- **Token handling (review, owner 2026-12-02):**
  - The access token is held in memory and handed only to pages served from the installation URL.
  - The refresh token stays in Windows protected storage (DPAPI, current user) and never reaches the page.
  - The WebView2 user data folder sits under the user's own profile.
  - Refresh is silent while the user stays signed in.

**2.3 Starting work on this machine.**
- The shell reads the local Runner's machine id and name over a local-only named pipe restricted to the signed-in Windows user, and passes them to the Console page (WebView2 host object). The user never types a Runner ID.
- "Start on this machine" calls the Platform API **as the user** with the target machine. The API checks, on its side: the user may run this workflow in this project; the machine is in the project's group for the environment; the machine is an **attended machine assigned to this user**; and the machine reports every engine the version needs (ADR 0005 A1). The Runner then claims the run with its own machine identity as for any run.
- **The machine ID comes from the client and is never trusted on its own (review, owner 2026-12-02).** The server check that the machine is an attended machine assigned to this user is the control.
- Run origin records "started by the user, on this machine, as this OS account" (run-origin chunk).
- **Approval waits (review, owner 2026-12-02).** One run, one machine (ADR 0005 §3.3). A run on an attended machine resumes on that machine after a wait, and waits while it is offline. It may resume on an unattended machine in the project's group only when the remaining steps need neither the user's session nor a personal login. The run page shows "Waiting for <machine> to come online".

**2.4 What the user sees.**
- Workflows: live versions in projects the user belongs to that they may start; unattended-only workflows are shown disabled with the reason.
- My runs: status, steps and log from the run details read model, live.
- My approvals: the user's inbox, with Approve and Reject (reject asks for confirmation; a rejected approval ends the run Cancelled, section 23 default).
- This machine: Runner online state, slots, version, last check-in and engine availability (desktop available only inside the user's session).
- Tray notifications: a new approval for the user, a run of theirs that failed or finished.

**2.4b Identity and logins (owner, 2026-12-01).**
- **The run is the user's.** When the user starts a run, the platform binds it to that user on the server side. Project access, "may run this workflow", approvals and the audit trail are evaluated against the run's owner, and the Credential Broker checks the owner as well as the machine.
- **The Runner never holds the user's token.** It keeps its machine identity; the platform already knows whose run it is. A user token on the machine would sit on disk, expire during approval waits that last days, be worth stealing, and blur the rule that service and user callers stay separate.
- **Logins come from the vault**, fetched by the Runner through the Broker for each step:
  - **Project login** (default, as built): the Credential asset chosen on the project's approved link.
  - **Personal login** (new, attended runs only; **phase 2**, review, owner 2026-12-02, so the first desktop version ships without Broker changes): a Credential asset scoped to one user, for example "Alex Morgan (ERP)". The Broker serves it only to runs that user started, on an attended machine assigned to that user, so the target system records the real person instead of a shared account. Creating or changing one is approved by a second person (proposed: the user plus a project admin). Connections declare whether personal logins are allowed.
  - **Windows sign-in (corrected in review, owner 2026-12-02):**
    - The Runner stays a Windows service under its own account and is the only holder of the machine key.
    - Work that needs the user's session (the desktop engine; applications using Windows sign-in, Kerberos or integrated authentication) runs in a **session helper**. The service starts the helper in the signed-in user's session, and the helper runs as that user. The service hands it only the step to perform and receives the result over a local channel restricted to that user. The helper never sees the machine key or a Broker token beyond the one lease its step needs.
    - Target systems see the user with no stored password, and the user can never read the Runner's key.
    - Automation in the helper acts with the user's full Windows rights. That is the accepted risk of attended automation, and is listed in the attended-machine setup guide.
- The start dialog shows, per connection, which kind of login the run will use; values are never shown.

**2.5 Agents.** The first version starts workflows only. Running a single agent is offered later as an automatic one-step workflow, so audit, run history and approvals stay the same.

**2.6 Security.**
- Two identities, never mixed: user token in the shell, machine key in the Runner service (never in the session helper or the shell). The named pipe exposes read-only identity and status, never keys or tokens.
- The shell refuses any page origin other than the installation URL; navigation to other origins opens the system browser.
- Every start, approval and refusal is audited by the Platform API as today.

## 3. Consequences

- **Good:** one UI to build and test; attended desktop automation gets its interactive session (ADR 0005 A1); business users get a simple daily surface and notifications; no new UI framework.
- **Cost:** a signed installer (MSIX or MSI), WebView2 runtime present (in-box on Windows 11), code signing and enterprise distribution (Intune, SCCM) for the shell itself, though rarely updated; a desktop view in the Console; a user-to-attended-machine assignment in machine groups.
- **Not in the first version:** authoring, standalone agent runs, offline use, macOS and Linux.

## 4. Open questions

1. Name: "Swyft Desktop" (proposed) or another. Still open.
2. **Resolved (owner, 2026-12-02):** a user may have several attended machines (laptop and VM). "Start on this machine" targets the one the shell runs on.
3. **Resolved:** approvals in the shell follow the same second-person rules as the Console; it is the Console.
4. **Resolved (owner, 2026-12-02):** a personal login is approved by the user plus a project admin. It arrives in phase 2.

## 5. Build order (proposed)

1. `build-identity-provider` and `build-console-sign-in` (Keycloak).
2. ADR 0005 machine work: enrolment, groups, placement by reported engines (A1), attended machines assigned to users.
3. `build-swyft-desktop`: the Console desktop view, the Platform API "start on machine" check, the shell (sign-in, pipe, tray), the Runner session helper, installer.
4. Phase 2: personal logins (user-scoped Credential assets, Broker owner check, approval by the user plus a project admin).
