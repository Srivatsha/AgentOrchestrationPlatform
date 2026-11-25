---
name: build-setup-getting-started
description: Tier 10 (owner, 2026-11-25) — make the platform easy to start and test: one command starts every dev service with working credentials, a first-run checklist page shows what is broken and how to fix it, errors say what to do, and Connections moves to Configure.
---

# Build: Setup and getting started

## Order and depth
- Owner, 2026-11-25: "yes start with 1 and 2" (1 = this chunk), and "once destination completes, start the next one". Starts after `build-destination-simplification` merges (both touch `dev-services-up`). One chunk at a time. Backend Architect; builders Backend Dev and UI Dev (Sonnet); QA Engineer (Sonnet). No security review unless credentials handling changes beyond dev scripts. Test database AgentPlatformOwnerTest only. Owner tests; no screenshots.

## Part A: one command, working credentials, plain errors
1. `scripts/dev-services-up.ps1` starts the Broker with everything a local test needs, with no hand-set variables: the Runner public key (file), and dev logins from one git-ignored file (for example `scripts/.logs/dev-logins.json`, created on first run with the demo lab reader read from `demo-lab/.local/demolab.env` when the lab is present). Retire `scripts/dev-broker-with-lab-login.ps1` and `scripts/dev-seed-connector-secret.ps1`'s manual Broker start steps (keep the seed script only if still useful). In `-Vault` mode, document (or support) a stored SQL username and password for dev.
2. Dev sign-in lists only the dev seed tenants' users (tenant ids `11111111-1111-1111-1111-…`) or offers a search, so a database full of test users does not time out; keep `TenantSwitcherTests` passing (adjust the test to the new rule).
3. Clear errors where the owner got stuck: the connection Test step and run step errors name the cause and the fix (for example "No SQL login stored for credential db-read: run dev-services-up or store it in the vault", "The Credential Broker rejected the Runner's key", "TLS certificate not trusted: tick Trust the server certificate (Development only)").

## Part B: checklist page and nav split
4. A Configure › **System check** page (Admin): green or red rows with a one-line fix for SQL reachable, migrations current, Broker reachable and accepting the Runner, Runner online, vault (when used), demo lab up, dev logins present, LLM key configured. Reads only; no secrets shown.
5. Nav split (owner decision in `CLAUDE.md`): **Configure › Connections** holds connections, connector definitions (Advanced) and email intakes, for tenant and project admins; Agent Hub keeps Agents, Templates, Tools and Node types. Old links redirect.
6. Nav review fixes: no duplicate breadcrumb on connection pages; Projects' shared page reachable from the Projects tabs.

## Definition of done
- On a fresh master checkout with the demo lab started: `dev-services-up.ps1`, then create, test, approve and use a local SQL Server connection, with no other script or variable.
- The System check page shows every check green in that setup and a red row with a correct fix when the Broker or lab is stopped.
- Touched suites pass; the full AgentRunner and Console suites run once at merge.
