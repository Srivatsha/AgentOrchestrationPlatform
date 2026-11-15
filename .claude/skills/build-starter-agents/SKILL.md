---
name: build-starter-agents
description: Tier 10 — the starter agent templates from ADR 0002 (Data Fetcher, Web Navigator, Document Extractor, Classifier/Router, Validator, Summarizer/Reporter), copied per tenant, configured and published, each with tests and an example workflow.
---

# Build: Starter Agents

## Tier & dependencies
- Tier: 10
- **Order (owner, 2026-11-15):** after `build-agent-contracts`, before `build-nl-data-query`.
- Security depth: **threat note** (template copy rights, connections and keys bound per tenant, no shared secrets).
- Depends on: `build-agent-contracts`, `build-data-engine-relational`, `build-data-engine-documents-files`, `build-browser-engine`, `build-connector-framework`
- Run by the **Frontend Architect** (Agent Hub experience) with **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth
`docs/architecture/decisions/0002-agent-contracts-and-starter-agents.md` (accepted), sections 2.5, 2.6 and 6.

## Deliverables
1. **Templates mechanism:**
   - platform-shipped templates (agents, plus their starter tools) are listed in Agent Hub;
   - "Use template" **copies** one into the tenant catalog as a Draft (owner: copied per tenant, the tenant owns its versions and keys), then asks for connections, model alias and limits;
   - publish follows maker-checker;
   - a template shows Planned until the engines it needs are registered.
   - Moving definitions between tenants or environments is a separate topic: don't build it.
2. **Six templates,** each with instructions, input and output schemas in the ADR 0002 envelope, starter tools and sensible limits:

   | Template | Tools it starts with |
   |---|---|
   | Data Fetcher | data connection query and read |
   | Web Navigator | browser operations, Playwright |
   | Document Extractor | read artifact |
   | Classifier / Router | none |
   | Validator | optional data tools |
   | Summarizer / Reporter | none |

   Write the instructions as our own text. Use secure-text credential scopes for logins and never embed secrets.
3. **Example workflows,** importable as templates too: invoice intake, order reconciliation and support triage (ADR 0002 section 2.6), wired with explicit `needs_review` branches and approvals.
4. Help pages: "Start from a template", one page per agent, and the example workflows.

## Definition of done
- Tests:
  - template copy into a tenant;
  - tenant isolation;
  - no secrets in templates;
  - Planned until engines are present;
  - each template passes a contract test against a fake model (valid envelope, schema-valid result);
  - example workflows pass promotion checks.
- An end-to-end run of each example workflow against local fixtures: the test website, a test database and files. No public internet.
- Full suites pass; Security Engineer threat note and sign-off; QA review.

## Do not
- Do not build Mainframe Operator (needs a mainframe engine).
- Do not build tenant or environment migration.
- Do not change HITL approval forms (later owner discussion).

## Isolation
- Branch `feat/starter-agents`, worktree `C:\wt\starter`, database `AgentPlatformStarter`, ports 76xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
