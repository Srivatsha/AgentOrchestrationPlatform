---
name: build-ap-demo-lab
description: The AP milestone — a docker-compose demo lab of simulated systems (ERP database, mock ERP REST, test mail server, supplier portal, generated invoices), the accounts-payable invoice exception reference workflow running end to end on it, and a metrics view of what buyers care about.
---

# Build: AP Demo Lab, Reference Workflow and Metrics

## Order and depth
- **The AP milestone's finish line** (owner, 2026-11-18): after email intake, PDF reading, the browser engine, and the narrowed agent contracts and starter agents. Then Keycloak sign-in and one deployment target.
- Security depth: **threat note** (the demo lab is development-only; nothing in it may weaken production rules). Run by the **Backend Architect**. Builders: **DevOps Dev** (lab), **Backend Dev** and **UI Dev** (workflow assets, metrics view). **QA Engineer**. At most two revision cycles.

## Phases (owner, 2026-11-18)
- **Phase 1, the lab (runs early, in parallel):** deliverable 1 only, plus its part of the demo script (start the lab, send invoices). It needs no unbuilt platform chunk.
- **Phase 2, the workflow and metrics (the milestone finish line):** deliverables 2 to 4, after email intake, PDF reading, the relational engine, the browser engine and the narrowed agent contracts.
- Phase 1 keeps out of shared files: its own compose file `docker-compose.demo-lab.yml`, its own scripts, and its apps under `demo-lab/`, outside the main solution.

## Source of truth: owner decision, 2026-11-18
No access to real systems, so: **accounts-payable invoice exception handling** against a realistic simulated lab, as the first end-to-end proof that Swyft processes a real business case, with breadth frozen until it works.

## Deliverables
1. **Demo lab** (docker compose profile `demo-lab`, off by default):
   - **ERP database:** SQL Server or PostgreSQL with vendors, purchase orders and lines, and goods receipts;
   - **mock ERP REST API** over the database;
   - **test mail server** (smtp4dev or GreenMail);
   - **supplier portal:** a tiny local website with a login and invoice downloads;
   - **invoice generator:** PDFs with realistic variety: clean, price mismatch, quantity mismatch, missing PO, duplicate, unknown vendor;
   - a seed script, plus "send N invoices" or "drop N on the portal" helpers.
2. **Reference workflow, "AP invoice exceptions",** shipped as a template:
   1. email intake, or a portal download via the browser engine;
   2. **Document Extractor** (PDF reading) to typed fields;
   3. **Run tool**: PO and receipt lookup in the ERP database (relational engine);
   4. **Validator**: 3-way match, returning pass, fail or needs review with reasons;
   5. clean invoices approved automatically; exceptions go to an **approval** with context and reason;
   6. the result is an approved-payment record or file plus a notification (data sources are read-only this release; writing back to the ERP is a later, separately governed tool).
3. **Metrics view** (Console, from existing run, approval, cost and OpenTelemetry data):
   - touchless rate;
   - exception rate by reason;
   - approval turnaround;
   - cost per invoice;
   - agent override rate (approver disagreed with the Validator);
   - time to the first working workflow.
4. **Demo script and help:** a 10-minute walkthrough (start the lab, configure connections, run 20 invoices, review exceptions, read the metrics). The test guide entry is updated.

## Definition of done
- One command starts the lab.
- 20 generated invoices of mixed types run end to end: correct routing for each type, approvals work, metrics show sensible numbers, and the audit trail is complete.
- The full AgentRunner suite plus touched suites pass. Nothing in the lab is enabled outside Development.

## Isolation
- Branch `feat/ap-demo-lab`, worktree `C:\wt\aplab`, own scratch database, ports 66xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Owner tests on side ports against `AgentPlatformOwnerTest`.
