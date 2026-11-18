# Threat model: connector framework (`build-connector-framework`)

<!-- File: connector-framework.md. Full threat model for the connector framework chunk (ADR 0001, Tier 10): tenant-defined
     connector definitions and connections, OpenAPI/Postman/manifest import, definition-backed tools, the HTTP engine's
     definition path, result shaping with the 1,000-record cap, the artifact store (Local and S3), read_artifact, the
     artifact download route, connection tests in the execution zone and retention purge. Written by the Security
     Architect before any code exists. Builders implement from section 6 (design decisions) and section 7 (controls);
     every control names the test that proves it. Section 8 lists findings that are spec-level, not implementation-level,
     and are escalated to the owner. Source of truth for anything not stated here: ADR 0001 section 6 (owner decisions). -->

- **Status:** final for build, 2026-11-15. Changes to a control after build starts go back through the Security Architect.
- **Inputs read:** `.claude/skills/build-connector-framework/SKILL.md`; ADR 0001 (section 6 binding); spec §10 amendment, §11, §21;
  `docs/network-isolation-design.md`; `docs/platform-status.md`; `HttpApiConnector`, `OutboundUrlAllowlistPolicy`,
  `PrivateNetworkClassifier`, `AgentToolkitServiceCollectionExtensions`, `HttpApiSessionProvider`, `PinnedToolBinding`,
  `HttpApiToolMapper`, `ToolArgumentValidator`, `SecretLikeContent`, `MakerCheckerRule`, `ConnectorOperationRule`,
  Credential Broker `CredentialLease`, `PolicyEvaluatorService`, `VaultHttpSecretBackend`; migrations 0003, 0004, 0008, 0011,
  0029, 0033, 0034, 0041, 0044.
- **Words:** MUST and MUST NOT are requirements. "Refused" means nothing is executed, nothing is written, and a stable error code is
  returned. "Same 404" means the response for a foreign-tenant or unreachable id is byte-identical to the one for a random id.

## 1. Scope

In scope (everything this chunk builds):
1. Connector definitions and versions (`connectors.ConnectorDefinitions`, `connectors.ConnectorDefinitionVersions`), the manifest
   schema and the one shared validator, maker-checker publish, deprecate and archive.
2. Connections and connection revisions (amended design, section 6 D4), and connection tests run by the Runner.
3. Import: OpenAPI 3 (JSON, YAML), Postman v2.1, platform manifest JSON; manifest export.
4. Definition-backed tools (`agents.ToolVersions` new columns), their draft save, publish and promotion checks.
5. The HTTP engine's definition path in the Runner (new code beside the legacy `request` path, which is unchanged).
6. Engine-neutral result shaping: cap, `truncated`, sample, summary, artifact write.
7. The artifact store (`AgentPlatform.Artifacts.*`), encryption, metadata, retention purge, `read_artifact`, the `artifactRef`
   step input binding, and `GET /api/v1/artifacts/{id}/content`.
8. Catalog follow-ups N3 (demote undeclared Builtin operations) and N9 (database-level write separation, as far as feasible now).

Out of scope (other chunks; must not be built here): relational, document, file and MCP engines; introspection; natural language to
query; write operations to any data source; project-scoped connectors; on-premises gateway; the egress proxy and per-tenant
host lists (`build-network-boundaries`); a Credential Broker change to return secret material (see section 8, E2).

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| A1 | Credentials behind credential scopes (Vault roles, future API keys) | A connection names a scope; a wrong scope or a redirected host leaks or misuses it |
| A2 | Data returned by external systems (records, samples, artifacts) | Customer business data, often personal data; the largest confidentiality exposure in this chunk |
| A3 | Artifact encryption keys (KEKs) and per-artifact data keys | Whoever holds a KEK and the bucket reads every artifact |
| A4 | S3 access (the bucket, its credentials or workload identity) | Write access can plant or delete artifacts; read access exposes ciphertext and metadata |
| A5 | Definition and connection integrity (endpoints, paths, scopes, base URLs) | Changing one silently redirects every pinned tool: the confused-deputy asset |
| A6 | Maker-checker and pinning guarantees | "A reviewer approved exactly this" is the control that makes tenant-defined endpoints acceptable |
| A7 | Tenant and project isolation of definitions, connections, tools, runs and artifacts | Multi-tenant platform; a crossing is a reportable breach |
| A8 | Runner and Platform API availability | Import parsing, paging, test-connection loops and large results are cheap ways to exhaust them |
| A9 | The execution-zone boundary (Platform API never calls data sources or the Broker) | The platform's top blast-radius control (network isolation design) |
| A10 | Logs, traces, DTF history and step details | They persist and are widely readable; a secret or full record set written there escapes every other control |

## 3. Actors

| Actor | Trust | Notes |
|---|---|---|
| Tenant Admin (`connectors.manage`, `connectors.publish`, `personas.manage`) | Trusted within the tenant, not trusted alone | Maker-checker exists because one Admin acting alone must not redirect credentials or data |
| Author / Project Owner (`tools.manage`) | Trusted within their projects | Can build tools over any tenant connection (owner decision: connections are tenant-wide) |
| Approver (`tools.publish`) | Checker | Second person for tools with a credential scope |
| Viewer (`agents.view`, `runs.view`) | Read only | Reads definitions and connections (no secrets in them by construction) |
| Member of another tenant | Hostile to this tenant | Every id they send is treated as unknown |
| The model (LLM) | Untrusted output | Fills declared parameters only; may be prompt-injected by data it reads |
| External endpoint owner | Untrusted | Controls response bodies, headers, redirects, paging links, DNS of its own host, and the content of OpenAPI/Postman files it publishes |
| Compromised Platform API process | Assumed possible | Must not be able to call data sources or the Broker, or write the catalog or Runner-owned results (N9) |
| Compromised Runner process | Assumed possible | Must not be able to publish definitions or activate connection revisions |
| Platform operator | Trusted | Owns configuration: host allow-list, KEKs, S3 identity, allowed credential scopes |

## 4. Trust boundaries and zones

```
 [Browser / Console] --(TB1: public ingress, /api/v1, user token)--> [Platform API, web zone]
                                                                        |  (TB2: SQL, app_role + platform_api_restrictions)
                                                                        v
 [Runner, execution zone] --(TB2: SQL, app_role + runner_restrictions)--> [SQL Server: connectors, agents, artifacts, execution, dt]
     |  \--(TB3: 8443, service network policy)--> [Credential Broker, isolated]
     |---(TB4: egress, allow-list + private-address block + ConnectCallback)--> [External endpoints]
     |---(TB5: artifact backend: Local folder or S3 API)--> [Artifact backend]
 [Platform API] --(TB5r: artifact backend, READ ONLY principal)--> [Artifact backend]
 [Model provider] <--(TB6: LLM Gateway, existing)-- [Runner]
```

| Boundary | What crosses | Rule this chunk depends on |
|---|---|---|
| TB1 | Manifests, imports, connection edits, test requests, download requests | Tenant, user and permissions only from the validated token and personas; never from the body |
| TB2 | All persistent state | SQL triggers repeat every integrity rule; DENYs per host role where feasible (C40) |
| TB3 | Run-scoped lease requests | Only the Runner; the lease returns metadata, never secret material (today) |
| TB4 | HTTP requests built from manifest + connection + model arguments | Host comes only from the connection's active revision; allow-list, private-address block and port list apply at connect time |
| TB5 | Ciphertext only | Platform encrypts before any backend write; keys are built only from validated GUIDs |
| TB5r | Ciphertext reads by the download route | Read-only principal; no list, put or delete |
| TB6 | Tool results (samples, summaries) | Tool results are data in `tool` messages, never system text (existing §21 rule) |

The Platform API never opens a socket to a data source or to the Broker in any flow of this chunk (C27).

## 5. Data flows and threats (STRIDE)

Each threat names the control(s) in section 7 that close it. "Residual" is what remains after the controls.

### F1. Author, import and publish a definition
Console -> Platform API: create definition, save draft (manifest JSON), import (OpenAPI/Postman/manifest file), diff, publish with
If-Match, deprecate, archive. Platform API -> SQL.

| STRIDE | Threat | Controls |
|---|---|---|
| S | Caller sets `authoredBy`, `tenantId` or `publishedBy` in the body or manifest | C1, C6 |
| T | Published manifest edited afterwards (service bug or direct SQL as app_role) | C3 |
| T | Status moved backwards (Archived -> Published) to revive a killed definition | C3 |
| E | Author publishes own definition (maker-checker bypass), incl. by editing after review, by importing, or by racing two publishes | C4, C5 |
| E | A reviewer approves version N while the author saves new content; reviewer publishes unreviewed content | C5 (If-Match after lock) |
| T/E | Manifest declares an unknown engine/provider so it "registers" a new runtime, or a Write operation, or POST | C7, C8 |
| I | Literal secret in the manifest (auth block, header values, parameter defaults, examples, descriptions) | C9 |
| T (SSRF) | Operation path template carries an absolute URL, scheme-relative `//host`, backslash, `@`, dot segments or a query that overrides the host | C10 |
| T | Manifest static headers set Host, Authorization, Cookie, Forwarded, X-Forwarded-*, trace headers | C11 |
| T | Tenant JSON Schemas use remote `$ref`/`$id` so the validator fetches a URL (SSRF from the Platform API) | C12 |
| D | Huge manifest, deep schemas, thousands of operations, catastrophic regex in `pattern` | C13 |
| D/T | Malicious import: YAML alias bomb, deep nesting, external `$ref`, Postman pre-request/test scripts, oversized body | C14, C15 |
| I | Imported auth values (Postman `apikey` value, basic password, bearer token) stored in the draft | C15, C9 |
| S/T | Imported `servers` URL or Postman `{{baseUrl}}` becomes an operation host | C15, C10 |
| T | Imported descriptions carry prompt-injection text that later reaches the model as a tool description | Residual: the tool author reviews captured description at tool publish (existing §21); C16 caps length and plain-text rendering |
| I | Cross-tenant read or publish of a definition by id | C2 |
| X (XSS) | Icon as SVG/data URI, Markdown or HTML in descriptions rendered by the Console | C16 |
| R | Who authored/published/archived is not recorded | C17 |

