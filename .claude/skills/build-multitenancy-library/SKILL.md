---
name: build-multitenancy-library
description: Tier 1 — the shared cross-cutting library every service references for tenant resolution and data isolation.
---

# Build: Multi-Tenancy Library

## Tier & dependencies
- Tier: 1 (parallel with `data-model-migrations`, `observability-library`)
- Depends on: Tier 0 sign-off
- Blocks: every Tier 2 service (each one wires this in at startup)

## Source of truth
- `planning/component-technical-specification.md` §12 — `ITenantContextAccessor`, `ITenantResolutionStrategy`, EF Core filter extension, full XML-doc'd contracts
- `planning/data-model-specification.md` §6 — the tenant-scoping chain this library enforces

## Scope
A NuGet-packageable library (not a service) implementing tenant resolution middleware, an ambient tenant-context accessor, and the EF Core global-query-filter extension. Every other Tier 2 service takes a dependency on this package rather than rolling its own tenant-scoping logic.

## Deliverables
- [ ] `ITenantContextAccessor` and its middleware-populated implementation
- [ ] At least the claim-based `ITenantResolutionStrategy`; leave the pipeline open for subdomain/header strategies per the OCP note in the spec
- [ ] `TenantQueryFilterExtensions.ApplyTenantFilters` — an EF Core `ModelBuilder` extension any service's `DbContext` calls in one line
- [ ] A startup-time check that fails fast if any entity implementing `IHasTenant` doesn't have the filter applied — this is what makes the isolation guarantee enforceable, not just documented
- [ ] Quota-check helpers reading `tenancy.TenantQuotas` (active-run count, daily token count, credential-lease rate)

## Definition of done
- [ ] Resolution strategy order is fixed and documented in the package's own README, not left implicit
- [ ] A request that resolves to no tenant is rejected outright — no default-tenant fallback exists anywhere in this library
- [ ] Isolation test (per `component-technical-specification.md` §12 Testing checklist): seed two tenants' data against a real `DbContext` using this library, query as tenant A, assert zero rows from tenant B come back — run this against every entity implementing `IHasTenant`, not a sample
- [ ] `IgnoreQueryFilters()` usage is grep-able platform-wide (this library should make that pattern easy to search for, e.g. by convention or a Roslyn analyzer if time allows)

## Do not
- Do not let this become a service with its own database calls beyond reading `tenancy.*` — it's a library other services host, not something they call over the network
- Do not hardcode a resolution strategy order that a consuming service can silently override per-request
