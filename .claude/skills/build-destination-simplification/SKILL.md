---
name: build-destination-simplification
description: Tier 10 (AP milestone, urgent) — one destination model. Approving a connection approves its host for its credential scope (no separate allowed-hosts step), one platform outbound setting replaces the per-engine server lists, and connection destinations become per-environment values, so a connection is three steps: vault login, create, approve.
---

# Build: Destination Simplification

## Order and depth
- **Urgent, owner 2026-11-20:** "this is why i mentioned its way to complicated. How are these going to used when migrating to different environments" then "yes queue it immediately, I cannot test this". Runs now, in parallel with `build-queue-consumer`, and must land before phase 2 of `build-ap-demo-lab`.
- Security depth: **threat model update** (it changes where credentials may be delivered). Run by the **Security Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer** (mandatory; any blocking finding is re-reviewed by its finder) and **QA Engineer**. At most two revision cycles.
- Test database: **AgentPlatformOwnerTest only** (owner rule: only Dev and OwnerTest exist; never create, recreate or drop a database).

## The problem (today, master `f727f5fd` or later)
A SQL Server connection must pass four separate things, each kept by hand in every environment:
1. a per-engine operator list in config: `RelationalEngine:AllowedServers`/`AllowedPorts` (and the same idea again as `AgentToolkit:AllowedHosts`, `EmailIntake:AllowedServers`/`AllowedPorts`, the browser's outbound list), in both the Platform API and the Runner;
2. the per-credential-scope allowed-hosts list (`security.CredentialScopeAllowedHosts`, one Admin adds, a second approves);
3. the credential scope in `registry.AllowedCredentialScopes` plus the secret in the vault;
4. connection approval by a second person.
Lists 1 and 2 answer the same question, and 2 and 4 ask a second person to approve the same destination. Nothing carries between Dev, UAT and Prod (ADR 0006: separate installations).

## Deliverables
1. **Approving a connection approves its destination.** The approval screen and API show the connection's destination (host and port, from the revision's base URL or relational/mailbox details) and its credential scope. Approving the revision adds that host and port to the scope's allowed-hosts list as Active, approved by the approver, in the same transaction (the existing table, trigger and binding rules stay; the adder is the submitter, the approver the connection approver, so the two-person rule holds). Revoking or archiving the connection does not silently remove a host other connections still use; removing a host stays an explicit Admin action.
   - The separate "add allowed host" Console step is no longer needed for connections; keep the Admin list screen for viewing and removing entries (and for hosts not tied to a connection, e.g. browser secure text).
   - Draft tests with the credential stay limited to the connection's own host, and are allowed for the Draft's own destination without a prior list entry only when that destination equals the destination of the revision being submitted (same rules as today: GET/HEAD, no cross-host redirects, rate limit, redaction, audit). Verify and keep every control of `docs/architecture/threat-models/connection-wizard.md` that still applies; supersede in writing the ones that change.
2. **One platform outbound setting.** Replace the per-engine operator lists with one `Outbound` section read by every engine (HttpApi, Relational, Mailbox/EmailIntake, Browser): allowed networks as host names, domain suffixes and CIDR ranges, and allowed ports. Development defaults allow loopback and the demo-lab ports (1433, 6633, 6610, 6620, 6626, 993, 6893), so a clean dev checkout needs no edits. Production ships empty (refuse all) and the operator sets it once per environment. The old keys keep working for one release as aliases, with a startup warning. The platform-database guard (S1), private-network rules and every per-engine safety rule stay.
3. **Destinations per environment.** A connection's destination fields (base URL; relational server, port and database; mailbox host and port) can name an environment value, so the same connection definition can be exported from Dev and imported into UAT or Prod with that environment's own values, and approved once there. Deliver: export and import of connections (definition, destination placeholders, credential scope name, never secrets), the per-environment values store or asset reference, and the approval on import. Keep it minimal; full release promotion of connections belongs to ADR 0006.
4. **Browser engine adopts the shared host policy** (the merged follow-up): replace the interim `ISecureTextHostGate` (start host only) with `ICredentialHostPolicy` through one adapter, honour port matching and refuse wildcards for secure text, add the `('Browser', scope)` catalog handling, and pass connection id and host to the Broker lease so a Browser scope with a list no longer refuses leases. Re-run the BE-C19 tests. N5 stays an open follow-up.
5. **Dev tooling and docs.** `scripts/dev-allow-hosts.ps1` becomes unnecessary for connections (approval fills the list); keep it only if something still needs it, otherwise remove it and its `dev-services-up` step. Remove the `RelationalEngine` dev keys added in `f727f5fd` once `Outbound` covers them. Update help pages (Add a connection, Connections, Connect a database, Start a workflow from an email inbox, Browser automation), `docs/secrets.md`, `docs/local-development.md`, `docs/platform-status.md`, `docs/implementation-log.md` and the test guide.

## Definition of done
- In Development on a fresh master checkout: create a SQL Server connection to `localhost\SRI` (port 1433) with a vault login, test it, approve it with a second person, and read through it from a run, with no config edit, no allowed-hosts entry and no script.
- A credential is never delivered to a host that no approved connection or Admin entry put on its scope's list (tests for HTTP, SQL, mailbox, browser secure text), and every approval and delivery is audited through `IAuditWriter`.
- One `Outbound` setting governs all engines; the old keys work as aliases with a warning; production with no setting refuses every destination.
- Export a connection from one tenant or database and import it into another with different destination values; the import needs approval before use.
- Full AgentRunner suite plus CredentialBroker, CredentialHosts, AgentCatalog, AgentToolkit, RelationalEngine, EmailIntake, BrowserEngine (live, with Chromium) and WebApiGateway, and the Console vitest and build, on AgentPlatformOwnerTest. A failure that passes alone is reported with both results.

## Do not
- Do not weaken the two-person rule, the vault and Broker path, read-only logins, the platform-database guard, redaction or audit.
- Do not add a switch that turns host checks off.
- Do not create, recreate or drop any database; do not edit AgentPlatformDev.
