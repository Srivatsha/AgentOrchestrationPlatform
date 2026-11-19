# Relational engine: owner scope and build constraints (`build-data-engine-relational`)

<!-- File: relational-engine-scope.md. The binding owner scope of 2026-11-19 for the Relational data engine (SQL Server provider only)
     and the build constraints every specialist on branch feat/data-relational follows. It narrows the chunk brief
     (.claude/skills/build-data-engine-relational/SKILL.md, which still lists PostgreSQL and Oracle): where the two differ, this file
     wins. Security controls live in docs/architecture/threat-models/relational-engine.md. -->

- **Recorded:** 2026-11-19, from the owner's scope for this chunk, by the Security Engineer (relational) during the threat-model phase.
- **Read with:** ADR 0001 (section 6 binding), `docs/architecture/threat-models/connector-framework.md` (C1-C52, inherited),
  `docs/architecture/threat-models/relational-engine.md` (R1-R49, E1-E7).

## Owner scope, 2026-11-19 (binding)

Motive: the AP invoice exceptions milestone. Its Validator agent looks up purchase orders and goods receipts in the lab ERP database.

1. **SQL Server only.** Provider `SqlServer` on Microsoft.Data.SqlClient 5.2.2. The provider seam lives in Application so Npgsql and
   Oracle can plug in later. No other driver packages now.
2. **Operations and read-only rules.**
   - Operations: (a) approved parameterised queries, (b) read table or view with typed filters, (c) describe schema, against a
     tenant-level connection, run by published tools in the Agent Runner (execution zone).
   - Read-only: a validator refuses anything but a single read statement.
   - Test connection warns when the login can write.
   - Introspection proposes read operations as a DRAFT definition version for review.
   - Limits: the 1,000-record cap with a `truncated` flag, a command timeout, maximum bytes, large results to the artifact store.
   - Audit and usage records: connector, version, operation, connection, project, user, rows, bytes, duration. They NEVER contain
     bound values of parameters marked sensitive.
   - The shared `IAuditWriter` is not on master yet: use a local `IRelationalUsageRecorder` seam with structured NLog today, and list
     the audit actions for `build-platform-audit` (threat model section 10).
3. **Login through ONE Application interface, `IDatabaseLoginSource`** (tenant + connection id -> login).
   - `build-connector-credentials` (a parallel chunk) will deliver SQL logins through the Broker (`auth.placement = database-login`).
     THIS chunk implements none of that.
   - The only implementation here: Windows integrated security, Development only, refused outside Development, no password anywhere.
   - The login type must be able to carry a password later without ever logging or serialising it.
4. **The connection wizard is not built.** The engine exposes its Details form schema (server, port, database, encrypt,
   trust-server-certificate policy, read intent), its Test behaviour and its Discover provider as interfaces the wizard picks up later.
5. **Demo-lab proof** against a throwaway `DemoLabErpTest_Rel` database.
6. **Validator approach** (the Security Engineer was asked to challenge it; the outcome is threat model section 6.1, accepted with
   conditions): a hand-built, conservative, fail-closed tokenizer plus allow-list behind an interface, no third-party SQL parser (owner
   policy: minimise hard-to-replace third-party libraries).
   - Accepts a single statement starting `SELECT`, or `WITH ... SELECT`.
   - Strips or understands comments, string literals, bracketed and quoted identifiers (threat model decision: comments are refused).
   - Refuses: `;` followed by anything, `GO`, EXEC/EXECUTE, INTO, WAITFOR, OPENROWSET/OPENQUERY/OPENDATASOURCE, BULK, `xp_`/`sp_`
     procedures, DECLARE/SET, USE, DBCC, BACKUP, ALTER/DROP/CREATE/INSERT/UPDATE/DELETE/MERGE/TRUNCATE/GRANT, dynamic SQL, CTEs
     containing writes, table hints such as XLOCK/HOLDLOCK/UPDLOCK, SELECT on system objects, linked-server four-part names.
   - Defence in depth beyond the validator: the read-only login (documented); parameters bound with explicit `SqlDbType` from the input
     schema (never concatenated); identifiers for read-table validated against introspected metadata and quoted; command timeout; row
     and byte caps enforced while streaming (the reader never materialises more than cap+1 rows); the connection opened with
     `ApplicationIntent` and encrypt settings; a connection never reused across tenants; the Platform API never connects.
7. **Tenant isolation of connections.** Tenant and connection id come only from the run context, never from model arguments. A
   connection of another tenant resolves to the same not-found as a missing one.

## Build constraints

- **Projects.** The engine lives in its own projects: `src/RelationalEngine/AgentPlatform.RelationalEngine.Domain`,
  `.Application`, `.Infrastructure`, plus `AgentPlatform.RelationalEngine.SqlServer` (the adapter, and the ONLY project in the engine
  that references Microsoft.Data.SqlClient). Tests in `tests/AgentPlatform.RelationalEngine.Tests` (links `tests/Shared/TestDatabase.cs`).
- **Shared-runtime edits are minimal and additive.** Allowed: one clause in `ConnectorOperationRule.HasRuntime`, the dispatch lines that
  route a relational tool to the engine, and at most ONE registration line per host composition file. Each shared edit is logged with
  file, line and exact text in `docs/architecture/relational-engine-shared-edits.md`.
- **Connection details in a NEW table** keyed by tenant + connection (and, per threat model R29/E1, bound to the connection revision),
  not by altering `connectors.Connections` (`build-connector-credentials` changes that table).
- **Migration:** the next free number at finish (expect `0051`), named `Connectors_RelationalConnectionDetails`.
- **Never touch:** the `DemoLabErp` database, the `demolab_reader` login, `AgentPlatformDev`, `AgentPlatformOwnerTest`, ports 5000,
  5174, 8443, 6200, 66xx and 8934. Never push or merge; never touch the owner's main folder.
- **Demo-lab proof:** a throwaway `DemoLabErpTest_Rel` database with `DEMOLAB_READER_LOGIN=demolab_reader_rel` and a password generated
  into `DEMOLAB_READER_PASSWORD`; `DEMOLAB_ROOT` inside `C:\wt\rel`; the database and its logins are dropped at the end. The SQL-login
  source that reads these variables exists only in the test project (threat model R35).
- **General:** follow `CLAUDE.md` and `.claude/agent-working-rules.md`; every migration-tool run passes `--connection-string`; status docs
  are not edited on the branch.
