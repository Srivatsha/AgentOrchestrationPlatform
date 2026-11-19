# ADR 0001: Connector framework, engines in code and connectors as data

<!-- File: 0001-connector-framework.md. Architecture decision record for how Swyft connects agents and workflows to
     external systems and data sources. Status: Proposed, awaiting owner review. When accepted, spec §21 (agents and
     tools) and the connector section are amended, and the chunks listed under "Delivery plan" are written. -->

- **Status:** **Accepted** (owner, 2026-11-14). Owner decisions are in section 6 and override anything earlier in this record.
- **Decision owner:** product owner
- **Replaces:** the Tier 12 placeholder `build-connector-expansion` ("one target type per chunk")
- **Related:** `build-connector-operations-catalog` (in progress; becomes the foundation), `build-network-boundaries` (egress proxy), `build-knowledge-store` (document search, Tier 12), spec §9 (LLM Gateway), §21 (agents and tools)

## 1. Context

**How connectors work today:**
- A connector is a C# class (`IToolConnector`) compiled into the Agent Runner and registered in code.
- Only the HTTP/REST connector exists.
- The catalog tables (`connectors.ConnectorRegistry`, `connectors.ConnectorCapabilities`) are filled by a dev seed.
- A tool is one use of a connector, pinned by version.

**What the owner raised (2026-11-14):**
- **Scaling:** code-only connectors don't scale. Every new operation, property or connector would need a platform release.
- **Data sources:** users will build agents that fetch data from many kinds of sources, and SQL is only one of them:
  - relational databases: SQL Server, PostgreSQL, Oracle, MySQL;
  - document databases: MongoDB;
  - files: Excel and CSV;
  - SaaS APIs and internal systems.

**How mature products solve this:** they separate a small set of **runtime engines** (code) from **connector definitions** (data):

| Product | How a connector is defined |
|---|---|
| Microsoft Power Automate | custom connectors imported from OpenAPI or Postman, edited in a wizard, plus on-premises data gateways |
| UiPath Integration Service | Connector Builder over an API definition |
| Zapier | visual builder, or a JSON definition pushed with their CLI |
| Airbyte | low-code YAML manifests run by one shared engine; containers only for unusual sources |
| n8n | declarative JSON nodes, with code nodes for exceptions |
| Model Context Protocol (MCP) | independently run tool servers that publish their tools and schemas; agent platforms discover them at runtime |

## 2. Decision

### 2.1 Four concepts

| Concept | What it is | Changes need a release? |
|---|---|---|
| **Engine** | Code that speaks one protocol family (HTTP, relational SQL, document database, tabular files, object storage, MCP, browser, mainframe). Few, stable, shipped with the platform. | Yes, but rare |
| **Provider** | A driver inside an engine for one product, such as SQL Server, PostgreSQL or Oracle inside the relational engine. A small adapter around the vendor's driver package. | Yes, small |
| **Connector definition** | **Data**: which engine and provider, auth scheme, connection parameters, operations with input and output schemas, paging, limits, side effects, risk. Versioned, reviewed and published like tools. | **No** |
| **Connection** | One configured instance of a connector for a tenant or project: host, database, region, and a **credential scope** in the Credential Broker (never a secret in the definition). | No |

A **tool** stays what it is today: one operation of a connector definition, with defaults and a connection, pinned by version. Agents pin tool versions (spec §21). A new operation, property or connector on an existing engine is a definition change: reviewed, published and available immediately, with no deploy.

### 2.2 Engines and providers

| Engine | Providers (first wave in bold) | Typical operations |
|---|---|---|
| HTTP / REST | **generic**, with OpenAPI and Postman import; GraphQL later | call an endpoint, paged list, upload |
| Relational database | **SQL Server**, **PostgreSQL**, **Oracle**, MySQL or MariaDB; Snowflake and others later; ODBC as a generic fallback | run an approved query, read table or view with filters, describe schema; writes only when explicitly allowed |
| Document database | **MongoDB**; Azure Cosmos DB later | find with filter and projection, aggregate (approved pipelines), describe collections |
| Tabular files | **CSV**, **Excel (xlsx)**; Parquet and JSON lines later | read sheet or range, infer columns, filter rows, row limits |
| File and object storage (a source for tabular files and documents) | **local upload**, **Amazon S3**, **Azure Blob**, SharePoint/OneDrive later | list, read, write (if allowed) |
| MCP client | any MCP server (remote or self-hosted) | whatever tools the server publishes, synced as operations |
| Browser automation (later) | Chromium-based | the operation set in `build-connector-operations-catalog` (click, type into, extract table and so on) |
| Mainframe (deferred (owner, 2026-11-15): no mainframe available to validate against) | TN3270 | connect, send keys, read field, wait for text |