### F2. Create, edit and archive a connection; activate a revision
Console -> Platform API -> SQL. A connection binds a definition, a base URL, parameters, a credential target and scope, and a cap.

| STRIDE | Threat | Controls |
|---|---|---|
| T/E (confused deputy) | One Admin edits the base URL or credential scope of a connection used by published tools; every pinned tool now sends its scope's credential, or reads data, from another host | C18, C19, C20 |
| T (SSRF) | Base URL with userinfo, query, fragment, non-http(s) scheme, odd port, private literal IP, or a host not on the platform allow-list | C21 |
| I | Connection parameters carry a secret (password parameter declared by the definition) | C9, C22 |
| E | Connection names a credential scope that is not platform-allowed, or a target type other than the engine's | C23 |
| E | Connection raises `MaxRecordsPerCall` above 1,000 | C34 |
| I | Cross-tenant read, edit, test, archive of a connection, or a tool in tenant A using a connection of tenant B | C2, C24 |
| R | Who changed a base URL and who approved it is not recorded | C17, C18 |

### F3. Test connection
Console -> Platform API inserts `connectors.ConnectionTests` (Pending) -> Runner hosted service claims it -> engine probe through
TB4 -> Runner writes the result -> Platform API reads the row.

| STRIDE | Threat | Controls |
|---|---|---|
| E (zone) | Platform API performs the probe itself (control plane calling in) | C27 |
| T (SSRF/oracle) | Test used as a port scanner or internal-network oracle (ports, private IPs, DNS rebinding, redirects) | C21, C28, C31 |
| I | Probe result returns response bodies, server banners, exception text or resolved addresses | C28 |
| D | Flood of tests; stuck claims | C29 |
| T | Platform API writes a forged result, or the Runner trusts row content other than ids | C28, C40 |
| E | Credentialed test needs a lease outside a run (Broker leases are run-scoped) | Decision Q3: reachability only (C28) |

### F4. Tool save, publish, promote (definition-backed)
Console -> Platform API: tool draft picks connection -> operation; copy scope; publish (maker-checker unchanged); agent pins tool;
workflow promotion gate.

| STRIDE | Threat | Controls |
|---|---|---|
| E | Definition-backed tool falls back to the legacy `request` path (free URL in `OperationConfigJson`) | C25 |
| E | Author sets side effect by hand, or a Write operation slips into a tool | C8, C25 |
| T | Tool pins a Draft or Archived definition version, an operation not in that version, or a connection of another definition | C24, C26 |
| E | Tool's credential scope differs from the connection's, or is not declared at promotion | C19, C26 |
| E | Model fills a parameter the tool fixed (for example `region`) | C30 |
| S | A tenant tool named `read_artifact` shadows the built-in | C46 |
| T | Pinned content changes after publish (the three new columns) | C25 |

### F5. Run-time call (HTTP engine, Runner only)
Harness tool call -> `PinnedToolBinding` -> definition path: load the published manifest version and the connection's active revision
inside the activity -> build request -> open session with the tool version's scope -> HttpClient (ConnectCallback) -> parse ->
result shaping (F6).

| STRIDE | Threat | Controls |
|---|---|---|
| T (SSRF) | Model argument in a path segment is `..`, `.`, `%2e%2e`, contains `/`, `?`, `#`, CR/LF; or the joined URL changes host | C31 |
| T (SSRF) | Redirect to another host (allow-listed or not); paging `next` link to another origin | C31, C33 |
| E | Model fills undeclared parameters, headers or the body | C30, C11 |
| E | Runner uses the connection's current scope rather than the tool version's declared scope (bypassing the promotion declaration) | C19 |
| T | Runtime trusts a manifest altered in SQL after publish | C3, C32 |
| D | Unbounded response body (`ReadAsStringAsync`), decompression bomb, endless paging, slow server | C33 |
| I | URLs with query values, parameters, response bodies or records written to logs, traces, exceptions or step errors | C35 |
| E | Engine not registered in this Runner, but catalog rows say Available (rows writable by app_role) | C32 |

### F6. Result shaping and artifact write
Records path -> cap -> `truncated` -> sample/summary -> if above sample threshold: write artifact (row first, encrypt, backend write,
commit) -> model gets summary + reference.

| STRIDE | Threat | Controls |
|---|---|---|
| D/I | Cap computed after materialising everything; more than 1,000 records reach memory or the model | C34 |
| I | Full result (up to 1,000 records) placed in the model context or DTF history | C34, C36, C44 |
| T (path traversal) | Artifact key built from node id, tool name, column names or other author/model text | C37 |
| T/I | Artifact written in plaintext, or ciphertext swapped between tenants at the storage level and accepted | C38 |
| R/T | Crash between backend write and metadata row leaves an untracked object that is never purged | C39 |
| D | Artifact flood (per run, per tenant), very large artifacts | C41 |
| T | Tenant/project/run taken from tool arguments or model output instead of the run's own records | C37 |

### F7. Model reads an artifact (`read_artifact`) and step input binding (`artifactRef`)

| STRIDE | Threat | Controls |
|---|---|---|
| I | Model reads an artifact of another run, project or tenant by guessing or being given an id | C42 |
| I | Model pages through the whole 1,000-record artifact (owner: model must not see full large results) | C43 |
| I | `artifactRef` full content flows into DTF history, orchestration input/output, or a model node | C44 |
| I (prompt injection) | Record content instructs the model to call another (write-capable) tool with the data | Residual; C45 (publish-time warning), existing tool-result-as-data rule |

### F8. User download
Console -> `GET /api/v1/artifacts/{id}/content` -> project access -> backend read (read-only principal) -> decrypt and verify -> stream.

| STRIDE | Threat | Controls |
|---|---|---|
| I | Download by a user without project access, a foreign tenant, or for an expired/deleted artifact; existence oracle | C47 |
| I | Download by a Viewer of full raw data that step details show only redacted | C47 (new `artifacts.download` permission) |
| R | No record of who downloaded what | C48 |
| T | Unauthenticated plaintext streamed before the GCM tag is verified | C38, C47 |
| X | Content served inline / sniffed as HTML; header injection through a filename | C47 |
| E | Platform API holds write/delete rights on the bucket | C49 |

### F9. Retention purge
Runner hosted service under a SQL lease: select expired rows -> delete object -> mark row.

| STRIDE | Threat | Controls |
|---|---|---|
| T | Purge deletes the wrong object (key from row text) | C37, C50 |
| D | Purge never runs (two instances fight, or one crashed) | C50 |
| I | Lowering retention leaves old artifacts readable; expired-but-not-yet-purged artifacts still readable | C50, C42, C47 |

### F10. Catalog follow-ups (N3, N9)

| STRIDE | Threat | Controls |
|---|---|---|
| E | Builtin operation removed from the embedded manifest stays Available and keeps running | C51 |
| E | Compromised Platform API writes the catalog, Runner-owned result columns or artifact rows; compromised Runner writes definitions | C40 |

## 6. Design decisions (D1-D13 as amended, and the open questions)

### 6.1 Answers to the open questions

**Q1. S3 credentials.** Decision: **no host obtains S3 keys from the Credential Broker in this release**, because it is not possible
without a Broker change and would be weaker than the alternative:
- The Broker returns lease metadata only, never secret material (`CredentialLeaseContract`, `HttpApiSessionProvider` header), so
  there is nothing to hand to an S3 client.
- Leases need a Running run whose workflow version declared the scope (`PolicyEvaluatorService`). The purge job and the download
  route have no run; the download route is in the Platform API, which must never call the Broker (network rule).

What each host uses, through one seam `IArtifactStoreCredentialSource` in `AgentPlatform.Artifacts.S3` (the only project that
references the AWS SDK):
- **Production (Runner and Platform API):** workload identity. The AWS SDK default credential chain restricted to
  web-identity/IRSA, ECS task role or instance profile. Static keys are **refused** at start when `ASPNETCORE_ENVIRONMENT`/
  `DOTNET_ENVIRONMENT` is not `Development` and `Artifacts:S3:AllowStaticKeys` is not `true`. Two distinct identities:
  - Runner: `s3:PutObject`, `s3:GetObject`, `s3:DeleteObject` on `arn:...:bucket/{prefix}tenant/*`; no `ListBucket`.
  - Platform API: `s3:GetObject` only on the same prefix; nothing else (C49).
  - Bucket policy: block public access, deny `aws:SecureTransport=false`, require SSE (C38).
- **Dev and tests (MinIO or S3-compatible):** `Artifacts:S3:AccessKeyId` and `Artifacts:S3:SecretAccessKey` from .NET user secrets
  or environment variables only; never in any committed `appsettings*.json` (C52). Tests default to the Local backend; S3 adapter
  tests run only when `AGENTPLATFORM_TEST_S3_ENDPOINT` is set.
- **Later (owner direction "from the Credential Broker"):** a `BrokerArtifactCredentialSource` for the Runner only, when the Broker
  gains platform (non-run) leases that return short-lived material. This is recorded as escalation E3; the owner must accept the
  deviation or schedule the Broker change.

