---
name: build-membership-hardening
description: Tier 9 — follow-ups from project membership: a last-owner guard, no parameter ceiling on membership-filtered lists, approval notifications only to members, and the smaller gaps the security review listed.
---

# Build: Membership Hardening

## Tier & dependencies
- Security depth: **threat note** (small authorization fixes).
- Tier: 9
- Depends on: `build-admin-users` (merged `55284b5`)
- Security-relevant: `security-agent` mandatory.

## Source of truth: owner decision, 2026-11-13
Fix the gaps the `build-admin-users` review left open.

## Deliverables
- [ ] **Last-owner guard:** removing or demoting the last Project Owner member of a project is refused with 409 and a clear code; an Admin can still assign a new owner first.
- [ ] **No parameter ceiling:** membership-filtered lists must not bind one SQL parameter per accessible project. Today a user in about 2,000 or more projects gets a 500. Use a join or a table-valued parameter, and add a test with more than 2,100 projects.
- [ ] **Approval notifications only to members:** an approval assigned to a role notifies only approvers who are members of the run's project or tenant Admins.
- [ ] **Chat sessions** derive their project from the workflow, not from the request.
- [ ] **Member list API** returns display names, so the Console never shows "Unknown user" for a real member.
- [ ] **One Admin check** in Approvals (`personas.manage`), replacing the configured role-name rule.
- [ ] **Name collisions:** workflow and project names are unique per tenant, so creating one can reveal that a hidden project uses a name. Make the error say only "not available", and decide with the owner whether names should become unique per project.

## Definition of done
- Tests for each item against the real database; full Gateway, Registry, Approvals, Projects and Console suites pass; security sign-off.

## Isolation
- Branch `feat/membership-hardening` from `master`, worktree `C:\wt\memb`, database `AgentPlatformMemb`, ports 91xx. Follow `CLAUDE.md`.
