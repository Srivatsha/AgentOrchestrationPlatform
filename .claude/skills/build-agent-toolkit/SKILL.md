---
name: build-agent-toolkit
description: Tier 2 — the connector abstraction over web, thick-client, mainframe, database, and API targets.
---

# Build: Agent Toolkit (Connectors)

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks)
- Depends on: `build-multitenancy-library`
- Blocks: `build-agent-harness`, `build-agent-runner-executor` (both invoke connectors through this)

## Source of truth
- `planning/component-technical-specification.md` §10 — `IToolConnector`, `ISupportsScreenshot`, full contracts
- `planning/data-model-specification.md` §4.6/§4.7, §8.6/§8.7 — `knowledge.RunArtifacts` (pointer output) and `connectors.ConnectorRegistry`/`ConnectorCapabilities` (catalog)

## Scope
Start with one connector type end to end (an HTTP/API connector is the cheapest to validate the lifecycle contract with) before adding the higher-effort ones (Playwright/CDP, thick-client, mainframe). Each connector is its own class; this chunk also owns the shared lifecycle contract and the capability-registration mechanism they all plug into.

## Deliverables
- [ ] `IToolConnector` base lifecycle (`ConnectAsync`/`InvokeAsync`/`DisconnectAsync`) plus at least one real implementation
- [ ] Output trimming/summarization inside the connector, before results reach the Harness's context — do not defer this to the Harness
- [ ] `connectors.ConnectorRegistry` / `ConnectorCapabilities` rows registered for each implemented connector, matching what Studio's node palette will read
- [ ] A simulation-mode fake for every real connector, for Studio's dry-run feature and for other chunks' tests

## Definition of done
- [ ] Every connector reads its session from `ISessionHandle` (provided by `build-agent-runtime`) rather than opening a parallel out-of-band connection with its own credentials
- [ ] Error classification (Transient / TargetRejected / Timeout) is correct and tested — this is what the orchestrator's retry policy depends on
- [ ] Contract test suite exists that any new connector must pass before being registered (lifecycle compliance, error classification)
- [ ] No connector logs raw captured screen content or API payloads at a production-enabled verbosity level

## Do not
- Do not have a connector manage its own credentials — it receives a session from Runtime; if a connector needs a new kind of credential, that's a change to `build-credential-broker`'s scope declarations, not a workaround here
- Do not build all four target types before the first one has a passing contract-test suite — validate the lifecycle contract once, cheaply, before repeating it three more times