**Q2. Connection edits.** Decision: the proposed "edit in place" is **unsafe** (confused deputy: one Admin re-points every pinned
tool's credential and data to another host). Connections get **revisions with maker-checker** (D4 amended):
- Security-relevant fields (base URL, parameters, credential target type, credential scope, `MaxRecordsPerCall`) live only on an
  immutable `ConnectionRevision`. An edit creates a Draft revision; it takes effect only when a different user with
  `connectors.publish` activates it (C18). Name and description stay editable on the connection by `connectors.manage`.
- Tools pin the connection (not a revision), so legitimate host moves do not force re-publishing every tool and agent; the
  two-person rule covers the change instead.
- Tool versions copy the credential target and scope at draft save; the Runner uses the tool version's values and refuses with
  `CONNECTION_CHANGED` when the active revision's differ (C19). A scope change therefore needs a new tool version, a new agent
  version and a promotion, which is where scope declarations are checked.
- Archive of a connection (kill switch) is single-person with `connectors.manage`, effective at the next call.

**Q3. Test connection.** Decision: **reachability only** in this release (C28): egress policy check, DNS, connect, TLS, one
unauthenticated `GET` of the base URL with redirects off, status code and elapsed time. Credentialed tests are not possible: no
secret material is returned by the Broker and leases need a Running run with declared scopes. A credentialed test needs a Broker
"probe lease" (non-run, scope-bound, Runner-only, audited) and is a follow-up tied to E2.

**Q4. Write operations in HTTP definitions.** Decision: **none in this release.** The validator refuses any operation whose method
is not GET or HEAD (side effect is inferred, never set by hand: POST/PUT/PATCH/DELETE would be Write, which owner decision 2 forbids).
POST-based read APIs (search endpoints) are not supported yet. The legacy built-in `HttpApi` `request` tool path is unchanged, keeps
its author-declared side effect and existing maker-checker, and is not reachable from a definition-backed tool (C25).

**Q5. Artifact encryption keys.** Decision: envelope encryption with rotating KEKs, mirroring the provider-key pattern (C38):
- Per artifact: a random 256-bit data key (DEK); content encrypted once with AES-256-GCM, random 96-bit nonce, AAD =
  `"artifact:v1|" + tenantId + "|" + projectId-or-"none" + "|" + runId + "|" + artifactId` (GUIDs, "D" format, lower case).
- The DEK is wrapped with the active KEK (AES-256-GCM, same AAD); the row stores `KekId`, `WrappedDek`, `DekNonce`, `ContentNonce`,
  `CiphertextSha256`. Nothing about the key is in the object name.
- Configuration: `Artifacts:Encryption:KeyEncryptionKeys:{kekId}` (base64, exactly 32 bytes, not all-zero) and
  `Artifacts:Encryption:ActiveKeyEncryptionKeyId`. Held by the Runner (encrypt, decrypt for `read_artifact`) and the Platform API
  (decrypt for download). Both hosts refuse to start when the backend is configured and the active KEK is missing or invalid.
- Where it lives: dev in user secrets; tests generate a random KEK per test run in code (never a committed constant); production
  in a Kubernetes Secret from the platform secret store mounted by the Runner and Platform API Deployments only (a platform secret,
  like the service keys, not a Broker-brokered application credential).
- Rotation: add a new KEK, switch `ActiveKeyEncryptionKeyId` (new writes use it; old KEKs stay decrypt-only). A CLI on the Runner,
  `--rewrap-artifact-keys [--max-rows=N]`, re-wraps DEKs in SQL only (no object rewrite); `--artifact-kek-counts` reports rows
  per KEK; a KEK is removed only when its count is zero. A row whose KEK is missing is an error (never a fallback, never plaintext).

**Q6. Unsafe items in D1-D13.** Amended below; the main ones: D4 (connection edits, Q2), D5 (legacy fallback and the catalog FK),
D6 (URL joining, redirects, unbounded body, paging links), D8 (node id in the key path, plaintext before tag check, orphan objects),
D9 (paging the full result to the model, full content into DTF history), D10 (Viewer download, no audit), D11 (port scanning),
D12 (YAML aliases, Postman scripts and stored auth values), D13 (N9 is feasible now with restriction roles, not only at deployment).

### 6.2 Final design D1-D13

**D1 Definitions (accepted with additions).**
- `connectors.ConnectorDefinitions`: `DefinitionId`, `TenantId NOT NULL` (FK tenancy.Tenants), `[Key]` (`^[a-z][a-z0-9_.-]{1,63}$`,
  unique per tenant: `UQ (TenantId, [Key])`), `EngineType`, `Provider`, `DisplayName` (1-200), `Description` (0-2,000),
  `IconKey` (from a fixed list, C16), `CreatedBy`, `CreatedAt`, `ArchivedAt`, `ArchivedBy`.
- `connectors.ConnectorDefinitionVersions`: `DefinitionVersionId`, `DefinitionId`, `TenantId` (denormalised, composite FK
  `(TenantId, DefinitionId)`), `VersionNumber` (unique per definition), `Status` CHECK (`Draft`,`Published`,`Deprecated`,`Archived`),
  `ManifestJson NVARCHAR(MAX)` CHECK `ISJSON(ManifestJson)=1` and `DATALENGTH <= 1,048,576` (512 K characters), `ManifestSha256`,
  `AuthoredBy`, `AuthoredAt`, `PublishedBy`, `PublishedAt`, `StatusChangedBy`, `StatusChangedAt`, `[RowVersion] ROWVERSION`.
  One Draft per definition (filtered unique index).
- Not projected into `connectors.ConnectorRegistry` / `ConnectorOperations` (N9 does not widen). Engine and provider availability is
  read from the Runner-registered catalog (C7, C32).

**D2 Maker-checker publish (accepted, tightened).** Publish needs `connectors.publish`; ALWAYS refused for the version's author (last
saver; an import makes the importer the author). Order inside one transaction: lock row (UPDLOCK, HOLDLOCK) -> compare If-Match
(missing 428, malformed 400, stale 409) -> re-run the full validator on the locked content -> author check -> set Published,
`PublishedBy`, `PublishedAt`, `ManifestSha256`. A trigger repeats: author != publisher, status only forward, Published-and-later content
immutable. Permissions `connectors.manage` and `connectors.publish` seeded to the tenant Admin role by migration. Reads of definitions
and connections need `agents.view`. Deprecate and archive need `connectors.manage` (single person: restrictive actions).

**D3 Validator (accepted, extended).** One class (`ConnectorManifestValidator`, Application layer of the connectors component), used at
draft save, import, publish, connection save (for the parameters schema) and again by the Runner when it loads a manifest (C32). JSON
Schema at `docs/connectors/connector-manifest.schema.json`, embedded as a resource; the code validator additionally enforces every rule
in C7-C13 and C16 (the schema alone is not sufficient). Errors report JSON paths masked with `SecretLikeContent.MaskSegment`, never values.

**D4 Connections (amended: revisions + maker-checker).**
- `connectors.Connections`: `ConnectionId`, `TenantId NOT NULL`, `DefinitionId` (composite FK `(TenantId, DefinitionId)`), `Name`
  (unique per tenant), `Description`, `ActiveRevisionId NULL`, `CreatedBy`, `CreatedAt`, `ArchivedAt`, `ArchivedBy`, `[RowVersion]`.
- `connectors.ConnectionRevisions`: `RevisionId`, `ConnectionId`, `TenantId` (composite FK), `RevisionNumber`, `Status` CHECK
  (`Draft`,`Active`,`Superseded`,`Discarded`), `BaseUrl NVARCHAR(2048)`, `ParametersJson` (ISJSON), `CredentialTargetType NULL`,
  `CredentialScopeName NULL` (both or neither), `MaxRecordsPerCall INT NOT NULL CHECK (1..1000)`, `AuthoredBy`, `AuthoredAt`,
  `ActivatedBy`, `ActivatedAt`, `[RowVersion]`. One Draft per connection.
- Activate: `connectors.publish`, caller != `AuthoredBy`, If-Match, under UPDLOCK; previous Active becomes Superseded and
  `Connections.ActiveRevisionId` moves in the same transaction. Trigger repeats author != activator and immutability of Active/
  Superseded rows (any column) and forward-only status.
- A connection with no Active revision cannot be used by tools (draft save refuses, runtime refuses `CONNECTION_NOT_ACTIVE`).
- Base URL rules C21; parameters validated against the definition version's connection-parameters schema and C9/C22.

**D5 Tools (amended).** `agents.ToolVersions` gains `ConnectorDefinitionVersionId`, `ConnectionId`, `DefinitionOperationKey`.
- CHECK: either all three NULL and `ConnectorOperationKey` is NULL or not `'definition'`; or all three set AND
  `ConnectorOperationKey = 'definition'` AND `SideEffect = 'ReadOnly'` AND `OperationConfigJson = '{}'`.
- The embedded `HttpApi.connector.json` gains one Builtin operation `definition` (side effect Read), so the existing composite FK
  `(ConnectorType, ConnectorOperationKey)` holds and `ConnectorOperationRule.HasRuntime` becomes true for exactly `HttpApi`+`request`
  and `HttpApi`+`definition` (ordinal). Dispatch is chosen by the three columns: set -> definition path only; a `definition` key
  without them is refused (C25).
- Draft save (service, under the tool row lock): definition version in the caller's tenant and Published (not Deprecated, not
  Archived) for a new pin; operation key exists in that version; connection in the caller's tenant, not archived, Active revision
  present, `Connections.DefinitionId` equals the version's definition; copy the active revision's credential target and scope onto
  the tool version; derive `InputSchemaJson` from the operation's parameters minus parameters the tool fixes (C30).
- Publish: tool maker-checker unchanged (credential scope means a second person). `TR_ToolVersions_PublishedImmutable` freezes the
  three new columns.
- Promotion gate adds `DEFINITION_VERSION_NOT_PUBLISHED` (Draft or Archived), `CONNECTION_ARCHIVED`, `CONNECTION_NOT_ACTIVE`,
  `CONNECTION_CHANGED`, plus the existing `SCOPE_NOT_ALLOWED`.

**D6 Runtime, HTTP engine (amended).** Runner only, inside the activity:
1. Load the tool's definition version (Published or Deprecated only) and the connection's active revision by id **and** tenant of the
   run. Re-run the validator on the manifest (C32). Refuse `DEFINITION_VERSION_NOT_PUBLISHED`, `CONNECTION_ARCHIVED`,
   `CONNECTION_NOT_ACTIVE`, `CONNECTION_CHANGED` (scope or target type differs from the tool version) before any session.
2. Validate arguments (existing validator) and the operation's parameter rules (C30); merge tool-fixed values.
3. Build the URL by string assembly, never `new Uri(base, relative)` (C31); then the origin check.
4. Open the session with the **tool version's** credential target and scope (never the connection's), as today.
5. Send through a **new** named HttpClient `AgentToolkit.HttpEngine` sharing `OutboundUrlAllowlistPolicy` and the SSRF-safe
   `ConnectCallback`, with `AllowAutoRedirect = false`, `AutomaticDecompression = None`, `MaxResponseContentBufferSize` = the byte cap,
   timeout = min(manifest, platform max 30 s). Only GET/HEAD. No header from model output; manifest static headers only (C11).
