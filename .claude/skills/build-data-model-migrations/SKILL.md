---
name: build-data-model-migrations
description: Tier 1 — turn the normalized schema in data-model-specification.md into real, versioned EF Core / SQL migrations across all nine schemas.
---

# Build: Data Model Migrations

## Tier & dependencies
- Tier: 1 (parallel with `multitenancy-library`, `observability-library`)
- Depends on: Tier 0 sign-off
- Blocks: every Tier 2 chunk (all of them read or write this schema)

## Known gotcha from Tier 0

`build-walking-skeleton`'s "Findings fed back from implementation" section (bottom of its own `SKILL.md`) found that ASP.NET Core templates default to `<InvariantGlobalization>true</InvariantGlobalization>`, which breaks `Microsoft.Data.SqlClient` with a `CultureNotFoundException` at connection-open time. If this chunk ships any host/executable that opens a real SQL connection (a migration runner, a seed-data CLI), check that setting before you hit the same wall.

## Source of truth
- `planning/data-model-specification.md` — full DDL (§4), normalization rationale (§5), integrity rules (§6), data dictionary (§8)
- `planning/data-model-specification.html` — ER diagrams, for visual cross-check against the migration output

## Scope
Stand up all nine schemas (`ref`, `tenancy`, `registry`, `execution`, `hitl`, `security`, `knowledge`, `connectors`, `observability`) as real, applied migrations — not just the DDL text already written, but a migration tool's version of it (EF Core migrations if the services use EF Core, or a SQL-first migration tool otherwise), plus the seed data for every `ref.*` lookup table.

## Deliverables
- [ ] One migration (or migration set) per schema, applied in dependency order (`ref` and `tenancy` first, since nearly everything else FKs into them)
- [ ] `ref.*` lookup tables seeded exactly as specified (§4.0), including the `IsTerminal`/`IsImmutable` flags
- [ ] The `WorkflowVersions` immutability trigger (§6) implemented and included in the migration
- [ ] Database role grants applied per §6: `UPDATE`/`DELETE` explicitly denied on `security.CredentialAuditLog` and `registry.PromotionHistory` for the application role
- [ ] A seed/fixture script for local development (a dev tenant, a dev user, a handful of `ConnectorRegistry` rows) — this is what `build-walking-skeleton` and every Tier 2 chunk's local dev loop will run against

## Definition of done
- [ ] Migration runs clean against an empty database and is idempotent (re-running it is a no-op, not an error)
- [ ] Every FK in §4 is present and enforced — spot-check against the ER diagrams in the `.html`, they should draw nothing the migration doesn't also create
- [ ] The immutability trigger is tested: an `UPDATE` to `GraphDocument` on a `Promoted` version fails; on a `Draft` version succeeds
- [ ] The denied-grants test is real: connecting as the application role and attempting `UPDATE`/`DELETE` on `CredentialAuditLog` fails with a permissions error, not just "nobody does this in the code"
- [ ] Migration tested against a populated (not empty) database before being called done, per the checklist in `data-model-specification.md` §7

## Do not
- Do not add columns or tables not in the spec without updating `data-model-specification.md` first — this file is the source of truth other chunks are coding against; drift here breaks them silently
- Do not skip the `ref.*` seed data "for now" — several Tier 2 chunks (Registry, Runner) have FK dependencies on it from day one
