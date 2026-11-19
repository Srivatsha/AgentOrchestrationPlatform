---
name: build-browser-engine
description: Tier 10 — the Browser engine (ADR 0001) on Playwright for .NET, running in the Agent Runner: isolated browser sessions per run, the catalog's browser operations made Available (open, navigate, click, type into, get text, extract table and so on), credentials from the Credential Broker, outbound control on every request, and screenshots and traces in the artifact store.
---

# Build: Browser Automation Engine (Playwright)

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (a real browser on the internet, credentials typed into pages, recordings that can capture data).
- Depends on:
  - `build-connector-operations-catalog`, for the browser operations as Planned data;
  - `build-connector-framework`, for definitions, connections and the artifact store;
  - `build-credential-broker`.
- Order (owner, 2026-11-19): runs **now, in parallel with `build-connection-wizard`** (all dependencies above are merged, including `build-connector-credentials` at 03c9da80); before `build-nl-data-query`. Expect small merge conflicts with the wizard in the Runner tool runtime and connector registration; merge master in before review.
- Run by the **Backend Architect**. Builders: **Backend Dev** (engine and operations), **DevOps Dev** (browser install, container image, CI), **UI Dev** (Studio and Agent Hub bits). **Security Architect** (threat model and sign-off), **Security Engineer**, **QA Engineer**.

## Source of truth
- Owner decision, 2026-11-15: browser automation uses **Playwright for .NET (`Microsoft.Playwright`)**, not raw CDP. CDP is used only through Playwright's `ConnectOverCDP`, and only if attaching to an existing browser is ever needed. That isn't in this chunk.
- `docs/architecture/decisions/0001-connector-framework.md` (accepted): engines in code, definitions as data, tenant-level connectors, engines in the execution zone.
- The browser operation reference in `.claude/skills/build-connector-operations-catalog/SKILL.md`, modelled on UI automation activities, in our own names.

## Current state (verify at pre-start)
- No browser runtime exists. Playwright is only the Console's end-to-end test tool (`frontend/console/e2e`, Node).
- `ToolkitActionNodeExecutor` notes the deferral.
- "Browser Automation" is a catalog connector whose operations are **Planned** (after `build-connector-operations-catalog`). Tools on Planned operations are refused at save, publish, promotion and run.

## Deliverables
1. **Engine `Browser`** in the Agent Toolkit:
   - uses `Microsoft.Playwright` (exact pinned version) and is registered at Runner start, so the catalog marks it present;
   - Chromium is the default, with Firefox and WebKit optional by connection setting;
   - headless by default; headed only in Development by configuration;
   - only the engine project references Playwright, with an architecture test, the same vendor-neutral pattern as telemetry.
2. **Sessions:**
   - one isolated browser context per run, or per node when the connection says so: no shared cookies or storage between runs, tenants or projects;
   - a session handle (an id only) is carried in node outputs so later steps in the same run reuse it;
   - session affinity to the worker that owns it;
   - idle timeout and a maximum lifetime;
   - closed at run end, cancel or failure.

   If the worker restarts, the session is lost and the step fails with a clear, non-retryable category. A later "open browser" step starts fresh. Never replay half a session.
3. **Replay safety:** every browser action runs inside an activity. Orchestration code holds only ids and results. Version any orchestration change.
4. **Operations made Available** (the rest stay Planned):
   - **Session:** open or attach-to-session (URL, browser, incognito), navigate, back, forward, refresh, close tab, get URL, handle dialog (accept, dismiss, prompt text), file picker or upload (from the artifact store), wait for page load.
   - **Element:** click (single, double; left, right; modifiers), type into (text, or a **secure text from a credential scope**: the value is fetched from the Credential Broker at run time and typed without ever being logged, traced, screenshotted in a field or returned), set text, hover, check/uncheck, select item, keyboard shortcut, scroll.
   - **Reading:** get text, get attribute, extract table data (header detection, columns, pagination by "next" selector, the 1,000-record cap, large results to the artifact store), element exists or wait for element (appear or disappear, timeout), take screenshot (to the artifact store).
   - **Targets:** CSS, text, role and name (accessible), and test-id selectors, frames, plus a timeout and "wait for page load" on every element operation. Image and computer-vision targeting stay Planned.
   - **Not in this chunk** (stay Planned and High risk): inject JavaScript, get or set browser data (cookies and storage), drag and drop, OCR, window operations.
