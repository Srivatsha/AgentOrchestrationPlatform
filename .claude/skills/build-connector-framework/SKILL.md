---
name: build-connector-framework
description: Tier 10 — connector definitions as versioned data (ADR 0001): manifest schema, tenant-level connectors and connections, maker-checker publish, OpenAPI and Postman import, manifest import and export, an Agent Hub builder, the artifact store (Local and S3) and the 1,000-record cap.
---

# Build: Connector Framework

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (tenant-defined endpoints and auth, credential scopes, artifact storage).
- Depends on: `build-connector-operations-catalog` (versioned operations as data, engine column, startup registration, Planned refusal), `build-library-console`, `build-credential-broker`
- Blocks: `build-data-engine-relational`, `build-data-engine-documents-files`, `build-mcp-connector`, `build-nl-data-query`
- Run by the **Backend Architect**. Builders: **Data Dev**, **Backend Dev**, **UI Dev**. **Security Architect** (threat model and sign-off), **Security Engineer**, **QA Engineer**.

## Source of truth
`docs/architecture/decisions/0001-connector-framework.md` (accepted 2026-11-14). Section 6 holds the owner decisions and overrides the rest. Spec §10 amendment of the same date.

## Deliverables
1. **Manifest schema and validator:**
   - a published JSON Schema for connector definitions: engine, provider, version, display, auth scheme (always a credential scope reference), connection parameters schema, operations (key, category, description, input and output schema, side effect, risk, engine-specific binding, paging, timeouts, limits), rate limits;
   - the validator rejects unknown engines or providers (only those registered at startup), literal secrets and Write operations (read-only first release; HTTP keeps its existing write methods only where the operations catalog already allows them, and the threat model decides).
2. **Definitions as data:** tenant-scoped definitions and versions (Draft → Published → Deprecated → Archived), published versions immutable (trigger), maker-checker publish (`connectors.manage`, `connectors.publish`, tenant Admin by default, seeded by migration). Tools pin a definition version, the way agents pin tools.
3. **Connections:** tenant-level instances of a definition (parameters plus a credential scope), available to every project; projects use them only through tools. "Test connection" runs as a short job in the execution zone (Runner), never in the Platform API.
4. **Import:** OpenAPI 3 and Postman v2.1 become an HTTP definition draft (operations, schemas, auth hint), for review before publish. Manifest import and export through the API (JSON), so definitions can live in Git and move between environments with promotion.
5. **Agent Hub builder:** create, edit, import, diff versions and publish definitions; manage connections; a tool editor that picks connection → operation.
6. **Artifact store:**
   - `IArtifactStore` with `Local` (folder) and `S3` (S3-compatible) backends chosen by configuration (`AzureBlob` later, no other code change);
   - paths scoped by tenant, project, run and step;
   - encryption at rest;
   - retention per tenant, deleted with the run;
   - S3 credentials from the Credential Broker;
   - a download route with project access checks;
   - vendor-neutral like telemetry: only the adapter references the AWS SDK.
7. **Result handling** for every engine:
   - a hard cap of **1,000 records per call** (connections and tools may set lower, never higher) with a `truncated` flag;
   - results larger than the sample threshold (about 50 rows or 64 KB) go to the artifact store;
   - the model gets columns and types, row count, a sample and an artifact reference;
   - a "read artifact" tool and a step input binding let later steps read the full file.
8. Help pages (connectors, connections, import, results); spec §10 and §21 updated with any detail decided here.

## Definition of done
- **Real-database tests:**
  - immutability and maker-checker;
  - tenant isolation of definitions, connections and artifacts;
  - refused unknown engine and literal secret;
  - OpenAPI and Postman import fixtures;
  - cap and truncation;
  - artifact write, read and retention delete;
  - test connection running in the execution zone.
- Threat model controls each have a test; Security Architect sign-off; QA review.
- Full backend and Console suites pass; `npm run build`.

## Do not
- Do not build the relational, document, file or MCP engines (their own chunks).
- Do not allow project-scoped connectors, write operations to data sources, or an on-premises gateway (owner decisions).
- Do not let the model read the artifact store directly or see full large results.

## Isolation
- Branch `feat/connector-framework`, worktree `C:\wt\cfw`, database `AgentPlatformCfw`, ports 83xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground, one at a time. Status docs not edited on the branch.
