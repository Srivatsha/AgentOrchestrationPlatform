---
name: build-smtp-port-config
description: Queue step 18.6, after the AP demo (owner 2026-12-03, "it should always be configured not hardcoded from fixed list") - a mailbox connection's sending settings take a typed SMTP port and a separate security choice instead of the fixed three-item list; security modes and their suggested ports come from seeded data with a runtime check; "no security" stays Development only but is no longer tied to port 25.
---
<!-- File: SKILL.md. Build brief for step 18.6 (moved after the AP demo by the owner 2026-12-03). Found 2026-12-03 when the Swyft Demo Reporter could not reach a local test mail server: the Console offers only 587/465/25 and the server allows no security only on port 25, while the test servers listen on 6625 (smtp4dev) and 6825 (GreenMail). Interim: the demo lab mail server is also published on 127.0.0.1:25 (commit 50b54487). -->

# Build: SMTP port and security as configured values (18.6)

## Read first
- `frontend/console/src/features/agent-hub/connectors/wizard/MailboxSendBlock.tsx`: `SMTP_CHOICES`, the fixed list to remove; also `securityForPort` and `smtpChoiceFor`.
- `src/EmailIntake/AgentPlatform.EmailIntake.Domain/SmtpDetailsRules.cs`: `PlainPort = 25`, and "none only on port 25".
- `src/EmailIntake/AgentPlatform.EmailIntake.Application/MailboxTargetPolicy.cs` `CheckSendServer`: none only in Development and only on 25.
- `MailboxWizardModels.cs` and `IntakeService.cs`: the doc comments that state the fixed ports; `ApprovalPanel.tsx` and `connectorDisplay.tsx`, which show SMTP settings.
- `ConnectorOperationRule.HasRuntime`, the pattern for "every data row has its adapter".
- CLAUDE.md (no hard coding of growable lists) and `.claude/agent-working-rules.md`.

## What the owner wants
1. **Two fields instead of one choice:**
   - **Security:** a choice whose options come from the server, not from a Console list.
   - **Port:** a typed number, 1 to 65535.
   - Picking a security mode fills in its suggested port (587 for STARTTLS, 465 for TLS, 25 for none) only while the port is empty or still holds the previous suggestion. A typed port is never overwritten.
2. **Security modes are data.**
   - Use a seeded `ref.` table, or extend an existing mail or security ref table if one fits. Each row holds the code (`startTls`, `implicitTls`, `none`), a plain label, the suggested SMTP port, and a Development-only flag.
   - The Console reads them from a route; reuse an existing mailbox or wizard reference route if there is one.
   - **Code** keeps only what executes: the three modes the SMTP client supports. Add a startup or test check that every row has a runtime (the `HasRuntime` pattern), so a row with no runtime is refused or shown as unavailable.
3. **"No security" rules:**
   - Allowed in Development only, on **any** port.
   - Outside Development it is refused exactly as today, at the server rule and at the Runner (`SERVER_NOT_ALLOWED` before any connection).
   - `SmtpDetailsRules` drops the port-25 tie. The Development decision stays where the environment is known (`MailboxTargetPolicy`, the Runner).
   - Nothing else about destinations changes: loopback is still Development only, there is still no host list, and the Broker still approves the destination.
4. **Existing connections** keep working unchanged: stored port and security values are already separate columns. An existing 25/none connection still loads and shows correctly.
5. **Display:** the approval panel and the connection's Details tab show "Port 6625, no security (Development only)", built from the ref label.
6. **"Send a test email to me"** follows the same rules.

## Data, not code
- **Data:** security modes, their labels, suggested ports and the Development-only flag.
- **Code:** the SMTP client modes, the rule checks, and the row-has-runtime check.
- No port or mode list stays in TypeScript or C#. Tests may name the modes.

## Out of scope
- IMAP settings: plaintext IMAP stays refused (EI-C09). Read the same ref labels only if it is trivial.
- Microsoft 365 or Graph sending, and daily limits.
- Removing the demo lab's port 25 mapping (it stays; harmless).

## Tests
- **Rules:** none is accepted on any port in Development, and refused outside Development both at save and at the Runner before connecting; TLS modes are accepted on any valid port; port 0 and 65536 are refused.
- **Data:** the route returns the seeded modes; a row without a runtime is caught by the check.
- **End to end:** on OwnerTest with fixed test data, send through the Runner to the local GreenMail SMTP on 127.0.0.1:6825 with no security, in Development. Use the existing email test server script; start it only if it isn't running, and never touch the demo lab container.
- **Console (vitest):**
  - security options come from the route;
  - a typed port is kept when security changes, and the suggestion fills only an empty or untouched port;
  - no `SMTP_CHOICES` list remains;
  - the approval panel wording.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only, with any migration applied by the migration tool and `--connection-string` (take the next free number when you finish; the last is 0085, or higher if the Router step added one);
  - header and doc comments with "Steps:"; NLog only; audit unchanged;
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge;
  - no hand-written DML or DDL.
- If a tool call is refused, stop and report it.
- **Isolation:**
  - worktree `C:\wt\smtp`, branch `feat/smtp-port-config` from master when its turn comes;
  - ports 74xx; test Console 5195 if needed;
  - never 5000, 5173-5180, 5190-5194, 8443, 8800, 8844 or 66xx; 8843 only for the full AgentRunner suite, one run at a time.
- **Memory is tight (16 GB):** one heavy build or test at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` after each.
- **Suites at merge:**
  - the EmailIntake and AgentCatalog suites;
  - the full AgentRunner suite (the Runner's send path changes);
  - the Console suite and `npm run build`.
- **Reviews:** Security (the no-security rule stays Development only; no destination loosening) and QA. At most 2 revision cycles.
- **Docs:** `docs/platform-status.md`, `docs/implementation-log.md` (marked NOT YET MERGED), and the Connections help page.
- Expected size: about half to one builder-day.