**Rules:**
- Excel and CSV are formats, so the tabular-file engine reads them from any storage provider. Adding SharePoint as storage makes Excel-on-SharePoint work without a new connector.
- A new database vendor needs only a provider adapter, not a new engine.
- An ODBC provider covers rarer databases until a dedicated provider exists.

### 2.3 Connector definitions

**Format:** a JSON (or YAML) manifest validated against a published schema. It holds:
- engine and provider;
- version;
- display name, icon and description;
- auth scheme (none, API key, OAuth2 client or authorization code, basic, database login, IAM role), always resolved through the Credential Broker;
- connection parameters with their own schema;
- operations: key, category, description, input and output JSON Schema, side effect (Read or Write), risk (Normal or High), engine-specific binding (HTTP method and path template, SQL template, Mongo filter template), paging, timeouts, row and size limits;
- rate limits.

**Lifecycle:** Draft → Published → Deprecated → Archived, with the same rules as tools:
- maker-checker publish;
- published versions are immutable;
- tools pin a definition version.

**Scope (owner decision, 2026-11-14):**
- Connector definitions are created **at tenant level only** and are available to every project in that tenant. There are no project-scoped connectors.
- Engines may ship built-in starter definitions (for example generic HTTP), which a tenant copies into its own catalog and publishes.
- Connections are also tenant level; projects use them through tools.
- New permissions: `connectors.manage` and `connectors.publish` (tenant Admin by default).

**Ways to create a definition:**
1. **Import:** an OpenAPI 3 or Postman collection becomes HTTP operations. Review, trim, publish.
2. **Introspect:** point a connection at a database. The engine lists tables, views or collections, and generates read operations with schemas. File sources infer columns.
3. **MCP sync:** register an MCP server. Its published tools become operations, and changes appear as a new draft version to review, never auto-published.
4. **Builder:** edit a definition in Agent Hub (a form plus a JSON view).
5. **Manifest file:** import or export through the API, so definitions can live in Git and move between environments with promotion.

**Registration** (`build-connector-operations-catalog`):
- Engines and providers register themselves at Runner start.
- A definition can only be published for an engine and provider that the running platform has.
- Anything else stays Planned and is refused at save, publish, promotion and run.

### 2.4 Data-fetcher agents (the target experience)

1. **Connect:** an admin creates a **connection** for each source, such as Postgres "Sales DB", MongoDB "Events", SharePoint "Finance files" and Salesforce (OpenAPI import), each with a credential scope.
2. **Define operations:** introspection proposes read operations, such as `list_orders(from, to, region)` on a view and `find_events(type, since)`. The author keeps what is needed and publishes.
3. **Make tools:** each operation becomes a tool with defaults and limits.
4. **Build the agent:** one agent pins those tools. It decides which sources to query and merges the results. Its output goes to the next workflow step, a queue or a file.
5. **Run safely:** the platform enforces the guardrails in 2.5 on every call.

**Free-form questions over data** ("ask the database anything"):
- These use a guarded **natural language to query** operation:
  - it is generated by the model;
  - it runs only on a read-only login;
  - it is validated as a single read statement;
  - it has row, time and cost limits;
  - it is logged.
- This is **off by default**, and enabled per connection by an admin.
- Approved, parameterised queries are the default.

Document and knowledge search (RAG over files and pages) is the separate `build-knowledge-store` decision. It can use the same storage connectors as sources.

### 2.5 Guardrails (apply to every engine)