6. Read at most the byte cap (default 8 MiB, configurable lower, platform max 32 MiB) as a stream; refuse `RESPONSE_TOO_LARGE` above it.
7. Hand the parsed JSON to result shaping (D7). The legacy `DefaultOutputSummarizer` 4,000-character trim is not used on this path.

**D7 Result shaping (accepted, made exact).** Engine-neutral in `AgentToolkit.Application`.
- Records from the operation's declared `recordsPath` (RFC 6901 JSON Pointer; a non-array target is one record). Parse with
  `MaxDepth = 64`. Non-JSON or wrong content type -> `RESPONSE_NOT_JSON`.
- `effectiveCap = min(1000, revision.MaxRecordsPerCall, tool cap if set, operation limit if set)`. Enumerate records and stop at
  `effectiveCap + 1` (the extra one only sets `truncated = true` and is discarded). Paging (C33) also stops at the cap.
- If shaped result <= 50 records **and** <= 64 KiB serialized (UTF-8): returned inline, `truncated`, `rowCount`.
- Otherwise: write an artifact (D8) and return only `{ columns:[{name,type}], rowCount, truncated, sample: first rows up to 50 and
  64 KiB, artifactId }`. Columns: at most 200, names cut to 128 characters, types from the first 1,000 records. If the artifact write
  fails or a quota is hit, return the same summary with `artifactId: null, artifactUnavailable: "<code>"`; never the full result.

**D8 Artifact store (amended).** Projects `AgentPlatform.Artifacts.{Domain,Application,Infrastructure,S3}`; only `.S3` references
`AWSSDK.S3` (architecture test, C52). `IArtifactStore` (`PutAsync`, `GetAsync`, `DeleteAsync` by `ArtifactKey` value object only).
- Backend by `Artifacts:Backend` = `Local` | `S3`; anything else refuses to start. `Local` refused when the environment is
  `Production` unless `Artifacts:Local:AllowInProduction=true`.
- Key: `{prefix}tenant/{tenantId}/project/{projectId|none}/run/{runId}/step/{nodeKey}/{artifactId}.bin`, every segment a GUID in "D"
  format from validated values; `nodeKey` = `NodeKey.FromNodeId(nodeId)` (the existing node-id-to-GUID function), never the raw node
  id; tenant/project/run from the run's own records (`execution.RunHistory` -> `registry.WorkflowVersions` ->
  `registry.WorkflowDefinitions`), never from arguments or model output (C37).
- Encryption as Q5 (C38); S3 also with SSE (`Artifacts:S3:ServerSideEncryption` = `AES256` or `aws:kms`; `None` only in Development).
- Tables: `artifacts.Artifacts` (`ArtifactId`, `TenantId`, `ProjectId NULL`, `RunId`, `NodeKey`, `ToolVersionId NULL`, `State`
  CHECK (`Pending`,`Committed`,`Deleted`), `ContentType` fixed `application/json`, `SizeBytes`, `RecordCount`, `CiphertextSha256`,
  `KekId`, `WrappedDek`, `DekNonce`, `ContentNonce`, `CreatedAt`, `ExpiresAt`, `DeletedAt`), `artifacts.TenantArtifactSettings`
  (`TenantId` PK, `RetentionDays` CHECK 1..365, default 30 when no row), `artifacts.ArtifactAccessLog` (C48).
- Write order: insert `Pending` row -> encrypt -> backend put -> verify size -> set `Committed` (C39). Readers accept `Committed` only.
- Size: plaintext max 16 MiB per artifact. Per run max 500 artifacts and 512 MiB; per tenant `Artifacts:MaxBytesPerTenant` (default
  10 GiB) (C41).
- Stored format: one canonical JSON document `{ "columns": [...], "records": [...], "truncated": bool }`. No CSV in this release
  (CSV export later must neutralise formula injection).

**D9 Model access (amended).**
- `read_artifact` is offered to an agent only when its version pins at least one definition-backed tool. Arguments
  `{ artifactId, offset >= 0, limit 1..50 }`. Returns at most 50 records and 64 KiB. Counts against the agent's tool-call caps.
- Reachable only if the artifact's tenant, project and run equal the current run's (C42); otherwise the same `artifact_not_found`.
- Budget per `agent.invoke` node visit: at most 200 records and 256 KiB returned by `read_artifact` in total (configurable lower only);
  above it `ARTIFACT_READ_BUDGET_EXHAUSTED` (C43). This keeps the owner rule "the model never sees full large results".
- `artifactRef` input binding `{ "artifactRef": "<id>" }`: resolved only inside the consuming node's activity (never in the
  orchestrator body); allowed node types are listed in `NodeTypeDescriptorCatalog` (`acceptsArtifactRef`): `agent.invoke` (receives the
  D7 summary only) and `transform` (receives full content). Other node types refuse it at draft validation and promotion with
  `ARTIFACT_BINDING_NOT_SUPPORTED`. Full content is never returned in an activity result, orchestration input/output or step output;
  the consuming node's own output keeps its existing limits (C44).

**D10 Download route (amended).** `GET /api/v1/artifacts/{id}/content`: user principal; new permission `artifacts.download` (seeded to
Admin, Project Owner, Author; owner may extend); project access via `IProjectAccessPolicy`; artifact with `ProjectId NULL` -> tenant
Admin only. Same 404 for missing, foreign tenant, unreachable project, `Pending`, `Deleted`, or past `ExpiresAt`. Audit row written before
the first byte (C48). Decrypt and verify fully in memory (<= 16 MiB) before streaming. Headers: `Content-Type: application/json`,
`Content-Disposition: attachment; filename="artifact-{artifactId}.json"`, `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`,
`Content-Security-Policy: sandbox`. Also `GET /api/v1/artifacts/{id}` (metadata, same checks, `runs.view`), and
`GET/PUT /api/v1/artifacts/settings` (tenant Admin: `personas.manage`).

**D11 Test connection (amended).** As proposed (API inserts, Runner claims and probes, API reads) plus C27-C29: reachability only;
the row carries ids only (`TenantId`, `ConnectionId`, `RevisionId` (Draft or Active, so a checker can test before activating),
`RequestedBy`); the Runner reloads everything; generic result codes; one open test per connection; per tenant at most 10 per minute;
claims older than 2 minutes become `Expired`.

**D12 Import (amended).** Parsing only in the Platform API; no network fetch of anything (C14, C15). Inputs: request body only (no
"import from URL" in this release), max 2 MiB. Only GET/HEAD kept; everything else listed as skipped warnings. `servers` and Postman
`{{baseUrl}}`/host become a connection hint displayed to the user, never part of an operation. Auth schemes become a credential-scope
hint (type only; values dropped). Postman `event` scripts dropped and never evaluated. Examples and sample responses not imported.
The result is a Draft that passes the same validator; a draft that fails validation is not saved and the errors are returned.
Manifest import ignores any `tenantId`, ids, status, `authoredBy`, `publishedBy` in the file and always creates a Draft in the
caller's tenant. Export returns the stored manifest JSON of one version (no ids of other tenants, nothing secret by construction).

**D13 Catalog follow-ups (amended).**
- N3: at Runner start, Builtin operations no longer declared by the embedded manifest are set `Planned` (never deleted), logged at
  Warning (C51).
- N9: feasible now without per-host logins being provisioned: migration creates two roles holding only DENYs; deployment adds the
  Platform API login to `platform_api_restrictions` and the Runner login to `runner_restrictions` (both remain members of
  `app_role`). A DENY on a role binds only its members, so the Runner (not a member of `platform_api_restrictions`) keeps catalog
  writes (C40). Dev logins (`sa`/Windows admin) bypass DENYs; the test proves the roles with users WITHOUT LOGIN.

## 7. Controls

Test locations: `AgentToolkit.Tests` (engine, validator, shaping), `AgentCatalog.Tests` (tools), `AgentRunner.Tests` (binding,
hosted services), `PlatformApi.Tests` (routes), `Artifacts.Tests` (new; links `tests/Shared/TestDatabase.cs`). If the Backend Architect
places definitions and connections in a new `AgentPlatform.Connectors.*` component, its tests go to `AgentPlatform.Connectors.Tests`
with the same names. **[DB]** means the test runs against the real SQL Server database named by `AGENTPLATFORM_TEST_DATABASE`
(architect.md 6a), using the real services and migrations, not fakes. **[HTTP]** means a real loopback HTTP server
(Kestrel/`HttpListener`) with the policy configured to allow it through a test-only classifier hook, not a mocked handler, unless stated.

**Identity, tenancy, integrity**

- **C1. Server-side identity only.** `TenantId`, `AuthoredBy`, `PublishedBy`, `ActivatedBy`, `RequestedBy`, `CreatedBy` come only from
  the validated principal; any such field in a body or manifest is ignored.
  *Test [DB]* `ConnectorDefinitionIdentityTests.BodyAndManifestIdentityFieldsAreIgnored`: post a draft and an import whose JSON carries
  another tenant id and another user id; assert the stored row has the caller's tenant and user.
- **C2. Tenant isolation, same 404.** Every read and write of definitions, versions, connections, revisions, tests, artifacts filters
  by the caller's tenant in SQL; a foreign id returns the same 404 as a random id.
  *Test [DB]* `ConnectorTenantIsolationTests`: seed two tenants; from tenant A call every route (get/list/save/publish/deprecate/archive/
  export definition; get/save/activate/archive/test connection; get/download artifact) with tenant B ids and with random GUIDs; assert
  identical status and body; assert lists of A never contain B rows; assert no B row changed.
- **C3. Published immutability and forward-only status (SQL).** Trigger on `ConnectorDefinitionVersions`: when `deleted.Status <> 'Draft'`
  any change to `ManifestJson`, `EngineType`, `Provider`, `VersionNumber`, `DefinitionId`, `TenantId`, `AuthoredBy`, `PublishedBy`,
  `PublishedAt`, `ManifestSha256` is refused; status order Draft < Published < Deprecated < Archived and only forward (Draft ->
  Archived allowed); DELETE of a non-Draft row refused. Same on `ConnectionRevisions` for Active/Superseded rows.
  *Test [DB]* `ConnectorDefinitionImmutabilitySqlTests`: with plain `UPDATE`/`DELETE` statements (bypassing the service) try each column
  and each backward move; assert the trigger's error number; repeat for connection revisions.
