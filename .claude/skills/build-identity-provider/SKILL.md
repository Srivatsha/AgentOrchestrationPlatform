---
name: build-identity-provider
description: Tier 7 — Keycloak behind a provider-neutral OIDC seam on the backend: token validation, identity mapping, invitations, and service tokens.
---

# Build: Identity Provider Integration (backend)

## Tier & dependencies
- Tier: 7 — run alone; it changes how every authenticated request resolves
- Depends on: `build-permission-enforcement`, `build-multitenancy-library`, `build-identity-access-service`, `build-devops-infrastructure`
- Blocks: `build-console-sign-in`

## Source of truth
- `planning/component-technical-specification.md` §20 and §23
- `src/WebApiGateway/AgentPlatform.WebApiGateway.Api/Auth/JwtOptions.cs`, the placeholder this replaces

## Scope
Keycloak is the first provider, reached only through standard OIDC, so switching provider is a configuration and data-mapping task. Authorization already moved to personas in `build-permission-enforcement`. Console sign-in is `build-console-sign-in`.

## Deliverables
- [ ] Keycloak and its own database in `docker-compose.yml`, with a dev realm and one test user per persona; `dev-up` waits for its health endpoint; docs updated
- [ ] OCP or Kubernetes manifests with backup, upgrade, and high-availability guidance
- [ ] One shared authentication setup for the Gateway, Registry, and Approvals API, driven only by configuration
- [ ] `IExternalIdentityMapper` and `ICallerIdentityResolver`, with every `sub` reader moved to the resolved caller
- [ ] `tenancy.UserIdentities`, `tenancy.TenantIdentityMappings`, and `tenancy.TenantInvitations`, with a backfill from `IdentityProviderSubject`
- [ ] First-Admin bootstrap command
- [ ] `IIdentityDirectory` with a Keycloak adapter
- [ ] `IServiceTokenProvider` replacing the Registry's and Runner's hand-signed tokens, with the acting-tenant rule in §20

## Definition of done
- [ ] **Switch test:** the identity integration suite passes against a second OIDC issuer with only configuration and mapping rows changed
- [ ] Grep finds no `Keycloak` outside its adapter, configuration, deployment files, and docs
- [ ] Grep finds no `FindFirst("sub")` or literal `tenant_id` claim read outside the shared setup
- [ ] Unlinked users, unverified emails, unmapped tenants, and non-members all fail closed
- [ ] A fired trigger starts a run with a client-credentials token, and a service client cannot act for another tenant
- [ ] Full backend test suite passes, and `dev-up` runs end to end with Docker running

## Do not
- Do not use `sub`, email, or any provider value as the platform `UserId`
- Do not link accounts on an unverified email, or create membership because a valid token arrived
- Do not let a user token set the acting tenant
- Do not add a custom wrapper around OIDC itself
