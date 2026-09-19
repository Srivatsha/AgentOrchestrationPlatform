---
name: build-devops-infrastructure
description: Tier 1 — CI/CD pipelines, infrastructure as code, containerization, and the local dev environment every other chunk builds and tests against.
---

# Build: DevOps & Infrastructure

## Tier & dependencies
- Tier: 1 (parallel with `build-data-model-migrations`, `build-multitenancy-library`, `build-observability-library`)
- Depends on: Tier 0 sign-off
- Blocks: nothing functionally, but every Tier 2+ chunk needs this to actually build, test, and deploy — treat it as practically foundational even though nothing has a hard code dependency on it

## Source of truth
- `planning/orchestration-platform-blueprint.html` — "Lifecycle & governance" card (CI/CD, environment-level deployment, sandbox) and the Credential Broker placement decision (network isolation requirement)
- Chat record: the "what's missing for actual development" answer's "Engineering scaffolding" section — repo structure, IaC, local dev environment, CI/CD platform choice are all open decisions this chunk must make explicit

## Scope
Provisioning and automation, never business logic. Two pipeline types: platform code (build/test/containerize/deploy per component) and workflow content (the publish/validate/promote path — this chunk builds the pipeline plumbing that `build-workflow-registry` triggers, not the promotion approval logic itself, which belongs to that chunk).

## Deliverables
- [ ] CI pipeline (build, unit test, container image, push) for each of the 14 components' deployables
- [ ] CD pipeline per environment (Dev/Staging/Prod) to OCP namespaces, with a Prod approval gate
- [ ] IaC (Bicep or Terraform — pick one, standardize) for OCP namespaces, SQL Server, Vault, and the network policy isolating the Credential Broker's segment from the Web API's public ingress
- [ ] Local dev stack (docker-compose or equivalent): SQL Server, a Vault dev server, and a seed-script hook running `build-data-model-migrations`'s dev fixture

## Definition of done
- [ ] A new engineer can clone the repo and have the walking-skeleton's dependencies running locally in a documented, small number of steps
- [ ] The Credential Broker network isolation is verified with an actual connectivity test that fails from the wrong network segment — not just described in a YAML comment
- [ ] A failing test stops deployment; it doesn't just get reported
- [ ] Pipeline-owned secrets (registry credentials, cloud auth) live in the CI platform's own secret store, never in a committed file

## Do not
- Do not implement any component's application/business logic to "make the pipeline pass" — a failing CI run is feedback for that component's owning chunk
- Do not provision for a tooling decision that's still open (message bus, identity provider, object store) — provision for the stated current default (no message bus; direct DTF client dispatch) and leave the others as explicit open items in your completion report
