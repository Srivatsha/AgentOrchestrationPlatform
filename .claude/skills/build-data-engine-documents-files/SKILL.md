---
name: build-data-engine-documents-files
description: Tier 10 — the MongoDB document engine, the tabular-file engine (CSV and Excel) and storage providers (upload, S3, Azure Blob) from ADR 0001, all read-only, with introspection, limits and audit.
---

# Build: Document and File Data Engines

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (customer data, file parsing, storage credentials).
- Depends on: `build-connector-framework` (artifact store, definitions, connections)
- Can run in parallel with `build-data-engine-relational` and `build-mcp-connector` if no files are shared.
- Run by the **Backend Architect**. Builders: **Backend Dev**, **Data Dev**. **Security Architect**, **Security Engineer**, **QA Engineer**.

## Source of truth
`docs/architecture/decisions/0001-connector-framework.md` (accepted), section 6 first.

## Deliverables
- **Plugs into the connection wizard** (`build-connection-wizard`, owner 2026-11-18): register this engine's Details form schema, Test behaviour and Discover provider; no separate connection screens.
1. **Document engine, provider `MongoDb`** (official driver, pinned):
   - operations: find (typed filter template, projection, sort, paging), approved aggregation pipeline (template with typed values only), describe collections (sampled schema);
   - read-only.
2. **Tabular-file engine:**
   - formats CSV (delimiter, header, encoding) and Excel xlsx (sheet, range, header row), through a pinned, well-maintained library;
   - operations: read sheet or file, infer columns, filter rows, select columns;
   - Parquet and JSON lines are later.
3. **Storage providers** (where files come from): `Upload` (files a user uploads into the artifact store), `S3`, `AzureBlob`. Operations: list and read; read-only. Excel or CSV on any provider works through the tabular engine.
4. **Introspection:** sampled collection schemas, sheet and column inference, proposed as a draft definition version.
5. **Limits and handling:**
   - the 1,000-record cap and `truncated`;
   - a maximum file size;
   - zip-bomb, formula and macro safety: Excel formulas read as values, macros never executed;
   - CSV injection is noted on export;
   - large results go to the artifact store.
6. **Audit and usage** as in the relational engine. Help pages.

## Definition of done
- Tests for MongoDB (Testcontainers when Docker runs; otherwise state the gap), CSV and xlsx fixtures (encodings, empty, huge, malicious), S3 against MinIO or a mock, and Azure Blob against Azurite or a mock.
- Tests for the cap, size limits, read-only refusal and tenant isolation.
- Threat model controls tested; Security Architect sign-off; full suites pass.

## Do not
- No write operations.
- No macro execution.
- No direct model access to files.

## Isolation
- Branch `feat/data-docs-files`, worktree `C:\wt\docf`, database `AgentPlatformDocf`, ports 81xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
