---
name: build-email-intake
description: Tier 10 (AP milestone) — read a mailbox and turn each message and its attachments into a queue item (or a run), so processes that start with an email inbox (invoices, claims) can run on Swyft.
---

# Build: Email Intake

## Order and depth
- **AP milestone** (owner, 2026-11-18): after `build-data-engine-relational`, before `build-pdf-document-reading` (or alongside it if no files are shared).
- Security depth: **full threat model** (untrusted mail, attachments, mailbox credentials). Run by the **Backend Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Deliverables
1. **Mailbox connection type** in the connection wizard:
   - IMAP over TLS and Microsoft Graph (Exchange Online), with the credential from the vault (`build-connector-credentials`);
   - folder to watch;
   - optional filters (from, subject contains, has attachment).
2. **Intake job** (Runner, under a lease):
   - polls the folder;
   - for each new message, stores the attachments in the **artifact store**;
   - creates a **queue item** with sender, subject, received time, body text (size-capped) and artifact refs, or starts a run of a chosen workflow;
   - marks the message processed (moves it to a folder or flags it) so it's handled once;
   - idempotent across restarts.
3. **Safety:**
   - attachment type and size allow-list (PDF, images, CSV, XLSX by default);
   - no HTML rendering or link following;
   - email content treated as untrusted data (never instructions) in later agent steps;
   - per-tenant rate limits;
   - mailbox credentials never logged.
4. **Demo lab compatibility:** works against a local test mail server (smtp4dev or GreenMail) from `build-ap-demo-lab`.
5. Help page: "Start a workflow from an email inbox".

## Definition of done
- Tests against a local IMAP test server (Docker; state if it couldn't run):
  - exactly-once intake across restarts;
  - attachment allow-list;
  - oversize refusal;
  - credentials not logged;
  - tenant isolation.
- The full AgentRunner suite plus touched suites pass. Security sign-off.

## Isolation
- Branch `feat/email-intake`, worktree `C:\wt\email`, own scratch database, ports 68xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`. Owner tests on side ports against `AgentPlatformOwnerTest` (Broker 8844).
