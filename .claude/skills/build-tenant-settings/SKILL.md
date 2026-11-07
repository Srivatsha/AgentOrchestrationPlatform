---
name: build-tenant-settings
description: Tier 9 — tenant settings in the Console: quotas, LLM budget, promotion policy, and a read-only view of model routing.
---

# Build: Tenant Settings

## Tier & dependencies
- Tier: 9
- Depends on: `build-permission-enforcement`, `build-llm-gateway`, `build-workflow-registry`
- Blocks: nothing currently planned

## Source of truth
- `planning/data-model-specification.md`: `tenancy.TenantQuotas` and `registry.TenantPromotionPolicy`
- `planning/component-technical-specification.md` §§4, 9, and 23

## Deliverables
- [ ] New `tenant.manage` permission, seeded for Admin
- [ ] Settings API for run and credential quotas, and the token budget, with current usage
- [ ] Promotion policy view and edit, showing the per-environment `RequiresSeparateApprover` rule as read-only
- [ ] Manage `registry.AllowedCredentialScopes`, which the promotion gate now requires and which has no UI
- [ ] Read-only model routing view, with no provider keys
- [ ] Settings page

## Definition of done
- [ ] Each setting change is proven to take effect in the enforcing service
- [ ] Invalid values are refused with clear errors
- [ ] A change records who made it and when
- [ ] No provider key appears in any response, and a test checks this
- [ ] Full test suites pass

## Do not
- Do not build tenant creation here
- Do not let a tenant admin weaken maker-checker unless the promotion policy already allows it
