---
name: build-mcp-connector
description: Tier 10 — the MCP client engine from ADR 0001: register an MCP server as a tenant connector, sync its tools as draft operation versions for review (never auto-published), and call them through the outbound allow-list with credentials from the Credential Broker.
---

# Build: MCP Connector Engine

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (remote tool servers, tool description injection, outbound calls).
- Depends on: `build-connector-framework`
- Can run in parallel with the two data engine chunks if no files are shared.
- Run by the **Backend Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Architect**, **Security Engineer**, **QA Engineer**.

## Source of truth
`docs/architecture/decisions/0001-connector-framework.md` (accepted), section 6 first.

## Deliverables
- **Plugs into the connection wizard** (`build-connection-wizard`, owner 2026-11-18): register this engine's Details form schema, Test behaviour and Discover provider; no separate connection screens.
1. **Engine `Mcp`:**
   - an MCP client, using the official .NET SDK if stable, pinned;
   - supports the streamable HTTP transport, plus SSE if the SDK supports it;
   - remote servers only (no local process launch);
   - registered at Runner start.
2. **Server registration:** a tenant connector definition pointing at an MCP server URL with auth through the Credential Broker (bearer or OAuth client). The host must pass the outbound allow-list.
3. **Tool sync:** list the server's tools (name, description, input schema) and create a **draft** definition version with one operation each. Changes on the server produce a new draft for review, never an automatic publish. Tool descriptions are shown to reviewers and treated as untrusted text (prompt-injection risk is in the threat model).
4. **Calls:** tools built on MCP operations go through the engine with the result size limits and the artifact store for large results. Calls are audited.
5. Agent Hub: register a server, run sync, and review the diff of tools between versions. Help page.

## Definition of done
- Tests against an in-process MCP test server: sync to draft, re-sync diff, call, schema validation, auth, allow-list refusal, oversized results, server errors and timeouts, tenant isolation.
- Threat model controls tested; Security Architect sign-off; full suites pass.

## Do not
- Do not auto-publish synced tools.
- Do not launch local MCP server processes.
- Do not pass a tool's description into the system role.

## Isolation
- Branch `feat/mcp-connector`, worktree `C:\wt\mcp`, database `AgentPlatformMcp`, ports 80xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
