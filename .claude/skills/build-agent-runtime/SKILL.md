---
name: build-agent-runtime
description: Tier 2 — session bootstrap on a target system (mainframe, thick client, server), credential checkout, session recording.
---

# Build: Agent Runtime

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks) — code against `build-credential-broker`'s interface, which is already fixed in the spec; do not wait for its full implementation to start
- Depends on: interface from `build-credential-broker` (`ICredentialBrokerClient`)
- Blocks: `build-agent-toolkit`'s connectors (they read the session this produces), `build-agent-runner-executor`

## Source of truth
- `planning/component-technical-specification.md` §6 — `ISessionProvider`, `ISessionHandle`, full contracts
- `planning/data-model-specification.md` §4.5, §8.5 — `security.SessionRecordingIndex`, the pointer table this writes to

## Scope
Bootstraps and tears down a session; does not interpret the workflow graph and does not perform the actual work inside the session (that's the Toolkit connector using the handle this produces).

## Deliverables
- [ ] `ISessionProvider.OpenAsync` — checks out a credential from the Broker scoped to this specific `RunId` and target type, establishes the protocol-specific connection, starts session recording if the target's policy requires it
- [ ] `ISessionProvider.CloseAsync` — closes the connection and revokes the credential lease, in that order, always run via `try/finally` or equivalent even when the caller's execution faults
- [ ] A per-target-system session-capacity governor (a semaphore, not an assumption of infinite scale) — this was flagged in the blueprint's scalability notes as the platform's real bottleneck, not compute
- [ ] At least one real `ISessionProvider` implementation (match whatever `build-agent-toolkit` implements first)

## Definition of done
- [ ] `SessionCapacityExceededException` causes the caller to queue and retry, never fail the run outright
- [ ] Fault-injection test: `OpenAsync` succeeds but the process crashes before `CloseAsync` — confirm the credential is still revoked via the Broker's own TTL expiry as a backstop, not this component's cleanup logic
- [ ] Session recording starts before any command is issued on the target, never after
- [ ] A session can never outlive its credential lease — verify this is enforced, not just documented

## Do not
- Do not call the Vault/CyberArk SDK directly — go through `ICredentialBrokerClient`
- Do not let a connector (Toolkit) open its own out-of-band connection alongside the one this component establishes — one session per run per target, full stop
