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

**Deprioritized by direct user instruction (2026-09-19):** CI/CD pipelines and Terraform/Bicep IaC are *not* a priority right now — there's no real CI runner or cloud target reachable from the current dev environment to build or verify either against, so investing heavily in them produces untested paperwork. Treat the two Deliverables/Definition-of-Done items marked below as minimal/placeholder-acceptable until a real CI platform and cloud target exist. Put the real effort into the local dev stack and the network-isolation *design* (still worth getting right on paper even though it can't be connectivity-tested here yet).

## Deliverables
- [ ] *(minimal/deferred)* CI pipeline (build, unit test, container image, push) for each of the 14 components' deployables — a short documented outline of what it needs to contain is acceptable in place of a fully built-out workflow file
- [ ] *(minimal/deferred)* CD pipeline per environment (Dev/Staging/Prod) to OCP namespaces, with a Prod approval gate — same treatment
- [ ] *(minimal/deferred)* IaC (Bicep or Terraform — pick one, standardize) for OCP namespaces, SQL Server, Vault, and the network policy isolating the Credential Broker's segment from the Web API's public ingress — design and document the network-isolation approach for real even though it can't be applied/tested here
- [ ] Local dev stack (docker-compose or equivalent): SQL Server, a Vault dev server, and a seed-script hook running `build-data-model-migrations`'s dev fixture — this one is NOT deprioritized, it's the one piece other chunks actually depend on today

## Definition of done
- [ ] A new engineer can clone the repo and have the walking-skeleton's dependencies running locally in a documented, small number of steps
- [ ] The Credential Broker network isolation *design* is documented and correct; the actual connectivity test is explicitly deferred to an environment with real infrastructure, not faked here — say so plainly rather than marking it verified
- [ ] A failing test stops deployment; it doesn't just get reported *(document this behavior in the CI outline; a real enforcement test isn't possible without a real CI runner)*
- [ ] Pipeline-owned secrets (registry credentials, cloud auth) live in the CI platform's own secret store, never in a committed file *(a documented requirement for whenever a real pipeline exists, not something to verify against a pipeline that doesn't run yet)*

## Do not
- Do not implement any component's application/business logic to "make the pipeline pass" — a failing CI run is feedback for that component's owning chunk
- Do not provision for a tooling decision that's still open (message bus, identity provider, object store) — provision for the stated current default (no message bus; direct DTF client dispatch) and leave the others as explicit open items in your completion report