**Credentials and access:**
- Credentials only through the Credential Broker. Definitions and tools hold a credential scope name, never a secret.
- Least privilege by default:
  - read-only database logins;
  - Read side effect unless a Write operation is explicitly defined and approved;
  - High-risk operations need an Admin to publish.

**Query safety:**
- Parameterised queries only.
- Template values are bound as parameters, never concatenated.
- Mongo filters are built from templates with typed values.

**Limits:** maximum rows, bytes, execution time and pages per call, plus per-run totals (ties to the run-wide tool-call limit gap noted in Agent Hub).

**Network:** all external traffic goes through the egress proxy and the tenant's allowed-host list (`build-network-boundaries`). Database hosts are allowed per connection.

**Data handling:**
- Results are redacted in step details.
- Large results go to the run artifact store instead of the model context, with only a summary or sample sent to the model.
- Personal data fields can be masked by definition.

**Audit and usage:**
- Each call records connector, version, operation, connection, project, user, rows and bytes.
- Definition changes are audited.

**On-premises sources:** a data source inside a customer network needs an **on-premises gateway** agent (outbound-only connection, like Power BI or Power Automate gateways). That is a later chunk and an open question below.

### 2.6 Execution placement

**Engines run in the Agent Runner (execution zone).** The Platform API never connects to customer data sources, except:
- introspection;
- the "test connection" button.

Those two go through the same engine via a short-lived job in the execution zone, so the network rule "the control plane does not call in" holds.

**MCP servers:**
- **Remote:** reached through the egress proxy.
- **Self-hosted by a tenant:** behind the on-premises gateway.

## 3. Consequences

**Benefits:**
- New SaaS APIs, new tables and new operations need no release.
- Tenants can add their own connectors safely.
- One review, versioning and pinning model across connectors, tools and agents.
- The data-fetcher scenario works across relational, document, file and API sources.

**Costs:**
- A manifest schema and validator.
- An engine per protocol family.
- Provider adapters per database vendor, with their driver packages. Oracle's driver is larger, and MongoDB uses the official driver.
- An import and introspection UI.
- More security surface: tenant-defined endpoints and queries. Mitigated by the guardrails, maker-checker publishing and the egress proxy.

**Changes to current plans:**
- `build-connector-operations-catalog` continues; its versioned operations data model with an engine column is the foundation.
- `build-connector-expansion` (Tier 12) is replaced by the chunks below.
- Browser becomes an engine in a later wave (`build-browser-engine`, Playwright). Mainframe is deferred (owner, 2026-11-15): no mainframe available to validate against.

## 4. Delivery plan (proposed chunks, in order)

1. `build-connector-operations-catalog` (running): versioned operations as data, engine column, startup registration, Planned refusal, node type reference.
2. **`build-connector-framework`:**
   - manifest schema and validator;
   - definitions with versions and maker-checker publish;
   - connections with credential scopes;
   - tenant-level scope (all projects) with `connectors.manage` and `connectors.publish`;
   - read-only operations only in the first release;
   - OpenAPI and Postman import for the HTTP engine;
   - manifest import and export;
   - Agent Hub builder.

   Security depth: full threat model.
3. **`build-data-engine-relational`:**
   - relational engine with SQL Server, PostgreSQL and Oracle providers (MySQL and ODBC next);
   - introspection and approved, parameterised queries;
   - limits and audit;
   - test connection from the execution zone.

   Full threat model.
4. **`build-data-engine-documents-files`:**
   - MongoDB engine;
   - tabular-file engine (CSV and Excel);
   - storage providers (upload, S3, Azure Blob).

   Full threat model.
5. **`build-mcp-connector`:** MCP client engine, server registration and tool sync as draft versions, transport through the egress proxy. Full threat model.
6. **Later:**
   - guarded natural-language-to-query;
   - on-premises gateway;
   - SharePoint and OneDrive;
   - browser engine;
   - mainframe engine (deferred (owner, 2026-11-15): no mainframe available to validate against);
   - GraphQL;
   - Snowflake.

Chunks 3 to 5 can run in parallel after chunk 2. `build-network-boundaries` stays last (owner decision): enterprise deployments come with their own default network policies, and the platform's app-level controls apply in the meantime (outbound host allow-list, private-address blocking, Credential Broker).

## 5. Open questions for the owner

