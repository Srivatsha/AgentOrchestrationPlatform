---
name: build-destination-simplification
description: Tier 10 (AP milestone, urgent) — remove in-product allowed-hosts lists and per-engine server lists. A credential goes only to the destination of the connection a second person approved; a few fixed protections stay in code; network egress is the enterprise network's job. Browser secure text types a Credential asset from the vault. A connection becomes: vault login, create, approve, use.
---

# Build: Destination Simplification (no in-product host lists)

## Order and depth
- **Urgent, owner 2026-11-20:** "it should be a simple platform, easy navigatable and config without compromising security. All these allowed hosts will be part of any enterprise network and does not need to enforced on this product"; "I cannot test this"; "browser typing should be read the credential assets from the vault. similar what uipath offers". Runs now beside `build-queue-consumer`; must land before phase 2 of `build-ap-demo-lab`.
- Security depth: **threat model update**, recorded as the owner's decision. Run by the **Security Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer** (mandatory; a blocking finding is re-reviewed by its finder) and **QA Engineer**. At most two revision cycles.
- Test database: **AgentPlatformOwnerTest only** (only Dev and OwnerTest exist; never create, recreate or drop a database; never touch AgentPlatformDev).
- **Priority inside the chunk:** deliverables 1, 2 and 5 first (the owner's SQL Server path), then 3 and 4.

## The decision
Network egress control belongs to the enterprise network (firewalls, proxies, network policy). The product enforces no host lists. What the lists really protected, a credential reaching a host nobody approved, is kept by binding: **a credential is delivered only to the destination of the connection a second person approved.** Changing a connection's destination makes a new revision that needs approval again.

## Deliverables
1. **Bind credentials to the approved connection's destination.**
   - The Credential Broker takes host and port from the connection's Active revision (relational details, mailbox details or base URL), never from the request, and issues the credential only for that destination. The Runner keeps checking the actual socket destination before sending the credential (`CredentialBoundHost`, `BoundServer`, `LOGIN_HOST_MISMATCH`); only the source of the allowed destination changes, from a list to the revision.
   - A credential scope shared by several connections is delivered to each approved connection's own destination only.
   - Draft tests: a credential is used only against the Draft's own destination, only after the revision is submitted for approval, with the existing guards (GET/HEAD for HTTP, no cross-host redirects, rate limit, redaction, audit). Reachability probes without a credential stay as today.
2. **Remove the lists.**
   - Remove enforcement of `RelationalEngine:AllowedServers`/`AllowedPorts`, `EmailIntake:AllowedServers`/`AllowedPorts`, `AgentToolkit:AllowedHosts`, `Connectors:AllowedPorts` and the browser's outbound host list; ignore the keys if present (log once that they are no longer used).
   - Retire the per-scope allowed-hosts feature: stop reading `security.CredentialScopeAllowedHosts` and `CredentialScopeHostBindings`, remove the `/api/v1/credential-scopes/.../allowed-hosts` routes, the Console screens and the `credentials.hosts.manage` permission. Leave migration 0053's tables in place, deprecated and unread (no drop in this chunk). Existing audit event types stay readable.
   - Replace `ICredentialHostPolicy`'s decision table with the binding rule of deliverable 1; remove `ConfigurationCredentialHostPlatformList`, and simplify `DatabaseTargetPolicy`, `MailboxTargetPolicy`, `BrowserEgressPolicy`, `OutboundUrlAllowlistPolicy` and `ConnectorEgressPolicy` to the fixed protections below.
3. **Fixed protections, in code, no configuration and no off switch:**
   - never connect to the platform's own endpoints (the S1 guard by resolved server identity for databases; the Platform API, Broker and platform database for HTTP and browser);
   - refuse cloud metadata and link-local addresses (169.254.0.0/16, fd00:ec2::254 and equivalents) everywhere;
   - loopback is allowed **only in Development**, as a fixed rule (so `localhost\SRI`:1433 works on a fresh dev checkout), and refused in every other environment;
   - private and intranet addresses are allowed (enterprises connect to internal servers);
   - keep IP-shorthand and IDNA normalisation, DNS-rebind checks at connect time, no cross-host redirects, read-only logins, redaction and audit.
4. **Browser secure text types a Credential asset** (owner: like UiPath credential assets).
   - A `type_into` secure text step names a **Credential asset** (assets service, Credential type: a pointer to a vault scope, never a stored secret), fixed on the tool, never chosen by the model. At the moment of typing the Runner resolves the asset, leases the secret from the Broker for the run's tenant and project, types it, and revokes the lease; the value never reaches the model, logs, traces or screenshots (masking and trace rules stay).
   - Fixed protection, no list: the secret is typed only on the browser connection's own approved site (the origin of its start URL, checked at the moment of typing in every frame, as today). Recommended by the coordinator so an injected page cannot harvest it; the owner may override.
   - Replace the interim `ISecureTextHostGate`; pass connection id and destination to the Broker lease. Re-run the BE-C19 tests (restated for the asset model). N5 stays an open follow-up.
5. **Dev tooling and docs.** Remove `scripts/dev-allow-hosts.ps1` and its `dev-services-up` step, and the `RelationalEngine` keys added to both `appsettings.Development.json` files in `f727f5fd`. Update help pages (Add a connection, Connections, Connect a database, Start a workflow from an email inbox, Browser automation, Assets), `docs/secrets.md`, `docs/local-development.md`, `docs/platform-status.md`, `docs/implementation-log.md` and the test guide. Supersede in writing the connection-wizard threat model's allowed-hosts design (D7, sections 5.1 and 5.2, residual risk R-W3) and BE-C19, recording the owner's decision and the residual risk (outbound reach is limited by second-person approval plus the fixed protections; network egress is the enterprise network's).

## Definition of done
- On a fresh master checkout in Development: create a SQL Server connection to `localhost\SRI` (port 1433) with a vault login, test it, approve it with a second person, and read through it from a run, with **no config edit, no list entry and no script**.
- A credential is never delivered to any destination other than its approved connection's (tests for HTTP, SQL, mailbox and browser secure text, including a destination changed in a Draft and a shared scope), and every approval, delivery and refusal is audited through `IAuditWriter`.
- Metadata and link-local addresses are refused in every environment, loopback outside Development is refused, and the platform's own endpoints are refused, with no setting that changes this.
- No allowed-hosts screen, route, permission or config key remains in use.
- Full AgentRunner suite plus CredentialBroker, CredentialHosts (or its replacement), AgentCatalog, AgentToolkit, RelationalEngine, EmailIntake, BrowserEngine (live, with Chromium), WebApiGateway and PlatformApi, and the Console vitest and build, on AgentPlatformOwnerTest. A failure that passes alone is reported with both results.

## Do not
- Do not weaken the two-person rule, the vault and Broker path, read-only logins, redaction or audit.
- Do not add any setting that turns the fixed protections off.
- Do not drop migration 0053's tables in this chunk.
- Do not create, recreate or drop any database; do not edit AgentPlatformDev.
