---
name: build-agent-catalog
description: Tier 10 — reusable, versioned Agent and Tool definitions: schema, services, publish rules, and Gateway API.
---

# Build: Agent Catalog (definitions and API)

## Tier & dependencies
- Tier: 10
- Depends on: `build-permission-enforcement`, `build-workflow-registry`, `build-agent-toolkit`
- Blocks: `build-agent-invoke`, `build-library-console`

## Source of truth
- `planning/component-technical-specification.md` §21 and §23
- `planning/data-model-specification.md`, which gains the `agents` schema

## Scope
Definitions only. Running an agent is `build-agent-invoke`, and its UI is `build-library-console`.

## Deliverables
- [ ] `AgentPlatform.AgentCatalog.{Domain,Application,Infrastructure}`, hosted through new Gateway controllers
- [ ] `agents.*` tables and a real migration, added to the data model spec (`.md` and `.html`)
- [ ] `IAgentCatalogReader`, `IAgentCatalogWriter`, `IToolCatalogReader`, `IToolCatalogWriter`
- [ ] Publish rules and maker-checker per §21
- [ ] `agents.view`, `agents.manage`, `agents.publish`, and `tools.manage` seeded and enforced

## Definition of done
- [ ] A published version cannot be changed, and editing creates a new draft
- [ ] An author cannot publish their own version when a tool writes or needs a credential scope
- [ ] A tool's `ConnectorType` must exist in the connector registry
- [ ] Permission tests on every route, and cross-tenant probes return the same 404 as a missing record
- [ ] No tool definition stores or returns a credential value
- [ ] Full backend test suite passes

## Do not
- Do not mutate a `Published` version
- Do not store a secret on a tool; it holds only a credential target type and scope name
- Do not change Runner or Harness code here
