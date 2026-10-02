---
name: build-assets-service
description: Tier 4 — typed, named config values (UiPath's "Assets"); Credential-type rows are pointers into the Credential Broker only, never a second secrets store.
---

# Build: Assets Service

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`, `build-credential-broker` (Tier 2, `Approved` — `GetCredentialAsync` delegates to its real `ICredentialBroker`)
- Blocks: `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §17 — `IAssetReader`, `IAssetWriter`
- `planning/component-technical-specification.md` §11 — `ICredentialBroker`, the contract this chunk delegates to, never reimplements
- `planning/data-model-specification.md` §4.1 — `assets.Assets`

## Scope
Own `assets.Assets`. This service stores non-secret typed values (`Text`/`Integer`/`Bool`/`Json`)
directly and a `CredentialScope` pointer string for `Credential`-type rows only — it never stores,
logs, or returns a raw secret value itself. `GetCredentialAsync` is a thin pass-through to the
existing `ICredentialBroker.RequestAsync`; this chunk adds no new audit trail of its own for that
call (the Broker's own `IAuditLogger` is the only record, per its chunk's own "insert-only audit"
rule — do not write a second log that could drift from it).

## Deliverables
- [ ] `IAssetReader`'s typed getters (`GetTextAsync`/`GetIntegerAsync`/`GetBoolAsync`/`GetJsonAsync`) — project-level row shadows tenant-level row of the same name; falls back to tenant-level only when no project-level row exists; throws `AssetNotFoundException` when neither exists (never a silent default)
- [ ] `AssetTypeMismatchException` thrown by name (naming both stored and requested type) when a getter is called against a differently-typed row
- [ ] `IAssetReader.GetCredentialAsync` — resolves this asset's `CredentialScope`, delegates entirely to the real `ICredentialBroker.RequestAsync`, returns its `CredentialLease` unchanged
- [ ] `IAssetWriter` — typed upserts plus `UpsertCredentialPointerAsync` (stores only a scope name, never accepts a secret value as a parameter) and `DeleteAsync`

## Definition of done
- [ ] Override test: a project-level `Text` asset shadows a tenant-level one of the same name; a sibling project without its own override still reads the tenant-level value
- [ ] Type-mismatch test: `GetIntegerAsync` against a `Text`-typed row throws `AssetTypeMismatchException`, never coerces or returns a default
- [ ] `GetCredentialAsync` is covered by a real integration test against the actual `ICredentialBroker` implementation from `build-credential-broker`, not only a fake substituted in test setup — per architect.md 6a, the exact trap that shipped `EfPromotionPolicyProvider` broken in Tier 2
- [ ] Schema inspection confirms `assets.Assets` has no column capable of holding a raw secret — this is a grep/schema check the Architect runs directly, not a claim taken on report

## Do not
- Do not add any column to `assets.Assets` that could hold a secret value for a `Credential`-type row — the only value column for that type is the scope-name string
- Do not implement a second audit log for `GetCredentialAsync` calls — the Credential Broker's own `IAuditLogger` is the single record
- Do not accept a raw secret value as a parameter anywhere on `IAssetWriter` — `UpsertCredentialPointerAsync` takes a scope name that must already exist in the Broker's own scope catalog
