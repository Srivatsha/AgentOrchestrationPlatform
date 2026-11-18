---
name: build-connector-credentials
description: Tier 10 — connectors authenticate for real. Credential scope names become tenant-bound (E1), and secrets are delivered from the vault, through the Credential Broker, to connector calls at run time (E2), never stored in definitions, tools or prompts.
---

# Build: Connector Credentials

## Tier & order
- Tier 10. **Order:** after `build-vault-secrets`, before the data engines (database logins need it).
- Security depth: **full threat model**. Run by the **Security Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Source of truth: owner decisions, 2026-11-18 (connector framework escalations)
- **E1:** credential scope names are not tenant-bound today. Fix this before any Broker backend returns real secrets.
- **E2:** no secret material reaches tools yet, so authenticated connectors don't authenticate. Plan E1 and E2 together, after the Credential Broker has a real vault backend (`build-vault-secrets`).

## Added by the owner, 2026-11-18 (vault-secrets escalation E1)
- **The Credential Broker authenticates every caller, app to app, with client credentials.** Today its routes authenticate no caller and rely on network isolation alone (spec §11). Callers (the Runner) get a token through an OAuth 2.0 client-credentials style flow: a service client id plus a secret or signed assertion, both from the vault, never in config. The Broker checks the token, the audience and a `svc.*` permission (for example `svc.credentials.lease`, `svc.credentials.revoke`) from `tenancy.ServiceAccounts`/`ServicePermissions`, and refuses user tokens. Reuse the existing service-token seam (RS256/ES256, key from the vault) rather than adding a second token system.
- **A persisted lease record:** every issued credential is written to a lease table (run, tenant, target, role, expiry, revoked at) before it is returned, so no credential is ever unrevocable, and revoke checks the record. Tests prove an unauthenticated call, a user token and a missing permission are refused, and that a failed record write issues nothing.

## Deliverables
1. **Tenant-bound scopes (E1):**
   - a credential scope is always resolved as (tenant, scope name);
   - connections, tools and Broker leases carry the tenant;
   - one tenant can never lease another tenant's secret, even with the same scope name;
   - migrate existing scope references.
2. **Secret delivery (E2):**
   - at run time the Runner leases the connection's credential from the Broker (run-scoped, short-lived) and applies it per the manifest's `auth` placement: header, query or basic auth for HTTP; the database login for the data engines later;
   - the secret never enters model context, step inputs or outputs, logs, traces or artifacts;
   - leases are revoked at step end.
3. **Credentialed Test connection:** the Runner probe uses the leased credential; results stay generic (OK, unauthorised, unreachable).
4. **Fixed parameters (N1):** refuse a fixed parameter that targets the manifest's `auth.placement` parameter, and update editor and help text ("not secret storage").
5. **Console:** connection credential scope selection by name (tenant-scoped), and a clear note that the secret lives in the vault.

## Definition of done
- Tests:
  - cross-tenant lease refusal with identical scope names;
  - the secret applied to the outgoing request (loopback test server) and never recorded anywhere (logs, telemetry, step details, artifacts);
  - lease revoked after the step;
  - credentialed test connection;
  - the N1 refusal.
- The full AgentRunner suite plus the touched suites pass. Security Architect sign-off.

## Isolation
- Branch `feat/connector-credentials`, worktree `C:\wt\creds`, database `AgentPlatformCreds`, ports 71xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`.
