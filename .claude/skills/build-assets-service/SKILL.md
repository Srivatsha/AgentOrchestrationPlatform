---
name: build-assets-service
description: Tier 4 — typed, named config values (UiPath's "Assets"); Credential-type rows are (TargetType, ScopeName) pointers into the Credential Broker only, never a second secrets store.
---

# Build: Assets Service

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`, `build-credential-broker` (Tier 2, `Approved` — `GetCredentialAsync` delegates to it over HTTP); codes against `build-identity-access-service`'s `IPermissionChecker` interface signature (also Tier 4) without blocking on its completion
- Blocks: `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §17 — `IAssetReader`, `IAssetWriter`, including the **2026-10-02 correction** in the Responsibility section — read it before starting, it changes the shape of the Credential pointer from the original draft
- `planning/component-technical-specification.md` §11 — `ICredentialBroker`/`CredentialScope`, the real contract this chunk delegates to
- `planning/data-model-specification.md` §4.1 — `assets.Assets` (as corrected: `CredentialTargetType`/`CredentialScopeName`, two columns, not one)
- `src/AgentRuntime/AgentPlatform.AgentRuntime.Application/Interfaces/ICredentialBrokerClient.cs` and `src/AgentRuntime/AgentPlatform.AgentRuntime.Infrastructure/ExternalServices/HttpCredentialBrokerClient.cs` — the precedent pattern this chunk's own Broker delegation follows (own interface, own HTTP client, own mirror types — never a direct reference to the Broker's assembly)

## Scope
Own `assets.Assets`. This service stores non-secret typed values (`Text`/`Integer`/`Bool`/`Json`)
directly and a `(CredentialTargetType, CredentialScopeName)` pair for `Credential`-type rows only —
it never stores, logs, or returns a raw secret value itself, and it never validates that pair
against any catalog of its own (none exists to validate against — see §17's correction).
`GetCredentialAsync` builds a `CredentialScope` from the stored pair and calls this chunk's own
`ICredentialBrokerClient` (mirroring Agent Runtime's pattern exactly); this chunk adds no new audit
trail of its own for that call (the Broker's own `IAuditLogger` is the only record).

This chunk also adds its own new migration script — no other chunk creates `assets.Assets` for it.
Coordinate the script number with the other three Tier 4 chunks writing into the same shared,
sequentially-numbered `src\DataModel\AgentPlatform.DataModel.Migrations\Scripts\Schema\` folder: `0014` is
reserved for `build-projects-service` (it must apply first — `assets.Assets.ProjectId` FKs
`projects.Projects`). Re-check the folder fresh immediately before committing to a number rather
than assuming `0015` is still free by the time you look.

## Deliverables
- [ ] `IAssetReader`'s typed getters (`GetTextAsync`/`GetIntegerAsync`/`GetBoolAsync`/`GetJsonAsync`) — project-level row shadows tenant-level row of the same name; falls back to tenant-level only when no project-level row exists; throws `AssetNotFoundException` when neither exists (never a silent default)
- [ ] `AssetTypeMismatchException` thrown by name (naming both stored and requested type) when a getter is called against a differently-typed row
- [ ] `IAssetReader.GetCredentialAsync` — builds a `CredentialScope(targetType, scopeName)` from the stored pair, delegates entirely to this chunk's own `ICredentialBrokerClient.RequestAsync`, returns its `CredentialLease` unchanged; never pre-validates the pair itself
- [ ] `IAssetWriter` — typed upserts plus `UpsertCredentialPointerAsync(name, projectId, targetType, scopeName)` (stores only the pair, never accepts a secret value as a parameter) and `DeleteAsync`
- [ ] `IAssetWriter` mutations call through `IPermissionChecker.HasPermissionAsync` for `assets.manage` before writing — code against that interface's signature now, per `build-identity-access-service`'s own brief
- [ ] New migration script: `CREATE SCHEMA assets`, the `assets.Assets` table (two credential columns, per the corrected DDL), `ref.AssetTypeCodes` seed, and an `app_role` grant on the new schema (mirror `Scripts\Schema\0011_SecurityGrants_AppRole.sql`'s one-`GRANT`-per-schema pattern in this chunk's own script — never edit `0011` itself)

## Definition of done
- [ ] Override test: a project-level `Text` asset shadows a tenant-level one of the same name; a sibling project without its own override still reads the tenant-level value
- [ ] Type-mismatch test: `GetIntegerAsync` against a `Text`-typed row throws `AssetTypeMismatchException`, never coerces or returns a default
- [ ] `GetCredentialAsync` is covered by a real integration test against an actually-running Credential Broker process through this chunk's own `ICredentialBrokerClient` — not an in-process reference to the Broker's assembly, and not only a fake substituted in test setup — per architect.md 6a, the exact trap that shipped `EfPromotionPolicyProvider` broken in Tier 2
- [ ] A real unauthorized-caller test confirms `IAssetWriter` mutations are rejected server-side when the caller lacks `assets.manage`
- [ ] Schema inspection confirms `assets.Assets` has no column capable of holding a raw secret — this is a grep/schema check the Architect runs directly, not a claim taken on report
- [ ] Running the full migration script set against a database already at the Tier 3 baseline is idempotent

## Do not
- Do not add any column to `assets.Assets` that could hold a secret value for a `Credential`-type row — the only value columns for that type are `CredentialTargetType`/`CredentialScopeName`
- Do not implement a second audit log for `GetCredentialAsync` calls — the Credential Broker's own `IAuditLogger` is the single record
- Do not accept a raw secret value as a parameter anywhere on `IAssetWriter`
- Do not invent a validation step for `UpsertCredentialPointerAsync` against some assumed "scope catalog" — none exists; an unauthorized pointer Denies fail-closed the first time `GetCredentialAsync` is actually called for a real run, which is the correct and only enforcement point
- Do not take an in-process `ProjectReference` on any Credential Broker assembly — talk to it only through this chunk's own `ICredentialBrokerClient` over HTTP, per §11's "never co-located" deployment rule
