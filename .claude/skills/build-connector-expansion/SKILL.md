---
name: build-connector-expansion
description: Tier 12, needs an owner decision — adds connectors beyond HTTP, one target type per chunk.
---

# Build: Connector Expansion

## Tier & dependencies
- Tier: 12 — not schedulable until the owner names target systems
- Depends on: `build-agent-toolkit`, `build-agent-runtime`, `build-credential-broker`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§6, 10, and 11

## Scope
HTTP is the only real connector, while the atlas sample assumes a mainframe. Each target (database, web, thick client, mainframe) becomes its own chunk with real access to test against. Split this brief once targets are chosen.

## Deliverables
- [ ] Owner chooses the first target and provides a test environment
- [ ] Split into one chunk per target

## Definition of done
- [ ] Each connector runs against a real test target, with credentials issued by the Broker

## Do not
- Do not claim support for a target that was only tested against a fake