1. **Tenant custom connectors:** allowed from the start, or platform-curated only at first?
2. **Natural language to query:** in scope at all? If yes, which tier?
3. **First database vendors:** SQL Server, PostgreSQL and Oracle proposed. Add MySQL or Snowflake to the first wave?
4. **Write operations to data sources** (insert or update): allowed with Admin publish, or read-only for the first release?
5. **On-premises data:** needed early (gateway chunk), or cloud-reachable sources only at first?
6. **Network order:** move `build-network-boundaries` ahead of the connector framework, given tenant-defined endpoints?
7. **Large results:** store in a run artifact store (needs the knowledge store's object storage decision), or cap results and return summaries only for now?

## 6. Owner decisions (2026-11-14)

1. **Scope:** connectors are added at tenant level, for all projects to consume, and that is the only level allowed.
2. **Read-only:** data sources are read-only in the first release, with no insert, update or delete operations.
3. **On-premises gateway:** not needed. Data sources must be directly reachable from where the platform runs. No gateway chunk.
4. **Network order:** `build-network-boundaries` stays last, because enterprise deployments bring their own default network policies.
5. **Natural language to query:** in scope as the very last stage, after every engine chunk.
6. **First database vendors:** SQL Server, PostgreSQL and Oracle.
7. **Large results:** every data operation returns **at most 1,000 records per call** (a hard cap; a connection or tool may set a lower one, never a higher one), with a `truncated` flag when more exist. Within that cap, a result larger than a small sample (about 50 rows or 64 KB) is written to the **artifact store** and the model receives a summary: columns and types, row count, a sample and a reference. Later steps read the stored file by reference.
8. **Artifact store:** one platform interface with the backend chosen by configuration: `Local` (a folder; dev and tests) and `S3` (any S3-compatible store; production) now, `AzureBlob` later. Paths are scoped by tenant, project, run and step. Files are encrypted at rest, deleted with the run's retention (per tenant), read and written only by the platform, and S3 credentials come from the Credential Broker. Built in `build-connector-framework`.

## Addendum: connector credentials (2026-11-18)

Status: built in `build-connector-credentials` on branch `feat/connector-credentials`, not yet merged. Full record: `docs/architecture/threat-model-connector-credentials.md`; operator guide: `docs/secrets.md` ("Connector credentials (Broker)"); audit: `docs/audit.md`.

- **E1 closed (tenant-bound scopes).** A credential scope is always resolved as (tenant, target, scope). The Broker takes the tenant from the validated service token, compares it with the run's tenant first, and names the vault item with it: dynamic role `t<tenant 32 hex>_<target>_<scope>`, static secret `credentials/<tenant>/<target>/<scope>`. One scope-name rule everywhere (ASCII letters, digits, inner hyphens, 1 to 40). Two tenants with the same scope name never share a credential (CC-14, CC-15).
- **E2 closed (secrets reach connector calls).** The Runner leases the secret from the Credential Broker at call time (run-scoped lease, revoked at step end, reaped past expiry) and the HttpApi engine places it on the wire. The Broker authenticates every caller app to app (signed Runner assertion, Broker audience, `svc.credentials.lease`, `.revoke`, `.probe`) and records every lease in `security.CredentialLeases` before it answers. A credentialed Test connection uses a separate run-less probe lease, granted only for an Active revision.
- **Placement contract.** A manifest states only the placement; the secret fields are fixed: `apiKey` header or query reads `apiKey` (or `value`), `bearer` reads `token`, `basic` reads `username` and `password`. `databaseLogin` (`username`, `password`) is defined for a future relational engine and is refused by the HTTP engine (`PLACEMENT_NOT_SUPPORTED`), as is `oauth2ClientCredentials`. The secret is never in a definition, tool, connection, run input, log, span, audit row or step output.
- **N1 closed (fixed parameters).** A fixed parameter on the credential's own name (case-insensitive; `Authorization` for basic and bearer) is refused at tool definition and again at run time; the credential always wins on the wire.
- **Limits carried forward:** static vaults deliver a standing secret (CC-F06); the HTTP engine scrubs only values of 6 or more characters; the `database-login` placement waits for a relational engine.
