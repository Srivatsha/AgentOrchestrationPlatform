---
name: build-knowledge-store
description: Tier 12, needs an owner decision — knowledge sources for agents and an object store for run artifacts.
---

# Build: Knowledge Store

## Tier & dependencies
- Tier: 12 — not schedulable until the owner chooses a store and first knowledge source
- Depends on: `build-agent-invoke`
- Blocks: nothing currently planned

## Source of truth
- `planning/orchestration-platform-blueprint.html`, Data & knowledge
- `planning/data-model-specification.md` §4.6

## Scope
`knowledge.KnowledgeBundles` and `knowledge.RunArtifacts` exist only as tables. Choose an object store and a retrieval approach, including data residency, then split into artifacts and retrieval chunks.

## Deliverables
- [ ] Owner chooses the object store, retrieval approach, and first knowledge source
- [ ] Split into separate artifact and retrieval chunks

## Definition of done
- [ ] Each resulting chunk has its own real-implementation tests

## Do not
- Do not send data to an external service before data residency is decided