- **C4. Definition maker-checker (service + SQL).** Publishing is refused when caller = `AuthoredBy`, regardless of permissions; an
  import, a draft save and a re-save by the checker each make that user the author.
  *Test [DB]* `ConnectorDefinitionMakerCheckerTests`: (a) author with `connectors.publish` refused (403, code `MAKER_CHECKER`); (b) second
  Admin succeeds; (c) checker edits then publishes -> refused; (d) importer publishes -> refused; (e) direct SQL `UPDATE ... SET Status=
  'Published', PublishedBy=AuthoredBy` -> trigger error; (f) caller without `connectors.publish` -> 403.
- **C5. Publish concurrency token.** Publish and activate require `If-Match` = row version, compared after UPDLOCK; missing 428, malformed
  400, stale 409 with nothing changed; the validator re-runs on the locked content.
  *Test [DB]* `ConnectorPublishConcurrencyTests`: read version (ETag), author saves new content, reviewer publishes with old ETag -> 409 and
  status still Draft; two concurrent publishes with the same ETag -> exactly one succeeds; same for connection revision activation.
- **C6. Permissions.** `connectors.manage` (create, save draft, import, deprecate, archive, connection create/edit/archive, test request),
  `connectors.publish` (publish, activate revision), `agents.view` (reads), all seeded to the tenant Admin role by migration only.
  *Test [DB]* `ConnectorPermissionTests`: each route with each persona (Admin, Project Owner, Author, Approver, Viewer); assert the matrix;
  plus the route-enumeration test (`PermissionEnforcementIntegrationTests`) covers every new route.

**Validator (definitions)**

- **C7. Registered engines and providers only.** Engine and provider must be registered by the Runner at start (Available catalog rows
  with `Source='Builtin'` for the engine; provider list from the engine manifest); today `HttpApi`/`generic` only. Unknown -> refused
  `ENGINE_NOT_AVAILABLE` / `PROVIDER_NOT_AVAILABLE` at save, import, publish, tool save, promotion, and (in-process registry) at run.
  *Test [DB]* `ConnectorManifestValidatorTests.RefusesUnknownEngine` and `...UnknownProvider` (save, import, publish paths through the real
  services); `DefinitionToolRuntimeTests.UnregisteredEngineRefusedEvenIfCatalogSaysAvailable`: insert an `Available` Builtin row for a
  fake engine by SQL; assert the Runner refuses (in-process registry is authoritative).
- **C8. Read-only operations only.** Each operation's method must be `GET` or `HEAD`; side effect is derived (Read) and any `sideEffect`
  value other than `Read` in the manifest is refused; no field lets an author set it.
  *Test* `ConnectorManifestValidatorTests.RefusesNonReadMethods` (theory: POST, PUT, PATCH, DELETE, OPTIONS, TRACE, CONNECT, lower-case
  `post`, `GET ` with space) and `.RefusesWriteSideEffect`.
- **C9. No literal secrets.** `SecretLikeContent.FindPaths` over the whole manifest, connection `ParametersJson` and every imported draft
  is empty; the `auth` block may hold only `type` (`none`,`apiKey`,`bearer`,`basic`,`oauth2ClientCredentials`), `placement` (`header`
  with a header name, or `query` with a parameter name) and `credentialScopeHint`; any other key in `auth` is refused.
  *Test [DB]* `ConnectorManifestValidatorTests.RefusesLiteralSecret` (theory: bearer value in a header, `password` default in connection
  parameters, JWT in a description, AWS key in an example, `apiKey` value in `auth`); the save through the real service returns 400 and
  no row is written; the error contains masked paths only (assert the secret text is absent from the response body).
- **C10. Path templates are paths.** Each operation `path` must: start with exactly one `/`; not start with `//`; contain no `\`, `@`,
  `?`, `#`, `%`, whitespace, control characters; have no empty, `.` or `..` segment; placeholders `{name}` only as whole segments, each
  naming a declared `in: path` parameter; total length <= 1,024. Query parameters are declared separately by name.
  *Test* `ConnectorManifestValidatorTests.RefusesUnsafePathTemplates` (theory: `https://evil.example/x`, `//evil.example/x`, `/a/../b`,
  `/a/./b`, `/a//b`, `/a\\b`, `/@evil`, `/x?y=1`, `/x#f`, `/%2e%2e/x`, `/a/{id}x`, `/{undeclared}`).
- **C11. Headers.** Manifest static headers: name `^[A-Za-z0-9-]{1,64}$`, value literal <= 256 chars without CR/LF; refused names
  (case-insensitive): Host, Authorization, Proxy-Authorization, Cookie, Set-Cookie, Content-Length, Transfer-Encoding, Connection,
  Proxy-Connection, Upgrade, TE, Forwarded, X-Forwarded-*, X-Real-IP, traceparent, tracestate, baggage. No header value is ever filled
  from model arguments (there is no header parameter location).
  *Test* `ConnectorManifestValidatorTests.RefusesForbiddenHeaders` (theory over the list and mixed case) and `...RefusesHeaderParameterLocation`;
  *Test [HTTP]* `DefinitionToolRuntimeTests.ModelCannotSetHeaders`: the loopback server records request headers; assert only the
  manifest's static headers plus platform headers arrive.
- **C12. No remote schema references.** Input, output and connection-parameter schemas may use `$ref` only to `#/...` within the same
  document; `$id` and `$schema` with a URL other than the draft 2020-12 meta-schema id are refused; the schema library is configured
  with no retrieval (no `HttpClient`, no file access).
  *Test* `ConnectorManifestValidatorTests.RefusesRemoteRefs` (`$ref: "https://..."`, `$ref: "file:///..."`, `$ref: "other.json#/x"`)
  and `SchemaEvaluationNeverFetches`: run validation with a handler that fails the test on any request.
- **C13. Size and complexity limits.** Manifest <= 512 K characters; <= 200 operations; schema depth <= 16; <= 100 properties per
  object; operation key `^[a-z][a-z0-9_]{0,63}$`, unique; string lengths capped (descriptions 2,000); `pattern` compiled with
  `RegexOptions.NonBacktracking`, max 512 characters, invalid pattern refused; operation `limit` and connection cap <= 1,000; manifest
  timeouts <= platform max; rate limits may only lower platform limits.
  *Test* `ConnectorManifestValidatorTests.Limits` (one case per limit at the boundary and one over); `PatternIsNonBacktracking`:
  validate `(a+)+$` against 50 000 `a`s plus `!` in under 1 s.

**Import**

- **C14. Import parsing is bounded and offline.** Body <= 2 MiB (route `RequestSizeLimit`); JSON `MaxDepth 64`; YAML: anchors and aliases
  refused (`IMPORT_YAML_ALIASES_NOT_SUPPORTED`), node count <= 200,000, depth <= 64, custom tags refused; OpenAPI `$ref` resolved only for
  `#/components/...` with cycle detection and an expansion budget of 10,000 nodes; external refs refused; nothing is fetched.
  *Test* `OpenApiImportTests` fixtures: valid 3.0 JSON and 3.1 YAML petstore (operations, schemas, auth hint asserted); billion-laughs
  YAML -> refused within 1 s and < 50 MB allocated; external `$ref` -> refused; ref cycle -> refused; 3 MiB body -> 413;
  `ImportNeverFetches`: run with a handler that fails on any request.
- **C15. Import drops what must not be stored.** Only GET/HEAD kept (others in `skipped[]`); `servers`/Postman host and `{{baseUrl}}`
  become `connectionHint` only; operation paths are re-derived and pass C10; auth becomes type-only hint, values discarded; Postman
  `event` (scripts), examples and saved responses discarded; the draft then passes C9.
  *Test [DB]* `PostmanImportTests` fixtures: collection with pre-request script, basic auth with password, apikey value, example response
  containing a bearer token, `{{baseUrl}}/users/:id`, a POST item -> saved draft contains no script, no password/key/token text (search
  the stored `ManifestJson`), path `/users/{id}`, the POST listed as skipped; `ManifestImportTests.IgnoresIdsStatusAndAuthors`.
- **C16. Safe display fields.** `IconKey` from a fixed server-side list (no URL, SVG, data URI); display name and descriptions are plain
  text, rendered by React as text (no Markdown or HTML rendering in Agent Hub for these fields).
  *Test* `ConnectorManifestValidatorTests.RefusesIconUrls`; Console vitest `ConnectorDetail.rendersDescriptionAsText` (a description with
  `<img src=x onerror=...>` and `[x](javascript:...)` renders as literal text, no element created).
- **C17. Audit of definition and connection changes.** Version rows keep `AuthoredBy/At`, `PublishedBy/At`, `StatusChangedBy/At`;
  revisions keep `AuthoredBy/At`, `ActivatedBy/At`; archive keeps `ArchivedBy/At`; each change is also logged (NLog, ids only).
  *Test [DB]* `ConnectorAuditColumnsTests`: run publish, deprecate, archive, activate, connection archive; assert each column is the
  acting user and time.

**Connections**

- **C18. Connection revisions with maker-checker.** Base URL, parameters, credential target and scope, cap change only through a new
  revision; activation by a different user with `connectors.publish`, under UPDLOCK and If-Match; SQL trigger repeats author != activator
  and immutability.
  *Test [DB]* `ConnectionRevisionTests`: (a) PUT on a connection cannot change base URL (field not accepted); (b) author activates own
  revision -> refused; (c) second Admin activates -> previous revision Superseded, `ActiveRevisionId` moved, same transaction; (d) direct
  SQL activation with `ActivatedBy = AuthoredBy` -> trigger error; (e) direct SQL update of an Active revision's `BaseUrl` -> trigger error.
