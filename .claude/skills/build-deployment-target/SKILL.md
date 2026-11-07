---
name: build-deployment-target
description: Tier 12, needs an owner decision — where the platform runs, replacing the Azure SQL assumption and proving the network policy on a real cluster.
---

# Build: Deployment Target

## Tier & dependencies
- Tier: 12 — not schedulable until the owner chooses a hosting platform
- Depends on: `build-devops-infrastructure`
- Blocks: nothing currently planned

## Source of truth
- `docs/network-isolation-design.md`
- `infra/terraform`, which provisions Azure SQL today

## Scope
The owner has no Azure today, so the Terraform can't deploy as written. Manifests exist only for the Gateway, Runner, and Credential Broker, and the isolation test has never run on a real cluster.

## Deliverables
- [ ] Owner chooses hosting and a database platform
- [ ] Terraform updated for that choice
- [ ] Manifests for every service
- [ ] Run `infra/network-policy-test/test-credential-broker-isolation.sh` against a real cluster

## Definition of done
- [ ] A clean environment deploys from the repo, and all three isolation assertions pass

## Do not
- Do not store real secrets in Terraform state or the repo
