# ADR 0008: Swyft Desktop, a WebView2 shell with a Personal Runner

<!-- File: 0008-swyft-desktop.md. Architecture decision record for a desktop companion to the Agent Runner: a thin Windows shell that
     shows Console pages in WebView2, signs the user in, starts runs on this machine through the Platform API, and adds tray
     notifications and local Runner status. Companion to ADR 0005 (machines, amendment A1) and ADR 0006 (one installation URL). -->

- **Status:** Accepted in direction, mockup approved (owner, 2026-12-01). Not scheduled: needs `build-identity-provider` (Keycloak sign-in) and the ADR 0005 machine work (enrolment, groups, placement) first. Mockup: claude.ai artifact "Swyft Desktop". Reviewed 2026-12-02; the owner accepted the review: session helper instead of running the Runner in the user's session, token handling, the approval-wait rule, client machine ID not trusted, personal logins moved to phase 2, open questions 2–4 resolved.
- **Amendment A1 (owner, 2026-12-03):** one installer; Personal Runner (on a person's PC, acts on their behalf, no machine key) and Hosted Runner (server, VM or container, with its machine key); runs are "on behalf of" a person or "for the project"; the older RPA terms for these are not used anywhere. See section 6. Where A1 conflicts with sections 1 to 5 (the session helper, "the Runner never holds the user's token", two identities on one machine), A1 wins.
- **Source of truth (owner, 2026-12-01):** "Create a new desktop exe ... Authenticate user, pull the workflows, agents, tools linked to a project on which the user has access. Trigger the workflows and agents in that machine with its unique runner id. They can see the logs and any pending approvals." Then: "Don't build the new UI, just the WebView2 shell over the UI. This way it does not require special deployment once it is rolled out to the users."
- **Related:** ADR 0005 (machines; amendment A1: desktop engine needs an interactive Windows session), ADR 0006 3.7 (a runner is bound to one installation URL), spec section 20 (identity), the run-origin chunk (fixed Runner ID).

## 1. Decision in one paragraph

Swyft Desktop is a small Windows program installed with a Personal Runner. It has **no screens of its own**: it hosts the Console in Microsoft Edge WebView2, loaded from the installation the Runner is bound to, so every Console release reaches desktop users with no redeployment. The shell adds only what a browser tab cannot: system-browser sign-in, tray notifications for approvals and failed runs, local Runner status, and telling the Console which machine it is on so "Start on this machine" can target it. The user acts as **themselves**; the Runner stays a separate machine identity, and the shell never holds the Runner's keys.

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
- "Start on this machine" calls the Platform API **as the user** with the target machine. The API checks, on its side: the user may run this workflow in this project; the machine is in the project's group for the environment; the machine is a **Personal Runner assigned to this user**; and the machine reports every engine the version needs (ADR 0005 A1). The Runner then claims the run with its own machine identity as for any run.
- **The machine ID comes from the client and is never trusted on its own (review, owner 2026-12-02).** The server check that the machine is a Personal Runner assigned to this user is the control.
- Run origin records "started by the user, on this machine, as this OS account" (run-origin chunk).
- **Approval waits (review, owner 2026-12-02).** One run, one machine (ADR 0005 §3.3). A run on a Personal Runner resumes on that machine after a wait, and waits while it is offline. It may resume on a Hosted Runner in the project's group only when the remaining steps need neither the user's session nor a personal login. The run page shows "Waiting for <machine> to come online".

**2.4 What the user sees.**
- Workflows: live versions in projects the user belongs to that they may start; workflows that run only for the project are shown disabled with the reason.
- My runs: status, steps and log from the run details read model, live.
- My approvals: the user's inbox, with Approve and Reject (reject asks for confirmation; a rejected approval ends the run Cancelled, section 23 default).
- This machine: Runner online state, slots, version, last check-in and engine availability (desktop available only inside the user's session).
- Tray notifications: a new approval for the user, a run of theirs that failed or finished.

**2.4b Identity and logins (owner, 2026-12-01).**
- **The run is the user's.** When the user starts a run, the platform binds it to that user on the server side. Project access, "may run this workflow", approvals and the audit trail are evaluated against the run's owner, and the Credential Broker checks the owner as well as the machine.
- **The Runner never holds the user's token.** It keeps its machine identity; the platform already knows whose run it is. A user token on the machine would sit on disk, expire during approval waits that last days, be worth stealing, and blur the rule that service and user callers stay separate.
- **Logins come from the vault**, fetched by the Runner through the Broker for each step:
  - **Project login** (default, as built): the Credential asset chosen on the project's approved link.
  - **Personal login** (new, runs on a person's behalf only; **phase 2**, review, owner 2026-12-02, so the first desktop version ships without Broker changes): a Credential asset scoped to one user, for example "Alex Morgan (ERP)". The Broker serves it only to runs that user started, on a Personal Runner assigned to that user, so the target system records the real person instead of a shared account. Creating or changing one is approved by a second person (proposed: the user plus a project admin). Connections declare whether personal logins are allowed.
  - **Windows sign-in (corrected in review, owner 2026-12-02):**
    - The Runner stays a Windows service under its own account and is the only holder of the machine key.
    - Work that needs the user's session (the desktop engine; applications using Windows sign-in, Kerberos or integrated authentication) runs in a **session helper**. The service starts the helper in the signed-in user's session, and the helper runs as that user. The service hands it only the step to perform and receives the result over a local channel restricted to that user. The helper never sees the machine key or a Broker token beyond the one lease its step needs.
    - Target systems see the user with no stored password, and the user can never read the Runner's key.
    - Automation in the helper acts with the user's full Windows rights. That is the accepted risk of automation on a person's PC, and is listed in the Personal Runner setup guide.
- The start dialog shows, per connection, which kind of login the run will use; values are never shown.

**2.5 Agents.** The first version starts workflows only. Running a single agent is offered later as an automatic one-step workflow, so audit, run history and approvals stay the same.

**2.6 Security.**
- Two identities, never mixed: user token in the shell, machine key in the Runner service (never in the session helper or the shell). The named pipe exposes read-only identity and status, never keys or tokens.
- The shell refuses any page origin other than the installation URL; navigation to other origins opens the system browser.
- Every start, approval and refusal is audited by the Platform API as today.

## 3. Consequences

- **Good:** one UI to build and test; desktop automation on a person's PC gets its interactive session (ADR 0005 A1); business users get a simple daily surface and notifications; no new UI framework.
- **Cost:** a signed installer (MSIX or MSI), WebView2 runtime present (in-box on Windows 11), code signing and enterprise distribution (Intune, SCCM) for the shell itself, though rarely updated; a desktop view in the Console; a user-to-Personal-Runner assignment in machine groups.
- **Not in the first version:** authoring, standalone agent runs, offline use, macOS and Linux.

## 4. Open questions

1. Name: "Swyft Desktop" (proposed) or another. Still open.
2. **Resolved (owner, 2026-12-02):** a user may have several Personal Runners (laptop and VM). "Start on this machine" targets the one the shell runs on.
3. **Resolved:** approvals in the shell follow the same second-person rules as the Console; it is the Console.
4. **Resolved (owner, 2026-12-02):** a personal login is approved by the user plus a project admin. It arrives in phase 2.

## 5. Build order (proposed)

1. `build-identity-provider` and `build-console-sign-in` (Keycloak).
2. ADR 0005 machine work: enrolment, groups, placement by reported engines (A1), Personal Runners assigned to users.
3. `build-swyft-desktop`: the Console desktop view, the Platform API "start on machine" check, the shell (sign-in, pipe, tray), the Runner session helper, installer.
4. Phase 2: personal logins (user-scoped Credential assets, Broker owner check, approval by the user plus a project admin).

(Amendment A1 changes this order; see 6.9.)

## 6. Amendment A1: one installer, Personal and Hosted Runners, work on someone's behalf (owner, 2026-12-03)

**Source of truth (owner, 2026-12-02 and 2026-12-03):** "One installer.. but I want runner to act under user identity without machine key. So runner's action is set by user identity." Then, on naming: "Personal and Hosted, let's go with that for now."

**6.1 Three questions, kept apart.** RPA's older terms mix three things. Swyft answers each on its own:
1. **On whose behalf** does the work run? (6.2)
2. **Where** does it run: a Personal Runner or a Hosted Runner? (6.3)
3. **How much** does an agent do before a person checks? That is ADR 0007 (autonomy zones, checkpoints, "ask a person"), never part of identity.

**6.2 Words on screen and in code.**

| Concept | On screen | In code |
|---|---|---|
| Runner on a person's PC, acting for that person | **Personal Runner** | `RunnerMode.Personal` |
| Runner on a server, VM or container, run for the project | **Hosted Runner** | `RunnerMode.Hosted` |
| A run started by a person | **On behalf of Alex Morgan** | `RunPrincipal.User` |
| A run started by a trigger, queue or schedule | **For the project** | `RunPrincipal.Service` |
| Who a workflow or agent can work for | **Works for:** Anyone · Only on someone's behalf · Only for the project | derived, 6.4 |

- The older RPA terms for these are not used anywhere, on screen or in the docs (owner, 2026-12-03). "User agent" and "service agent" are not used: the same agent works on someone's behalf or for the project depending on the run, and "user agent" already means the browser header.
- The run page reads "Ran on Personal Runner · Alex's laptop, on behalf of Alex Morgan" or "Ran on Hosted Runner · ap-runner-02, for the project". The start dialog offers "Start on this PC" and "Start on Hosted Runners".
- **An agent working on someone's behalf never becomes them.** Audit records name both, "Invoice Agent, on behalf of Alex Morgan", and the agent can reach only what its version declares **and** the person may do **and** the project's approved links allow (the confused-deputy rule of ADR 0007 T4).
- Runner modes and their labels are seeded reference data (`ref.RunnerModes`) with a code check that every row has a Runner implementation (the `ConnectorOperationRule.HasRuntime` pattern).

**6.3 The two runners.**
- **Personal Runner.** No machine key and no Windows service. Swyft Desktop starts it as a per-user process in the person's own Windows session when they sign in. The session helper (2.4b) is dropped: the Runner already runs in that session. It runs only that person's runs, on their behalf.
- **Hosted Runner.** A Windows service or container with its machine key, as built (ADR 0005). It runs work for the project **and** work on someone's behalf whose steps don't need that person's PC. The person cannot open a Hosted Runner, so a shared login it fetches stays out of their reach.
- **Placement:** a run goes to the person's Personal Runner only when a step needs their Windows session (desktop engine, Windows sign-in, integrated authentication) or a personal login that is limited to their PC. Everything else goes to Hosted Runners.
- Same Runner program, mode chosen at install (6.6). Changing a machine's mode is a re-enrolment, never a setting flip.

**6.4 "Works for" is derived at publish, not typed by the author.**
- **Only on someone's behalf:** a step needs a person's Windows session or a personal login.
- **Only for the project:** for example, a step uses a shared login on a connection that no person may start runs against.
- **Anyone:** neither.

A single agent run (2.5) uses the same rule through its one-step workflow. A version that needs both fails publish with a plain message.

**6.5 The on-behalf-of run token.**
- When a person starts a run, the Platform API exchanges their token (OAuth token exchange, RFC 8693) for a short-lived token that says "on behalf of user X, for run R, on runner M". It can only claim, lease logins for and report **that run** on **that runner**. It cannot call user routes or touch other runs. It is a third caller type, beside user and service principals, accepted only on those routes.
- **On a Personal Runner** the token is renewed from the refresh token Swyft Desktop keeps in DPAPI (2.2). If the person signs out or the refresh expires, the Runner stops claiming work, and runs in progress wait as for an offline machine (2.3).
- **On a Hosted Runner** the platform issues the token to the runner alongside its own machine identity, and renews it for the life of the run. The person's sign-in tokens never leave the Platform API.
- The runner is still checked: a Personal Runner is enrolled and assigned to the person (ADR 0005, step 20.1); enrolment records a machine ID, not a key; the server checks the assignment for every token, and a client-sent machine ID is never trusted alone (2.3).

**6.6 Logins.**
- **On a Personal Runner** the person owns the process and could read what it holds. So:
  - Personal logins and Windows sign-in are allowed. Personal logins (now step 20.5) land before Swyft Desktop.
  - Shared project logins are blocked by default. A project admin may allow a named connection's shared login on Personal Runners: a second-person approval, audited, and shown on the connection as "Usable on Personal Runners: the signed-in person could read this login".
- **On a Hosted Runner** shared project logins work as today. Personal logins work there too for runs on that person's behalf, unless the connection limits them to the person's own PC.
- The Broker checks the run's owner, the runner mode and these settings on every lease.

**6.7 Results reported by a Personal Runner.** Step results are audited as "reported from Personal Runner M, on behalf of user X". A workflow must not rely on that report alone for a high-risk outcome (payments, vendor bank changes); those need a server-side check or an approval step. Validate warns when a workflow that runs on a Personal Runner writes to a system without one.

**6.8 One installer.** One signed MSIX, mode chosen at install:
- **Personal (default):** per-user install, no admin rights. Installs Swyft Desktop and the Personal Runner, holds no machine key, deployable with Intune or SCCM like any user app.
- **Hosted:** machine-wide install by an administrator. Installs the Runner as a Windows service with its machine key, without Swyft Desktop. Containers keep the image (ADR 0005 A1).

**6.9 What this replaces in sections 1 to 5.**
- 1 and 2.6: "two identities, never mixed" becomes "one identity per runner": a Personal Runner holds only on-behalf-of run tokens; a Hosted Runner holds its machine key plus run tokens the platform issued to it.
- 2.3: the PC assigned to the user is a Personal Runner. The resume rule stays: a run that needs the person's PC never resumes on a Hosted Runner.
- 2.4b: "the Runner never holds the user's token" is replaced by 6.5 (a run-scoped on-behalf-of token, never the person's sign-in tokens). The session helper is removed, and its accepted risk moves to the Personal Runner itself (automation acts with the person's Windows rights).
- Section 5 and the queue: 20.1 machines (Personal and Hosted modes, assignment), 20.5 personal logins, 20.6 Swyft Desktop and the Personal Runner.

**6.10 Open questions.**
1. Does the Personal Runner keep working after the Swyft Desktop window closes (tray only), until sign-out? Proposed: yes.
2. How long may an on-behalf-of token be renewed without the person signing in again (Keycloak offline session limit)? Proposed: the tenant's session length, as a tenant setting.
3. Names are "for now" (owner, 2026-12-03). Changing them later touches only `ref.RunnerModes` labels and the help pages.