- **C19. Runner uses the tool version's scope; changed connection refused.** At run time the session is opened with the tool version's
  `CredentialTargetType`/`CredentialScopeName`; if the active revision's pair differs -> `CONNECTION_CHANGED`, before any session or
  socket. Promotion applies the same rule.
  *Test [DB][HTTP]* `DefinitionToolRuntimeTests.ScopeChangeRefusedAsConnectionChanged`: publish tool, activate a revision with another scope,
  run -> refused, recording session provider shows no `OpenAsync`, loopback server saw no request; `PromotionGateDefinitionTests.ConnectionChanged`.
- **C20. Kill switches.** Archiving a definition (or a version to `Archived`) or a connection stops every later call (`DEFINITION_VERSION_NOT_PUBLISHED`,
  `CONNECTION_ARCHIVED`) and promotion; archive is single-person (`connectors.manage`) and idempotent.
  *Test [DB][HTTP]* `DefinitionToolRuntimeTests.ArchivedConnectionAndDefinitionRefused`.
- **C21. Base URL rules.** Absolute; scheme `https` (or `http` only when `Connectors:AllowInsecureHttp=true`, default false, never in
  Production); no userinfo, query or fragment; port in `Connectors:AllowedPorts` (default 443, plus 80 when http allowed); host not an
  IP literal in a private/reserved range; host on `AgentToolkit:AllowedHosts` at save (fast feedback) and at every connect (authoritative,
  existing `ConnectCallback`); length <= 2,048.
  *Test* `ConnectionBaseUrlRuleTests` theory: `ftp://`, `https://u:p@h/`, `https://h/?a=1`, `https://h/#x`, `https://h:8080/`,
  `https://10.0.0.1/`, `https://[::1]/`, `https://169.254.169.254/`, `http://h/` (flag off), host not allow-listed -> each refused with its code.
- **C22. Parameter schema cannot declare secrets.** A connection-parameters schema property whose name is secret-like (SecretLikeContent
  key rules), or that has `format: password` or `writeOnly: true`, is refused; parameter values must validate against the schema and C9.
  *Test* `ConnectorManifestValidatorTests.RefusesSecretConnectionParameters`; `ConnectionRevisionTests.ParametersValidatedAgainstSchema` [DB].
- **C23. Credential target and scope.** Target type must equal the engine's session target type (`HttpApi`); scope name `^[a-z0-9][a-z0-9._-]{0,99}$`
  and present in `registry.AllowedCredentialScopes`; both or neither.
  *Test [DB]* `ConnectionRevisionTests.RefusesUnknownScopeAndTargetType`.
- **C24. Tools reference only same-tenant, matching objects.** Tool draft save refuses (as `validation_failed` with the same message for
  foreign and missing) a definition version, connection or operation outside the caller's tenant, a connection whose definition differs
  from the version's, a connection with no Active revision; SQL trigger on `agents.ToolVersions` repeats the tenant and definition match
  via `agents.Tools.TenantId`.
  *Test [DB]* `DefinitionToolDraftTests`: tenant B connection / version ids; mismatched definition; direct SQL insert of a cross-tenant
  pin -> trigger error.
- **C25. Definition tools never take the legacy path.** CHECK constraint from D5; `ConnectorOperationKey = 'definition'` without the three
  columns is refused at save, publish, promotion and run; the binding chooses the definition path from the three columns only; the
  immutability trigger freezes them.
  *Test [DB]* `DefinitionToolDraftTests.CheckConstraint` (each invalid combination by direct SQL, including a URL in `OperationConfigJson`
  and `SideEffect='Write'`); `DefinitionToolRuntimeTests.DefinitionKeyWithoutColumnsRefused`; `ToolVersionImmutabilityTests` extended.
- **C26. Pin status rules.** New tool pins need a Published version; Deprecated stays runnable for existing pins; Draft and Archived are
  refused at save, publish, promotion and run.
  *Test [DB]* `DefinitionToolDraftTests.PinStatusRules` and `PromotionGateDefinitionTests.DefinitionVersionNotPublished`.

**Test connection**

- **C27. The Platform API never calls a data source or the Broker.** No `HttpClient` toward connection hosts is registered in the Platform
  API; the test-connection route only inserts a row; `AgentPlatform.PlatformApi` does not reference the HTTP engine's named client.
  *Test* `PlatformApiArchitectureTests.NoDataSourceEgress`: build the Platform API service provider and assert no `AgentToolkit.HttpEngine`
  or `AgentToolkit.HttpApiConnector` client and no `ICredentialBrokerClient` is resolvable; `ConnectionTestRouteTests` [DB]: POST creates a
  Pending row and a loopback server records zero requests until the Runner service runs.
- **C28. Reachability probe only, generic results.** The Runner loads tenant, connection and revision from ids, re-applies C21 and
  `OutboundUrlAllowlistPolicy`, performs one unauthenticated GET with redirects off and a 10 s timeout, reads no body beyond 0 bytes
  (drains up to 64 KiB then closes), and writes only `ResultCode` (`OK`,`HOST_NOT_ALLOWED`,`PRIVATE_ADDRESS`,`DNS_FAILED`,`CONNECT_FAILED`,
  `TLS_FAILED`,`TIMEOUT`,`HTTP_STATUS`,`REDIRECT_NOT_FOLLOWED`), `HttpStatus`, `ElapsedMs`, timestamps. No exception text, body, header
  or IP is stored or returned. No credential is requested.
  *Test [DB][HTTP]* `ConnectionTestServiceTests` (real Runner hosted service, real SQL): reachable 200; 302 to another host ->
  `REDIRECT_NOT_FOLLOWED` and the second host saw nothing; host off the list -> `HOST_NOT_ALLOWED` with no socket; private address ->
  `PRIVATE_ADDRESS`; slow server -> `TIMEOUT`; assert the row's columns hold no text other than the code; recording broker client saw no request.
- **C29. Test-connection limits.** One Pending/Running test per connection (filtered unique index); per tenant at most 10 requests per
  rolling minute (429); claim with `UPDLOCK, READPAST`; a claim older than 2 minutes becomes `Expired`; rows older than 30 days are deleted.
  *Test [DB]* `ConnectionTestLimitsTests`: second request while Pending -> 409; 11th in a minute -> 429; two Runner instances claim
  concurrently -> each row claimed once; stale claim -> Expired.

**Run time**

- **C30. Model fills declared parameters only.** Arguments validated by `ToolArgumentValidator` against the tool's derived schema, then
  against the operation's parameter definitions (types, enum, `maxLength` <= 1,024 per string, NonBacktracking pattern); undeclared keys
  refused; tool-fixed parameters are absent from the model schema and any model-supplied value for them is refused; no parameter location
  `header` or `body` exists.
  *Test* `DefinitionRequestBuilderTests.UndeclaredAndFixedParametersRefused`; [HTTP] `DefinitionToolRuntimeTests.FixedParameterWins`.
- **C31. URL assembly and origin check.** URL = `revision.BaseUrl` (trailing `/` trimmed) + expanded template; each path value
  `Uri.EscapeDataString`-encoded, and refused when empty, `.`, `..`, or containing control characters; query = declared names with encoded
  values. The result is parsed and must have exactly the base URL's scheme, host and port and a path that starts with the base path;
  otherwise `INVALID_REQUEST_TARGET` before any socket. Redirects are not followed (3xx -> `REDIRECT_NOT_FOLLOWED`).
  *Test* `DefinitionRequestBuilderTests.PathTraversalAndHostEscapeRefused` (values `..`, `.`, `../admin`, `a/b`, `%2e%2e`, `?x=1`, `#f`,
  `\r\nHost: x`, `//evil.example`, unicode dot variants) assert either refusal or a URL whose path stays under the base path with the value
  encoded as one segment; [HTTP] `DefinitionToolRuntimeTests.RedirectNotFollowed` with two loopback servers.
- **C32. Runner re-validates what it loads.** The definition path re-runs the manifest validator on the loaded `ManifestJson`, checks
  `ManifestSha256`, and requires the engine and provider in the Runner's in-process registry; failure -> `DEFINITION_INVALID`, nothing sent.
  *Test [DB]* `DefinitionToolRuntimeTests.TamperedManifestRefused`: disable the trigger in the test database, insert a POST operation or an
  absolute path into a Published manifest, re-enable; run -> refused, loopback saw nothing.
- **C33. Response, paging and time limits.** Byte cap (default 8 MiB, max 32 MiB) on the decompressed stream; `AutomaticDecompression` off;
  JSON depth 64; paging only as declared (`cursor` or `offset` query parameter, or `Link rel=next`); a next URL must pass C31's origin check;
  at most 10 pages and the record cap per call; total call budget = manifest timeout (<= 30 s) across all pages.
  *Test [HTTP]* `DefinitionPagingTests`: 20-page server stops at the cap and sets `truncated`; next link to another origin -> stops with
  `PAGING_ORIGIN_MISMATCH`; 9 MiB body -> `RESPONSE_TOO_LARGE` with peak allocation under 32 MiB; slow pages exceed the budget -> `TIMEOUT`.
- **C34. The 1,000-record hard cap.** Enforced in code (`effectiveCap` in D7, enumeration stops at cap+1), in SQL (`MaxRecordsPerCall` CHECK
  1..1000 on revisions; tool cap CHECK 1..1000), and in the validator (operation `limit` <= 1,000); `truncated = true` exactly when more
  records existed.
  *Test [DB]* `ResultShapingTests`: 1,500 records -> 1,000 kept, `truncated` true; exactly 1,000 -> `truncated` false; connection cap 10 ->
  10; tool cap 5 with connection 10 -> 5; direct SQL `MaxRecordsPerCall = 1001` -> CHECK error.
- **C35. Nothing sensitive in logs, traces, errors or step details.** The definition path logs host, status, record count, byte count and
  ids only; never full URL, query, parameter values, headers, response bodies or records. Error messages returned to the model or stored
  in step output contain codes and fixed text only. Spans carry no URL path/query (`url.full` not set; `server.address` only).
  *Test [HTTP]* `DefinitionToolLoggingTests`: run with a unique marker in a query value, a path value and a response record; capture NLog
  (memory target) and the activity listener; assert the marker appears nowhere; step output records contain the sample (redacted by the
  existing filter) but never the full record set.

