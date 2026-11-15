---
name: build-nl-data-query
description: Tier 11 — guarded natural-language-to-query over relational and document connections (ADR 0001, owner - last stage): the model writes one read statement, which is validated and run on a read-only login with row, time and cost limits; off by default and enabled per connection by an Admin.
---

# Build: Natural-Language Data Query

## Tier & dependencies
- Tier: 11
- **Order (owner, 2026-11-14): last stage of the connector work**, after every engine chunk; before `build-network-boundaries`.
- Security depth: **full threat model** (model-written queries against customer data).
- Depends on: `build-data-engine-relational`, `build-data-engine-documents-files`
- Run by the **Security Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**.

## Source of truth
`docs/architecture/decisions/0001-connector-framework.md` (accepted), sections 2.4 and 6.

## Deliverables
1. **Operation "ask in natural language"** on relational and MongoDB connections. Off by default; a tenant Admin enables it per connection and chooses which schemas, tables or collections it may see.
2. **Generation:**
   - the model (through the LLM Gateway, the project's key and usage recorded) receives only the allowed schema description and the question;
   - it returns one query: SQL for the provider's dialect, or a Mongo find or aggregation.
3. **Validation before running:**
   - parse it;
   - exactly one read statement;
   - only allowed objects;
   - no functions or procedures with side effects;
   - row limit injected;
   - timeout.

   A refusal returns the reason to the agent.
4. **Execution** on the connection's read-only login, with the 1,000-record cap, the artifact store for large results, and cost and time limits per call and per run.
5. **Audit:** the question, the generated query, the validation result, rows and duration, all recorded and visible in step details (redacted).
6. Help page and spec amendment.

## Definition of done
- Tests: generation with a fake model, validator refusal cases (multiple statements, writes, disallowed tables, dangerous functions, comment tricks), dialect differences for SQL Server, PostgreSQL and Oracle, Mongo validation, limits, audit, and off-by-default.
- Threat model controls tested; Security Architect sign-off; full suites pass.

## Do not
- Never run a query that failed validation.
- Never use a login with write rights.
- Never send data rows to the model to generate the query (schema only).

## Isolation
- Branch `feat/nl-data-query`, worktree `C:\wt\nlq`, database `AgentPlatformNlq`, ports 79xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