5. **Outbound control on every request:**
   - Playwright request interception applies the platform's outbound policy to every page, frame, script, XHR and redirect: tenant allowed hosts, private and metadata address blocking, http(s) only;
   - blocked requests are aborted and logged (host only);
   - downloads go only to the artifact store, with size limits;
   - no browser extensions;
   - the browser runs with a fresh profile and no access to the host file system beyond its temp folder.
6. **Credentials and login:**
   - logins use secure text from credential scopes;
   - **allowed hosts** (owner decision, 2026-11-19, built in `build-connection-wizard`): a secure value is typed only into a page whose top-level origin host is on the credential scope's allowed-hosts list, checked at the moment of typing (after navigation and redirects), never into a frame from another origin. Until the wizard's list exists on master, refuse secure text on any host other than the connection's own configured start host; when it lands, switch to the scope list (merge master and adopt it before the final review). Every secure-text use and refusal is audited through `IAuditWriter` (never the value).
   - an optional per-connection "saved login state" (cookies and storage) is stored encrypted in the artifact store, scoped to the connection, and re-used only by that connection, with expiry;
   - MFA and CAPTCHA are out of scope; the step fails with a clear message.
7. **Recording and evidence:**
   - per connection or tool: screenshot on failure (default on), screenshot per step (off), and a Playwright trace (off);
   - all go to the artifact store, retained with the run;
   - secure-text fields are masked in screenshots and **excluded from traces**: no DOM snapshots of password fields, and typed secure values never in the trace;
   - step details link to the evidence, with project access checks.
8. **Resource limits:** concurrent browsers per Runner and per tenant, memory and CPU guard, timeouts per operation, per node and per session. A busy Runner queues or rejects with a clear category.
9. **Installation and deployment:**
   - browsers installed reproducibly (Playwright install step in the Runner build and dev scripts, version-locked);
   - the Runner container image is based on the official Playwright .NET image, or installs its dependencies;
   - CI installs browsers;
   - `docs/local-development.md` updated.
10. **Studio and Agent Hub:**
    - browser operations show as Available with their schemas;
    - Studio simulation uses a fake engine (no real browser in dry runs);
    - a help page on browser automation, secure text and evidence.

## Definition of done
- Tests against a **local test website** served by the test host: forms, tables with pagination, dialogs, iframes, uploads and downloads, slow-loading elements and redirects to blocked hosts. No public internet in tests.
- Tests prove:
  - session isolation between runs and tenants;
  - session closed on cancel and failure;
  - worker-restart behaviour;
  - outbound blocking (private address, metadata address, a disallowed host, a redirect to a blocked host, a blocked subresource);
  - secure text never appears in logs, traces, screenshots, step details or outputs;
  - the 1,000-record cap and artifact handoff;
  - Planned operations are still refused;
  - resource limits;
  - replay determinism.
- Threat model controls each have a test. Security Architect sign-off; QA review. Full backend and Console suites pass. At most two revision cycles.

## Do not
- Do not use raw CDP or Selenium. Use Playwright for .NET.
- Do not run browsers in the Platform API or the web zone.
- Do not let a page reach a host the outbound policy denies, including through redirects, iframes or subresources.
- Do not log, trace or screenshot secure text. Do not store a typed secret anywhere.
- Do not make inject-JavaScript or browser-data operations Available in this chunk.

## Isolation
- Branch `feat/browser-engine`, worktree `C:\wt\browser`, database `AgentPlatformBrowser`, ports 78xx (test website included). Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground, one at a time. Status docs not edited on the branch.
