---
name: build-data-engine-relational
description: Tier 10 — the relational database engine (ADR 0001) with SQL Server, PostgreSQL and Oracle providers: read-only parameterised approved queries, schema introspection that proposes read operations, test connection from the execution zone, limits and audit.
---

# Build: Relational Data Engine

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (customer databases, query injection, data exposure).
- Depends on: `build-connector-framework`
- Can run in parallel with `build-data-engine-documents-files` and `build-mcp-connector` if no files are shared.
- Run by the **Backend Architect**. Builders: **Backend Dev**, **Data Dev**. **Security Architect**, **Security Engineer**, **QA Engineer**.

## Source of truth
`docs/architecture/decisions/0001-connector-framework.md` (accepted), section 6 first.

## Deliverables
- **Plugs into the connection wizard** (`build-connection-wizard`, owner 2026-11-18): register this engine's Details form schema, Test behaviour and Discover provider; no separate connection screens.
1. **Engine** `Relational` registered at Runner start, with **providers** `SqlServer` (Microsoft.Data.SqlClient), `PostgreSql` (Npgsql) and `Oracle` (Oracle.ManagedDataAccess.Core). Exact pinned package versions; only the provider adapters reference the drivers.
2. **Operations:**
   - **approved query:** a SQL template whose values are always bound parameters, typed by the operation's input schema;
   - **read table or view:** selected columns, typed filters, order and paging;
   - **describe schema.**

   Read-only only: the validator refuses anything that isn't a single read statement, and the connection is expected to use a read-only login (documented, with a warning when the test connection detects write rights).
3. **Introspection:** list schemas, tables and views with columns and types through the connection, and propose read operations as a draft definition version for review. It runs in the execution zone.
4. **Limits:**
   - the 1,000-record cap and `truncated` flag;
   - command timeout;
   - maximum bytes;
   - large results to the artifact store, with a summary to the model (framework behaviour).
5. **Audit and usage:** each call records connector, version, operation, connection, project, user, rows, bytes and duration. Never the bound values of parameters marked sensitive.
6. Help page: connecting a database, introspection, approved queries.

## Definition of done
- Integration tests against real **SQL Server** (`.\SRI`, a test database).
- Testcontainers-style tests for **PostgreSQL** and **Oracle** when Docker is running. If Docker can't run, provider contract tests with the driver, and the gap stated in the report; never claimed as tested.
- Tests for:
  - parameter binding (an injection attempt stays a value);
  - multi-statement and write refusal;
  - the cap and truncation;
  - timeout;
  - introspection output;
  - tenant isolation of connections.
- Threat model controls tested; Security Architect sign-off; full suites pass.

## Do not
- Do not run free-form model-written SQL (that is `build-nl-data-query`, last stage).
- Do not add write operations.
- Do not connect from the Platform API.

## Isolation
- Branch `feat/data-relational`, worktree `C:\wt\rel`, database `AgentPlatformRel`, ports 82xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
