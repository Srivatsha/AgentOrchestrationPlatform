# Swyft Console

The authenticated React + TypeScript console for viewing workflow runs and resolving
Human-in-the-Loop approval tasks (`build-console-ui`, per
`.claude/skills/build-console-ui/SKILL.md`). Renders state; owns no business logic -- every
write action is re-validated server-side by `AgentPlatform.WebApiGateway.Api`.

## Prerequisites

- The real gateway running locally: from the repo root,
  `dotnet run --project src/WebApiGateway/AgentPlatform.WebApiGateway.Api --urls http://localhost:5000`
  with `ASPNETCORE_ENVIRONMENT=Development` set (enables the dev token issuer and Swagger).
- Node 20+.

## Running

```bash
npm install
npm run dev
```

Opens on `http://localhost:5174`. The dev server proxies `/api/*` to the gateway (see
`vite.config.ts`'s own header for why -- the gateway has no CORS policy and this chunk is not
authorized to add one).

Copy `.env.example` to `.env.local` to point at a gateway on a non-default port, or to turn the
mock layer on/off (`VITE_USE_MOCKS`, off by default -- see `src/shared/api/mocks/handlers.ts`'s own
header for exactly which two routes it covers and why).

Sign in at `/login` with the gateway's dev token issuer (any `Operator`/`Viewer`/`Approver`/
`Admin` role) -- this is a deliberate, clearly-labelled stand-in for a real IdP, not a production
flow (see `DevTokenIssuer.cs`'s own file header on the gateway side).

## Testing

```bash
npm test          # component tests (Vitest + Testing Library), mocks the client interfaces
npm run test:e2e  # Playwright: the double-resolve race across two browser tabs
```

## What's real vs. mocked

- **Real**: sign-in (`POST /api/v1/dev-auth/token`), run detail (`GET /api/v1/runs/{runId}`),
  and approval resolution (`POST /api/v1/approvals/{taskId}/resolve` -- today this genuinely
  503s; the gateway's real `IApprovalTaskService` backing isn't wired up yet).
- **Mock-backed** (via MSW, intercepted at the network boundary, never silently swapped in on a
  real call's failure): the paged run list (`GET /api/v1/runs`) and the pending-approvals list
  (`GET /api/v1/approvals`) -- neither endpoint exists on the real gateway yet. See
  `src/shared/api/mocks/handlers.ts`'s own header and `.claude/build-status.md`'s Escalation log for the
  full account of this gap.