**Artifacts**

- **C36. Model gets summary only above the threshold.** Above 50 records or 64 KiB the tool result has `columns`, `rowCount`, `truncated`,
  `sample` (<= 50 records and <= 64 KiB serialized), `artifactId`, and nothing else from the records.
  *Test [DB]* `ResultShapingTests.LargeResultGoesToArtifact`: 800 records -> result JSON size <= 64 KiB + envelope, sample 50, artifact row
  Committed with `RecordCount` 800; 60 KiB in 3 records -> artifact path by bytes.
- **C37. Keys only from validated GUIDs and run records.** `ArtifactKey` accepts only `Guid` values; the step segment is `NodeKey.FromNodeId`;
  tenant, project and run are read from `execution.RunHistory` joins inside the activity. Local backend: `Path.GetFullPath(root + key)` must
  start with the root plus separator, else refuse.
  *Test* `ArtifactKeyTests` (no string constructor exists: compile-time; node ids `../../x`, `a/b`, `C:\x`, `..\\..` map to GUID segments);
  `LocalArtifactStoreTests.RootContainment`; [DB] `ArtifactWriteTests.TenantProjectRunFromRunRecords`: tool arguments carry another
  tenant/run id; the stored row and key use the run's own ids.
- **C38. Envelope encryption with AAD binding; SSE on S3.** As Q5. No plaintext reaches any backend. A ciphertext moved under another
  artifact's key or row fails decryption. Hosts refuse to start without a valid active KEK. S3 puts carry the configured SSE header.
  *Test [DB]* `ArtifactEncryptionTests`: Local backend file bytes contain no plaintext marker; swap two artifacts' files (different tenants)
  -> both reads fail with `ARTIFACT_INTEGRITY` and nothing is returned; tamper one byte -> fail; KEK rotation: write with K1, activate K2,
  read old (K1) and new (K2), `--rewrap-artifact-keys` moves rows to K2, remove K1, all reads succeed; missing KEK for a row -> error;
  startup with a 16-byte or all-zero KEK -> host refuses. `S3ArtifactStoreTests` (runs only with `AGENTPLATFORM_TEST_S3_ENDPOINT`):
  object has SSE metadata and ciphertext only.
- **C39. Row before object; committed-only reads.** Write order Pending row -> put -> Committed. Readers (download, `read_artifact`,
  `artifactRef`) accept only Committed. Purge also deletes Pending rows older than 1 hour and their objects if present.
  *Test [DB]* `ArtifactWriteTests.CrashBetweenPutAndCommit`: fault-injecting store throws after put; row stays Pending, reads 404, purge
  removes object and marks Deleted.
- **C40. N9 database separation roles.** Migration creates `platform_api_restrictions` with DENY INSERT, UPDATE, DELETE on
  `connectors.ConnectorRegistry`, `ConnectorOperations`, `ConnectorCapabilities`, engine-provider rows, `artifacts.Artifacts`
  (API reads only), and DENY UPDATE on the result columns of `connectors.ConnectionTests`; and `runner_restrictions` with DENY INSERT,
  UPDATE, DELETE on `connectors.ConnectorDefinitions`, `ConnectorDefinitionVersions`, `Connections`, `ConnectionRevisions`,
  `artifacts.TenantArtifactSettings`, and DENY INSERT on `connectors.ConnectionTests`. `docs/network-isolation-design.md` login table
  updated by the Architect at merge (not on the branch) to name the roles.
  *Test [DB]* `DatabaseRoleSeparationTests`: create users WITHOUT LOGIN `t_api` (app_role + platform_api_restrictions) and `t_runner`
  (app_role + runner_restrictions); `EXECUTE AS USER`: `t_api` INSERT into ConnectorOperations -> permission error, SELECT works;
  `t_runner` INSERT into ConnectorOperations works (rolled back), UPDATE of a definition version -> permission error; clean up users.
- **C41. Artifact quotas.** Plaintext <= 16 MiB per artifact; per run <= 500 artifacts and 512 MiB; per tenant <= `Artifacts:MaxBytesPerTenant`
  (Committed, not Deleted); over any limit no artifact is written and the summary carries `artifactUnavailable: "<code>"`.
  *Test [DB]* `ArtifactQuotaTests` (limits lowered by configuration for the test).

**Model access, download, retention**

- **C42. Same tenant, project and run for model access.** `read_artifact` and `artifactRef` resolve an artifact only when its `TenantId`,
  `ProjectId` and `RunId` equal the current run's, it is Committed and not expired; otherwise the identical `artifact_not_found`.
  *Test [DB]* `ReadArtifactToolTests`: ids from another run of the same project, another project, another tenant, an expired and a
  Pending artifact -> identical result bytes; own artifact -> page returned.
- **C43. `read_artifact` page and budget.** Page <= 50 records and <= 64 KiB; per node visit <= 200 records and 256 KiB total; then
  `ARTIFACT_READ_BUDGET_EXHAUSTED`; each call uses one tool call from both caps; offered only when a definition-backed tool is pinned.
  *Test [DB]* `ReadArtifactToolTests.BudgetAndPaging`: 1,000-record artifact, model loop of 30 calls -> at most 200 records delivered;
  agent without definition tools -> tool not in the schema list and a call to it is `tool_not_allowed`.
- **C44. `artifactRef` stays inside activities.** Resolution only in the consuming node's activity; only node types with
  `acceptsArtifactRef` (`agent.invoke` summary, `transform` full); full content is never part of any activity result, orchestration
  input/output, step output or DTF history.
  *Test [DB]* `ArtifactRefBindingTests`: workflow with transform consuming a 1,000-record artifact; after the run, search
  `dt.History`/`dt.Payloads` (test schema) and step details for a marker present in record 999 -> absent; binding on `toolkit.http`
  -> refused at validation and promotion with `ARTIFACT_BINDING_NOT_SUPPORTED`; agent.invoke receives summary only.
- **C45. Exfiltration warning (hardening, non-blocking for publish).** Agent publish where the version pins a definition-backed tool and
  any Write tool returns a warning `READ_AND_WRITE_TOOLS_COMBINED`, shown in Agent Hub and logged; publish still requires the existing
  maker-checker.
  *Test [DB]* `AgentPublishWarningsTests.ReadAndWriteToolsCombined`.
- **C46. Reserved built-in tool name.** Tool create and tool publish refuse the name `read_artifact` (case-insensitive) with `TOOL_NAME_RESERVED`.
  *Test [DB]* `ToolNameReservedTests`.
- **C47. Download route.** Exactly D10: `artifacts.download` + `IProjectAccessPolicy` (+ Admin for project-less); same 404 for every
  refusal; full decrypt and tag check before the first byte; fixed headers; filename from the id only.
  *Test [DB]* `ArtifactDownloadRouteTests` (WebApplicationFactory against the test database): member with permission -> 200, body equals
  the stored records, all five headers exact; Viewer -> 403; non-member -> 404; foreign tenant, random id, Pending, Deleted, expired ->
  byte-identical 404s; tampered ciphertext -> 500-class error with zero body bytes sent (assert `Content-Length`/body empty).
- **C48. Download audit before response.** `artifacts.ArtifactAccessLog` (`ArtifactId`, `TenantId`, `UserId`, `At`, `Outcome`) row inserted
  before streaming; DENY UPDATE, DELETE to `app_role`; a failed insert means no content is sent.
  *Test [DB]* `ArtifactDownloadRouteTests.AuditWrittenBeforeBody` (fault-injected log writer -> 500 and no body) and `.AuditRowImmutable`.
- **C49. Least-privilege backend access.** Platform API uses a read-only `IArtifactReader` (no put/delete in its DI graph); in S3 the
  API identity has `s3:GetObject` only (documented IAM policy in `docs/connectors/artifact-store.md`, written by the builder); the Runner
  has no `ListBucket`.
  *Test* `PlatformApiArchitectureTests.ArtifactStoreIsReadOnlyInApi`: resolving `IArtifactStore` (writer) from the Platform API provider
  fails; only `IArtifactReader` resolves.
- **C50. Retention purge.** Runner hosted service under SQL lease `runner:artifact-purge`; selects Committed rows with
  `ExpiresAt <= now` or `CreatedAt + current RetentionDays <= now` (so lowering retention applies to existing artifacts), plus stale
  Pending rows; deletes the object by the key rebuilt from the row's GUID columns, then sets `Deleted`/`DeletedAt` (object missing is
  success); batches of 500. `RetentionDays` 1..365 set only by tenant Admin.
  *Test [DB]* `ArtifactRetentionTests`: expired artifact purged (file gone, row Deleted, reads 404); lowering retention from 30 to 1 purges a
  2-day-old artifact; two purge instances -> one holds the lease; settings PUT by a non-Admin -> 403.
- **C51. N3 demotion.** At Runner start, Builtin operations of a registered connector that are not in its embedded manifest become
  `Planned`; tools on them are then refused `OPERATION_NOT_AVAILABLE`; no row is deleted.
  *Test [DB]* `ConnectorRegistrationTests.UndeclaredBuiltinOperationDemoted`.
- **C52. Vendor neutrality and no committed secrets.** Only `AgentPlatform.Artifacts.S3` references `AWSSDK.*`; no `appsettings*.json`
  in the repo contains `SecretAccessKey`, `AccessKeyId` values, or `KeyEncryptionKeys` values; S3 static keys refused outside Development
  unless `Artifacts:S3:AllowStaticKeys=true`.
  *Test* `ArtifactsArchitectureTests.OnlyS3AdapterReferencesAwsSdk` (project reference graph) and `NoCommittedArtifactSecrets` (scan
  `src/**/appsettings*.json`); `S3CredentialSourceTests.StaticKeysRefusedOutsideDevelopment`.

## 8. Residual risks and escalations

Spec-level findings (escalated to the owner through the Architect; not implementation slips):

