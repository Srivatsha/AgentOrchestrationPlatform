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
2. **Six templates,** each with instructions, input and output schemas in the ADR 0002 envelope, sensible limits, and a declared **minimum tool set**.

   **Owner decision, 2026-11-15:** bare-minimum agents get their **bare-minimum tools**, generated from the tenant's available connectors. Tools are **not** pre-created for every connector and operation combination. Each agent gets only the tools its job needs, never every tool the tenant has, because a smaller set costs fewer tokens and the model picks better.

   | Template | Minimum tools (generated from the chosen connections) |
   |---|---|
   | Data Fetcher | describe schema, plus read or query (approved query) on each chosen data connection: relational, document or file |
   | Web Navigator | browser: open, navigate, click, type into (secure text from a credential scope), get text, extract table, wait for element, screenshot |
   | Document Extractor | read artifact (generic, no connection) |
   | Classifier / Router | none (model only) |
   | Validator | none by default; optional read or query on one chosen data connection for reference data |
   | Summarizer / Reporter | none (model only) |

   Write the instructions as our own text. Use secure-text credential scopes for logins and never embed secrets.
2a. **Generate tools from a connection:**
   - **Offer:** creating or editing a connection offers "Generate tools" for its **Available** operations: Read operations preselected, Writes opt-in, Planned never offered.
   - **Content:** each tool's name, description and input schema come from the operation; the connection and credential scope are filled in.
   - **Publishing:** tools are created as **drafts**, with a **bulk publish** where Writes tools still need a second person.
   - **No duplicates:** an existing tool for the same operation and connection is reused, not duplicated.
2b. **Template wizard:**
   - **Steps:** "Use template" asks only for what the template's minimum tool set needs (for example, which data connections, or which website connection), then generates or reuses exactly those tools, attaches them to the agent draft, and shows everything for review and publish.
   - **Missing pieces:** if a required connection type or operation isn't Available yet, the wizard says which one and stops rather than creating a half-working agent.
   - **Generic tools** with no connection (read artifact) ship as tenant-level templates and are reused.
3. **Example workflows,** importable as templates too: invoice intake, order reconciliation and support triage (ADR 0002 section 2.6), wired with explicit `needs_review` branches and approvals.
4. Help pages: "Start from a template", one page per agent, and the example workflows.

## Definition of done
- Tests:
  - template copy into a tenant;
  - "Generate tools" offers only Available operations, preselects Read, never duplicates an existing tool for the same operation and connection, and creates drafts;
  - bulk publish keeps maker-checker for Writes tools;
  - each wizard attaches exactly the template's minimum tool set (no extra tools) and stops with a clear message when a needed connection or operation is missing;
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
