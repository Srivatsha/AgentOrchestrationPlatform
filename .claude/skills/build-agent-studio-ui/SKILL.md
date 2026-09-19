---
name: build-agent-studio-ui
description: Tier 3 — the visual graph builder for authoring, validating, and dry-running a workflow before it's submitted for promotion.
---

# Build: Agent Studio

## Tier & dependencies
- Tier: 3 (parallel with `build-console-ui`)
- Depends on: `build-web-api-gateway`'s published OpenAPI contract (a stub/mock server is enough to start); `build-agent-toolkit`'s simulation-mode fakes (for dry-run) once available
- Blocks: nothing

## Source of truth
- `planning/component-technical-specification.md` §2 — `INodeTypeDefinition`, `IGraphValidator`, full contracts
- `planning/platform-flow-atlas.html` §02 — the sample workflow (a real cycle plus a human-approval node) is the minimum shape the canvas must be able to author and validate correctly

## Scope
Produces a graph document; never executes one. Every loop-forming edge is required to carry an exit condition or iteration cap at authoring time — this is the platform's primary defense against an unbounded cyclic graph, and it belongs here, not deferred to runtime.

## Deliverables
- [ ] `INodeTypeDefinition` registry, seeded from `connectors.ConnectorRegistry`/`ConnectorCapabilities` (via the Web API) so the palette reflects what `build-agent-toolkit` actually implements
- [ ] `IGraphValidator` — structural checks per the spec's Steps: reachability from Start, at least one terminal node, every cycle has an exit condition, delegated node-level checks
- [ ] Simulation/dry-run mode executing against `build-agent-toolkit`'s fakes, never real connectors
- [ ] Publish flow calling `build-workflow-registry`'s save-draft API, disabled until validation returns zero blocking issues

## Definition of done
- [ ] Golden-file tests: a fixed set of sample graphs with known validation outcomes (valid, unreachable node, exit-less cycle), regression-tested on every validator change
- [ ] The sample workflow from `platform-flow-atlas.html` §02 can be authored, validated, and dry-run in this tool exactly as diagrammed
- [ ] Undo/redo operates on the graph document model, not DOM state
- [ ] New node types are added via the registry, never a switch statement in the canvas engine

## Do not
- Do not let this tool call `build-agent-toolkit`'s real connectors during simulation — real credentials and real target systems are never touched from a dry-run
- Do not defer loop-exit-condition validation to runtime — it's a publish-time gate here
