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

## Scope note: CI/CD and IaC depth reduced by direct user instruction mid-build

Partway through this chunk's build, the user explicitly redirected effort away
from fully fleshing out CI/CD and Terraform/IaC (given this environment has no
reachable GitHub remote, no real OCP cluster, and no cloud subscription to
apply against — polishing untestable pipeline/IaC code further was judged not
worth the effort here) and toward the local dev stack and the network-isolation
policy's design, which are both genuinely valuable and at least partially
verifiable without real infrastructure. This is a deliberate scope reduction,
not a corner cut hidden after the fact — recorded here so the next chunk/
reader isn't confused about why CI/CD is thinner than the Deliverables above
originally implied:

- **CI** (`.github/workflows/ci.yml`) was built out for real: solution-wide
  build/test, a Dockerfile-discovery job, and a containerize job — this part
  stayed at full depth because its `dotnet build`/`dotnet test` steps are
  genuinely runnable and were run locally to confirm they match the workflow.
- **CD** (`.github/workflows/cd.yml`) was intentionally trimmed to a
  documented placeholder (`workflow_dispatch`, one job, explicit "NOT WIRED"
  step naming exactly what a finished version needs) rather than the originally
  planned full Dev/Staging/Prod multi-job pipeline with per-environment
  approval gates — there is no GitHub remote for this repo to run it against
  regardless of how complete the YAML is.
- **IaC** (`infra/terraform/`) was written to real depth (namespaces, SQL
  Server, Vault, and — the one piece held to full rigor regardless of the
  redirection — the Credential Broker network-isolation `NetworkPolicy`
  resources) and `terraform init -backend=false` was actually run and
  succeeded, but a full `terraform validate`/`plan` could not complete in this
  environment (see the completion report for the specific local plugin-
  handshake TLS failure) and no `apply` was attempted against real
  infrastructure — no OCP/Azure target is reachable from here.
- **Network isolation design** (`docs/network-isolation-design.md`) is the one
  area the redirection explicitly said still deserved full attention even
  though it can't be tested here — the design was reasoned through in detail
  (segment model, why the AND-semantics of the NetworkPolicy `from` rules hold,
  concrete allow/deny scenarios) and a real, runnable-once-infra-exists
  connectivity test script was written, not just described.
- **Local dev stack** (`docker-compose.yml`, `scripts/dev-up.ps1`/`.sh`,
  `docs/local-development.md`) is fully real and was run end to end as far as
  this environment allows — see that doc's own "What's actually verified"
  section for the exact boundary (everything short of the Docker daemon
  actually being up).