- **E1. Credential scope names are platform-wide, not tenant-bound.** `registry.AllowedCredentialScopes` has no `TenantId` (0029) and the Vault
  adapter maps `ScopeName` directly to a Vault role (`v1/database/creds/{ScopeName}`). With tenant-defined connections, two tenants that name
  the same allowed scope draw the same backend credential. Harmless today only because the Broker returns no secret material. **Before any
  secret-returning backend goes live, the Broker must namespace backend paths by tenant** (for example `{tenantId}/{scope}`), or allowed
  scopes must become per tenant. This chunk limits connections to operator-curated allowed scopes (C23) and must not add an API that lets
  a tenant add allowed scopes.
- **E2. Authenticated connectors do not authenticate yet.** The Broker issues metadata-only leases and `HttpApiSessionProvider` sets no
  `Authorization` header, so the `auth` block of a definition is declarative only. Until a Broker material path exists, the framework works
  only with APIs that need no credentials. The owner should know this before the data-engine chunks, which all need credentials.
- **E3. "S3 credentials from the Credential Broker" is not feasible as written** (Q1). Workload identity in production and user secrets in dev
  are proposed; the owner must accept or schedule a Broker platform-lease change.
- **E4. Model access to full results.** The brief says later steps read the full file and also that the model must not see full large
  results. Resolved by the `read_artifact` budget (200 records / 256 KiB per node visit, C43) and full content only for non-model nodes;
  owner may tune the budget.
- **E5. "Deleted with the run".** No run deletion exists in the platform. Artifacts are deleted by tenant retention only; when run deletion is
  built, it must purge the run's artifacts in the same job.
- **E6. Two people needed.** Definitions and connection revisions always need a second person with `connectors.publish`. A tenant with one
  Admin cannot publish connectors. Accepted as the cost of tenant-defined endpoints; the owner may decide to seed `connectors.publish`
  to another persona.

Residual risks after the controls:
- Platform-wide host allow-list: any tenant's connection may target any host the operator allowed for the platform (per-tenant lists
  come with `build-network-boundaries`).
- Prompt injection through returned data or imported descriptions; mitigated by tool-result-as-data, captured descriptions reviewed at
  tool publish, C45; not eliminated.
- An Approver and an Author in the same project can still collude to publish a tool over a tenant connection (existing tool maker-checker).
- Dev environments run as `sa`/Windows admin, so C40 DENYs do not bind there; only provisioned per-host logins make them effective.
- DTF activity retries can write duplicate artifacts for one call; they share the run's scope and expire by retention.
- The legacy `HttpApi` `request` path keeps reading whole bodies with `ReadAsStringAsync` (unchanged by owner direction); a follow-up should
  give it the same byte cap.
- `PrivateNetworkClassifier` does not classify NAT64 (`64:ff9b::/96`), 6to4 (`2002::/16`) or deprecated site-local (`fec0::/10`) embeddings;
  hardening follow-up for the Toolkit (affects both paths).

## 9. Sign-off conditions

The Security Architect signs off when: every control C1-C52 has its named test present and passing on the chunk database (or an equivalent
test the Security Architect accepts in writing); the D-amendments are implemented as written; E1-E6 are recorded in the ledger with the
owner's answer or as open; and the full backend and Console suites pass.

## 10. Sign-off 2026-11-18

Final Security Architect review of `feat/connector-framework` at `dd061dc2` (base master `05def219`), after the Security Engineer's
re-review sign-off at `ccb3c7b1`, QA closure of Q1-Q14 and the Architect's and Backend Developer's suite runs.

**Verdict: Sign-off.** No blocking findings. The conditions of section 9 are met, with the two accepted deferrals and one accepted
wording change below.

### 10.1 Deferrals

- **C44 transform: accepted.** `ArtifactBindingRule.AcceptingNodeTypes` holds only `agent.invoke`. Every other node type, `transform`
  included, is refused with `ARTIFACT_BINDING_NOT_SUPPORTED` at draft validation (`DefaultGraphStructuralValidator`) and at promotion
  (`PromotionGraphValidator`). A Runner test keeps the descriptor flag and the Registry set equal. The deferral fails closed: no node type
  receives full content in this release, which is narrower than D9 as written. **Condition:** adding any node type to the accepting set,
  and above all one that receives full content, is a security-relevant change. It needs Security Architect review and the original C44
  test: run a workflow that consumes a 1,000-record artifact with a marker in record 999, then search `dt.History`, `dt.Payloads` and
  the step details for the marker and assert it is absent.
- **S8 (no search of the DTF history store): accepted for this release.** Resolution happens only inside the `agent.invoke` activity
  (`AgentInvokeNodeExecutor`, `ArtifactRefResolver`), and no orchestration code touches artifacts. DTF input carries only the id.
  `ArtifactRefBindingTests` proves the boundary: the record-50 marker reaches neither the model request nor the node output, and the
  output stays under 8 KiB. Node output is also bounded by `MaxRecordedCalls` and `MaxRecordedCharacters` for every tool-call result.
  This includes `read_artifact` pages, which enter node output, and so history, by design, within the 200-record / 256 KiB budget per
  node visit (E4). Because no full-content consumer exists, the activity boundary is the only route into history, so the boundary test is
  sufficient. The history-store search becomes mandatory under the C44 condition above.

### 10.2 Follow-ups and wording

- **N1: follow-up, not blocking.** Fixed parameters (`agents.ToolVersions.FixedParametersJson`) can hold an opaque API key that the
  name/shape secret scan does not recognise. The value is stored in clear and shown to readers in the API and the Console. It is
  author-entered data under tool maker-checker, not a platform credential, and it is sent only to the connection's own origin. The real
  fix is the credential path (E2). Until then: tell authors in help and the tool editor that fixed parameters are not secret storage, and
  when E2 is resolved, refuse fixed values for any parameter that the manifest's `auth.placement` names.
- **N3: follow-up, not blocking.** The shared ceiling of 3,000 requests per minute per host lets five busy tenants rate-limit the others
  on the same host. This is an availability (noisy-neighbour) issue. It is not a confidentiality or integrity issue, and the call fails
  closed with `RATE_LIMITED`. Fair-share or per-tenant reservation belongs with `build-network-boundaries` (per-tenant host lists).
- **N4: follow-up, not blocking.** The breaker and window dictionaries in `HttpEngineResilience` are never evicted. Their size is bounded
  by tenants × platform-allow-listed hosts, so growth is slow and operator-limited. Add idle eviction.
- **S16: C27 wording amended.** The original test wording ("no `ICredentialBrokerClient` resolvable in the Platform API") cannot hold,
  because the Platform API already holds a Broker client for Assets (an earlier, approved chunk). C27 now reads: *the Platform API
  configures neither the `AgentToolkit.HttpEngine` nor the `AgentToolkit.HttpApiConnector` named client and resolves no
  `IConnectorRegistry`; the connector services (`IConnectionService`, `IConnectorDefinitionService`) depend on no Broker, `HttpClient` or
  `System.Net` type; the test-connection route only inserts a row.* `ConnectorFrameworkHttpTests.NoDataSourceEgress` proves the amended
  wording.

### 10.3 Spot-checks at `dd061dc2` (code read, tests run on `AgentPlatformCfw`)

- **C4/C18 maker-checker:** the author is refused under the lock in `ConnectorDefinitionService` and `ConnectionService.ActivateRevisionAsync`.
  The triggers in 0045 repeat publisher != author (50354) and activator != author (50365). CHECK constraints make `PublishedBy`/`ActivatedBy`
  NOT NULL for Published/Active rows, so a NULL publisher cannot bypass the trigger comparison.
- **C21/C31 SSRF:** `BaseUrlRule.Check` refuses userinfo, query, fragment, unlisted ports and private literals, and is re-run at call time.
  `DefinitionRequestBuilder` assembles the URL as text, checks each segment safe after decoding twice, then runs the origin check (scheme,
  IDN host, port, base path prefix, no dot or encoded-slash segment). Paging `Link` and cursor URLs pass the same check. Redirects are off,
  decompression is off, the body is read capped, and the egress policy is applied before the request and again in `ConnectCallback`.
- **C37/C38 keys and encryption:** `ArtifactKey` has a private constructor taking only Guids, and rejects empty values. AES-256-GCM is used
  with a per-artifact DEK and a KEK wrap under the same AAD (tenant|project|run|artifact). The hash is compared in constant time before
  decrypt. A missing KEK is an error, never a fallback. The key ring refuses keys that are not 32 bytes or are all zero.
- **C42 model access:** `ReadArtifactTool` and `ArtifactRefResolver` require the same tenant, run and run-attributed project, and a
  Committed, unexpired artifact. Every failure gives one identical result. The project comes from `SqlRunAttributionReader`, which filters
  by run and tenant and fails closed on no row.
- **C47/C48 download:** the route requires `artifacts.download`, then `IProjectAccessPolicy` (tenant Admin for project-less artifacts).
  Every case returns the same 404. The full decrypt and verify happen before the Granted audit row, and the audit row is written before
  any byte; an audit failure gives a 500 with an empty body. The five fixed headers are set and the filename is built from the id only.
  C49: the API resolves only `IArtifactReader`.
- Tests run green at `dd061dc2`: Artifacts 27 (+1 S3 skipped), Toolkit `DefinitionRequestAndShapingTests` 36, Runner
  `ArtifactRefBindingTests`/`DefinitionToolRuntimeTests`/read_artifact 20, Gateway `ArtifactRoutesHttpTests`/`ConnectorFrameworkHttpTests`
  92, Catalog connector SQL/service/role-separation 110, Registry `ArtifactBindingRuleTests` 9.

Hardening notes (not blocking, may join the follow-up list): Denied downloads write an audit row that unknown ids do not, which is a
small timing difference between "exists elsewhere" and "missing". A `read_artifact` budget lives per node execution, so a DTF activity
retry or a loop that revisits the node gets a fresh 200-record budget; this is within E4 as stated (per node visit).

### 10.4 Owner escalations (still open, unchanged)

E1 scope names not tenant-bound (must be fixed before any secret-returning backend); E2 no secret material reaches tools (authenticated
connectors do not authenticate yet); E3 S3 credentials from workload identity and user secrets, not the Broker; E4 `read_artifact` budget of 200
records / 256 KiB per node visit; E5 no run deletion, so artifacts go only by retention; E6 two people with `connectors.publish` needed per tenant.
