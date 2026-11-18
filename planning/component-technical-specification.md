# Agentic Orchestration Platform — Component Technical Specification

**Status:** Draft v1.0
**Companions:** `orchestration-platform-blueprint.html` (gap analysis), `platform-flow-atlas.html` (diagrams)
**Scope:** Interface-level design, SOLID rationale, and a build/security/test checklist for every component identified in the blueprint.

---

## How to use this document

Each component section follows the same template:

1. **Responsibility** — one paragraph, one job. If a second paragraph is needed to describe what it does, the component is probably two components.
2. **SOLID application** — how this specific component satisfies each of the five principles. Not generic advice — tied to an actual interface below.
3. **Core contracts** — the interfaces/classes a developer implements against, in C#, with full XML documentation.
4. **Checklist** — Design & Build, Security (where applicable), and Testing, as literal checkboxes.

### Documentation convention (applies to every file in the solution, no exceptions)

This is a hard requirement checked at Architect post-completion review for every chunk, not a style preference: **every file gets a header comment, and every function/method — public, private, trivial, or not — gets a doc comment.** A one-line accessor still gets one line explaining what it exposes; a method with real logic gets the full form below. "I didn't comment it because it seemed obvious" is not an exception the Architect accepts.

**Every file** opens with a short header comment (above the namespace/imports) stating: what this file contains, and — where it isn't self-evident from the component spec — why it exists as its own file rather than being folded into a neighbor.

**Every C# method** gets an XML doc comment. A trivial one-liner still gets a `<summary>`. Anything with real logic gets the full form, including a numbered **Steps** list in `<remarks>` describing the algorithm at the level a new team member needs to modify it safely — not a restatement of the method name:

```csharp
// File header: what this file is, and why it's its own file if that's not obvious.

/// <summary>
/// One sentence: what this method guarantees to its caller.
/// </summary>
/// <param name="paramName">What the caller must provide and any constraints on it.</param>
/// <returns>What the caller receives and what it means.</returns>
/// <exception cref="SomeException">When this is thrown and why.</exception>
/// <remarks>
/// Steps:
/// 1. ...
/// 2. ...
/// 3. ...
/// </remarks>
```

**Non-C# files** follow the same two rules with the language's native convention instead of XML doc comments — JSDoc (`/** ... */`) for TypeScript/JavaScript functions, a header block plus inline comments explaining each non-obvious clause for SQL migrations, and so on. The form changes per language; the requirement (file header, every function documented, real logic gets a Steps-style walkthrough) does not.

The samples throughout this document are written to that standard; apply the same standard to every method that isn't shown in full here, in every chunk, in every language the platform touches.

### Project structure convention: Clean Architecture, enforced by the project reference graph

Every backend component with real logic — Workflow Registry, Approvals/HITL, Credential Broker, Agent Runtime, Agent Runner/Executor, Agent Harness, LLM Gateway, Agent Toolkit, Multi-Tenancy Library, Observability Library, the .NET Web API, Projects Service, Work Queues Service, Assets Service, and Identity & Access Service — is four projects, not one. The enforcement mechanism is the project reference graph itself, not a code-review convention: Domain physically cannot see Infrastructure because no `ProjectReference` wires it that way.

```
<Component>.Domain/            no ProjectReference to anything; no package reference beyond
                                 what's unavoidable (never EF Core, never an HTTP client,
                                 never a provider SDK)
  Entities/                     rich domain types (e.g. a WorkflowVersion with real behavior,
                                 not just a column-shaped record)
  ValueObjects/                 immutable, equality-by-value types (e.g. CredentialScope)
  Enums/
  Events/                       domain events, where a component raises any
  Exceptions/                   domain-specific exceptions (e.g. WorkflowNotPromotedException)

<Component>.Application/       ProjectReference: Domain only
  Interfaces/                   the ports — exactly the interfaces already specified per
                                 component earlier in this document (IWorkflowDefinitionStore,
                                 ICredentialBroker, ILlmGateway, ...)
  Models/                       application-level models that are neither a Domain entity
                                 nor a wire DTO (e.g. a computed view an interface returns)
  Dtos/                         use-case input/output shapes, independent of the Api layer's
                                 wire format
  Services/                     use-case orchestration — depends on Domain + its own
                                 Interfaces/ only, never a concrete Infrastructure type
  Validation/                   validators, where used
  Mapping/                      Domain <-> Application.Dtos mapping profiles

<Component>.Infrastructure/    ProjectReference: Application (implements its Interfaces/)
  Persistence/                  DbContext, EF Core configurations/migrations, repository
                                 implementations
  ExternalServices/             the one place a concrete SDK is referenced — Vault/CyberArk
                                 client, an LLM provider SDK, the DTF SQL package, an HTTP
                                 client wrapper
                                 (mirror Application/Interfaces/'s names here so it's obvious
                                 which class implements which port)

<Component>.Api/  (or .Worker/ for a hosted-service component like the Runner)
                                ProjectReference: Application (calls interfaces) +
                                 Infrastructure (composition root only)
  Controllers/  (or Endpoints/ for a minimal API)
  Contracts/                    wire-level request/response DTOs, mapped to/from
                                 Application/Dtos/ at the boundary — a Domain entity is
                                 never serialized directly over the wire
  Middleware/
  Program.cs                    the composition root — the only file in the whole component
                                 allowed to reference Application and Infrastructure together,
                                 wiring concrete Infrastructure types against Application
                                 interfaces in DI
```

Two components with more than one delivery mechanism (the Agent Runner/Executor's skeleton has both a Worker host and a thin Web API surface sharing the same task hub) share one `Domain`/`Application`/`Infrastructure` core and get two thin outer projects (`.Runner` and `.Api`) rather than duplicating the core — multiple "frameworks & drivers" shells around one center is the Clean Architecture pattern for exactly this case, not an exception to it.

This is checked mechanically at Architect post-completion review: `Domain.csproj` has zero `ProjectReference` elements and no forbidden `PackageReference`; `Application.csproj` references only `Domain`; `Infrastructure.csproj` references `Application`; `Api`/`Worker` reference both, and `Program.cs` is the only file outside `Infrastructure` itself importing an Infrastructure namespace. A component that violates this graph is `Needs Revision` regardless of whether its functional tests pass.

**Clarified 2026-10-02** (`build-projects-service` post-completion, escalation E3): "`Application.csproj` references only `Domain`" means *its own* `Domain`, and was found under-specified the moment a second component needed an ambient cross-cutting port — three of four Tier 4 chunks independently added a reference from their own `Application` project to `AgentPlatform.MultiTenancy.Application`, for `ITenantContextAccessor`. This is **permitted**, and the rule is now explicit: **an `Application` project may additionally reference another component's `Application` project only when what it's reaching for is a pure abstraction — an interface and its plain data types, nothing that drags a concrete `Infrastructure` dependency along transitively.** `AgentPlatform.MultiTenancy.Application` qualifies today in spirit but not yet in fact — Luke Cage's review found its `ITenantResolutionStrategy` interface types over `HttpContext`, which pulls a `FrameworkReference` to `Microsoft.AspNetCore.App` along for the ride into every Application project that references it. That's a pre-existing gap in `build-multitenancy-library`, not something any Tier 4 chunk introduced or needs to fix — but it means a future `AddDomain`-style check for "Domain/Application never carries a web-framework reference" needs to look *transitively*, not just at a project's own direct `PackageReference`/`FrameworkReference` list. A genuinely reference-free shared kernel for the handful of cross-cutting ambient ports every component keeps reinventing (`ITenantContextAccessor`, and now each Tier 4 chunk's own `ICallerContextAccessor`/`IPermissionChecker` mirror) is worth doing eventually, but is explicitly **not** required before any current chunk can be `Approved` — it would touch every component that already references `MultiTenancy.Application`, which is a platform-wide refactor, not a Tier 4 cleanup item.

### Logging convention: NLog, never the bare console provider

Code depends on `Microsoft.Extensions.Logging.ILogger<T>` — that abstraction doesn't change, and DIP still applies: nothing calls a concrete logging type directly. What changes is the provider wired up behind it. **`Console.WriteLine`/`Console.Write` and ASP.NET Core's/Generic Host's default console logging provider are both forbidden anywhere in the solution.** The platform's logging provider is **NLog** (`NLog.Extensions.Logging` for Web API/Worker hosts), configured with multiple targets, not just a console line:

- A **Console** target (NLog's own, not `builder.Logging.AddConsole()`) for local development.
- A **File** target (rolling by size or day) for anything running outside an interactive terminal — every Worker/Api host needs this, since a Runner process that only logged to a console nobody's watching is exactly the failure mode that makes a crash-and-restart hard to diagnose after the fact.
- Room left, per target, for a centralized sink to be added later without touching call sites — a Splunk HTTP Event Collector target or equivalent, which is `build-observability-library`'s concern to wire in when that chunk lands (see that component's spec — NLog targets are where structured logs physically go; OpenTelemetry tracing/metrics is a separate, complementary concern for correlation and spans, not a replacement for this).

Wiring, at the composition root only (`Program.cs`, per the Project structure convention above — this is Infrastructure-touching configuration, so it belongs at the same boundary as every other concrete wiring decision):

```csharp
// Program.cs — composition root. NLog replaces the default provider entirely;
// application code still only ever sees ILogger<T>.
builder.Logging.ClearProviders();
builder.Host.UseNLog();
```

Every component's own `nlog.config` (or code-based `LoggingConfiguration`) lives in that component's `Api`/`Worker` project — it's host-specific configuration, not something `Domain`/`Application`/`Infrastructure` should know exists. This is checked at Architect post-completion review the same way the project structure graph is: grep for `Console.Write`/`Console.WriteLine` and for `AddConsole()` (the Microsoft.Extensions.Logging one, not NLog's) — either one found outside a test project is `Needs Revision`.

---

## Table of contents

1. [React + TypeScript Console](#1-react--typescript-console)
2. [Agent Studio](#2-agent-studio)
3. [.NET Web API (Control Plane Gateway)](#3-net-web-api-control-plane-gateway)
4. [Workflow Registry &amp; Scheduler](#4-workflow-registry--scheduler)
5. [Approvals / HITL Service](#5-approvals--hitl-service)
6. [Agent Runtime](#6-agent-runtime)
7. [Agent Runner / Executor](#7-agent-runner--executor)
8. [Agent Harness](#8-agent-harness)
9. [LLM Gateway / Model Router](#9-llm-gateway--model-router)
10. [Agent Toolkit (Connectors)](#10-agent-toolkit-connectors)
11. [Credential Broker](#11-credential-broker)
12. [Multi-Tenancy Library](#12-multi-tenancy-library)
13. [Observability Library](#13-observability-library)
14. [Data Model (SQL Server)](#14-data-model-sql-server)
15. [Projects Service](#15-projects-service)
16. [Work Queues Service](#16-work-queues-service)
17. [Assets Service](#17-assets-service)
18. [Identity & Access Service (Personas / RBAC)](#18-identity--access-service-personas--rbac)
19. [Platform Dashboard (Metrics Aggregation)](#19-platform-dashboard-metrics-aggregation)
20. [Identity Provider Integration](#20-identity-provider-integration)
21. [Agent Catalog (Agents, Tools, Agent Hub)](#21-agent-catalog-agents-tools-agent-hub)
22. [Run Operations (Approvals, Cancel, Execution)](#22-run-operations-approvals-cancel-execution)
23. [Gap Closure Program](#23-gap-closure-program)

**Added 2026-10-02**, after Tier 3's Console shipped and was judged too narrow against the
orchestrator-console vision (run list/detail + approval inbox only — no projects, queues,
assets, personas, or a landing dashboard). §§15–19 are net-new scope, not a correction to
anything already `Approved`; nothing in §§1–14 changes as a result, and no already-`Approved`
chunk is reopened. §1 (Console) gets a short addendum at its end describing the new UI
modules these back, rather than a rewrite of its already-built, already-approved contracts.

**Added 2026-11-03**, from a product gap review. §20 closes the open identity-provider decision
named in §3, §21 makes Agents reusable objects, and §22 closes the core run loop in the Console.
All three are net-new scope and reopen no verdict, though they deliberately change shipped Gateway,
Registry, Approvals, Runner, Studio, and Console code through their own chunks. Build order is §22,
then §20, then §21.

---

## 1. React + TypeScript Console

### Responsibility
Authenticated web shell that lets a Project Owner or Developer see workflow runs, resolve approval tasks, and manage tenant/workspace settings. It renders state; it does not own business logic.

### SOLID application
- **SRP** — `useWorkflowRuns`, `useApprovalTasks`, `useAuth` are each one hook, one concern. A component never both fetches data and owns auth-token refresh logic.
- **OCP** — new run-status displays are added by extending a `StatusBadgeRegistry` keyed by status string, not by adding `if` branches to an existing `<StatusBadge>` component.
- **LSP** — every implementation of `IApiClient` (real HTTP client, MSW mock for tests) must be swappable behind the same hook without the hook's behavior changing.
- **ISP** — the API layer is split into `IWorkflowReadClient`, `IWorkflowPublishClient`, `IApprovalClient` rather than one `IPlatformClient` with forty methods; a component importing `IApprovalClient` doesn't pull in workflow-publish types.
- **DIP** — components depend on client interfaces injected via React context, never on `fetch`/`axios` directly.

### Core contracts

```typescript
/**
 * Narrow read-only contract for workflow run data. Consumed by dashboard
 * and history views. Deliberately excludes publish/promote operations
 * (see IWorkflowPublishClient) so a read-only view can never accidentally
 * import write capability.
 */
export interface IWorkflowRunReadClient {
  /**
   * Fetches a page of run summaries for the current tenant.
   *
   * Steps:
   * 1. Resolve the active tenant ID from TenantContext.
   * 2. Attach the tenant ID and pagination cursor to the request.
   * 3. Call GET /api/v1/runs, expecting a RunSummaryPage.
   * 4. Map API DTOs to the UI's RunSummary view model (dates parsed to
   *    Date objects, status mapped to the local RunStatus enum).
   * 5. Return the page; throw ApiError on non-2xx, letting the caller's
   *    error boundary handle presentation.
   */
  listRuns(cursor: string | null, pageSize: number): Promise<RunSummaryPage>;

  /** Fetches full detail — including the DTF history timeline — for one run. */
  getRunDetail(runId: string): Promise<RunDetail>;
}

/** Contract for resolving Human-in-the-Loop tasks raised by a paused run. */
export interface IApprovalClient {
  listPendingTasks(assignee: string): Promise<ApprovalTask[]>;

  /**
   * Resolves a pending approval, which raises the external event the
   * paused Durable Task Framework orchestration is waiting on.
   *
   * Steps:
   * 1. Validate a decision comment is present when decision === "rejected".
   * 2. POST /api/v1/approvals/{taskId}/resolve with an idempotency key
   *    derived from taskId plus a per-page-load scope, so a double-click
   *    in the same tab can't resolve twice. Amended 2026-11-07: the key
   *    is `resolve-{taskId}-{pageLoadScope}`, not the task ID alone. A
   *    task-only key would let a second tab or a second person replay the
   *    first answer instead of getting the 409. The key stops a repeat in
   *    one tab; the server's conditional update stays the authority, and
   *    a second session gets 409 "already handled".
   * 3. On 409 (already resolved), surface "already handled" rather than
   *    a generic error — this is an expected race, not a failure.
   */
  resolve(taskId: string, decision: "approved" | "rejected", comment?: string): Promise<void>;
}
```

### Checklist

**Design & build**
- [ ] Route guards enforce RBAC per route (viewer / author / approver / admin), not just hide-the-button
- [ ] `TenantContext` resolved once at session start and threaded via React context, never re-derived per component
- [ ] Node-type-specific rendering in Studio's canvas goes through a plugin registry, not a switch statement (ties to OCP above)
- [ ] Optimistic UI for approval resolution, reconciled against the 409-already-resolved race

**Security**
- [ ] Tokens stored in memory / HttpOnly cookie, never `localStorage`
- [ ] All write calls (publish, approve, promote) require a fresh RBAC check server-side — the UI check is UX only, never the authority

**Testing**
- [ ] Component tests mock `IApiClient` interfaces, never the network layer directly
- [ ] E2E test covers the approval race condition (two tabs resolving the same task)

### Addendum (2026-10-02): orchestrator-console modules

The original scope above (run list/detail, approval inbox) is `Approved` and unchanged — this
addendum describes **additional** modules a follow-on build chunk (`build-console-orchestrator-modules`,
see master-build-orchestrator) adds to the same app, consuming the four new services in §§15–18 and
the dashboard reads in §19. Same SOLID/client-interface discipline applies: each module gets its own
narrow client interface (`IProjectClient`, `IQueueClient`, `IAssetClient`, `IPersonaClient`,
`IDashboardClient`), injected the same way `IWorkflowRunReadClient`/`IApprovalClient` already are —
no new pattern, just more of the same one.

- **Dashboard (landing page)** — replaces the bare run list as the default route. Run/approval/queue
  summary cards plus an agent-activity panel, all backed by `IDashboardClient` (§19). Read-only; no
  new write path. Amended 2026-11-07: `IDashboardClient` has two methods, `getSummary(windowDays)`
  (one call for every card, as ratified in §19) and `getProjectMetrics(projectId)`. The session card is
  labelled "Recorded sessions", not "Agent sessions", until a real activity source exists (§19).
- **Projects** — list/create/edit/archive projects. Amended 2026-11-07 (owner decision, §23 defaults):
  the **Project-tab model** replaces the earlier "app-wide switcher that scopes every module". A
  project's own page, `/projects/:projectId?tab=workflows|assets|queues|runs`, shows that project's
  workflows, assets, queues and runs, each fetched with an explicit server-side project parameter.
  The standalone lists (`/runs`, `/queues`, `/assets`) are tenant-wide and offer an explicit
  "All projects" choice next to a project filter. "All projects" is always a valid, selectable
  value, never a hidden default that hides data. The selected project is held in the **URL** (the
  route parameter or a query parameter), never in `localStorage` or a second client store, so a link
  or a reload reproduces the same view. Archive asks for confirmation.
- **Queues** — list queues, inspect item status and retry state, manually add an item, and re-queue a
  `Failed` or `Abandoned` item (§16). Amended 2026-11-07: "retry history" means the item's current
  retry count plus its last error message, as stored on `queues.QueueItems`; there is no per-attempt
  history table for now. The queue-detail view's item table is the one new place in this app doing
  high-frequency polling (processing items move fast) — must use the same optimistic/reconciled
  pattern as approval resolution, not a naive full re-fetch on an interval.
- **Assets** — list/create/edit typed assets (Text/Integer/Bool/Json); Credential-type assets show
  only their name and scope, **never** a value or a reveal control — the Console has no code path
  that can see a secret, by construction, matching the Credential Broker's own boundary. Delete asks
  for confirmation (amended 2026-11-07).
- **Personas (RBAC)** — list personas (roles) and their granted permissions; assign/revoke a persona
  for a user. Every mutating action here re-checks `personas.manage` server-side per §18's own
  checklist — this is the one module where a client-side mistake has the highest blast radius, so the
  server-side-authority rule (already stated above for publish/approve/promote) applies hardest here.

**Checklist additions**
- [ ] Amended 2026-11-07: the selected project is held in the URL (route or query parameter), never
      in `localStorage` or a second ad hoc store, and every module that shows a project filter offers
      an explicit "All projects" choice
- [ ] No module queries across tenants or across projects implicitly — an "all projects" view is an
      explicit server-side query parameter, not a client-side merge of per-project calls
- [ ] Persona assignment UI never locally computes "can this user do X" for anything beyond hiding a
      button — every mutating call re-validates server-side and surfaces a 403 as a real error state
- [ ] Asset delete and project archive ask for confirmation before the call (amended 2026-11-07)

### Navigation and the Release console (amended 2026-11-07)

The left navigation is defined once, as `NAV_GROUPS` in `frontend/console/src/app/navConfig.tsx`;
no other file lists routes for the menu. The groups, in order:

| Group | Entries | Routes |
|---|---|---|
| Overview | Dashboard | `/dashboard` |
| Build | Workflow Studio (Agent Hub planned, §21) | `/workflow-studio` |
| Release | Environments | `/release/environments`, `/release/workflows/:workflowId?tab=` (live, versions, promotions or triggers) |
| Execution | Runs, Approvals, Queues | `/runs`, `/runs/:runId`, `/approvals`, `/queues` |
| Configure | Projects, Assets, Personas | `/projects`, `/projects/:projectId?tab=...`, `/assets`, `/personas` |

An entry may carry a `roles` list (Approvals shows only for Approver and Admin). That hides a link; it
is UX only, and the server still decides.

**Release console.** Workflow Studio keeps editing; per-environment live configuration, version history
and restore, promotion and rollback, and triggers live in Release > Environments. Studio's toolbar
keeps Undo, Redo, Connect, Layout, Test run, Promote…, Save version and a More menu. Test run starts the
promoted version and opens the run in Runs; Promote… opens the workflow's release page. Each moved panel
has exactly one copy (`src/features/release/components`). The Environments list reads one Registry endpoint (§4,
`release-overview`) through a read-only client kept apart from the write clients (ISP). Whether the
Promote action is offered is decided in one injectable seam from the current session (`useCanPromote`);
it hides a button only, and the server's maker-checker and separate-approver rules still refuse. "Newer
draft" on that list means the latest draft is not what is live there; it is not a pending promotion
request, because none is stored until `build-promotion-review`.

---

## 2. Agent Studio

### Responsibility
Visual authoring surface for building, validating, and dry-running a workflow graph before it is submitted for promotion. It produces a graph document; it does not execute one.

### SOLID application
- **SRP** — `GraphValidator` only checks structural correctness (dangling edges, missing exit conditions on loops); it does not know how to render or execute a node.
- **OCP** — new node types (e.g., a new connector type appearing in the Toolkit) are added by registering an `INodeTypeDefinition` (icon, form schema, validation rule), without modifying the canvas engine.
- **LSP** — any `INodeTypeDefinition` must supply a working property-editor form and validator; the canvas never special-cases a node type by name.
- **ISP** — `IGraphValidator` (structure) is separate from `IGraphSimulator` (dry-run against mocked tools) — a lint-only integration doesn't need to pull in simulation code.
- **DIP** — Studio depends on `IWorkflowPublishClient` (an abstraction) to submit a graph; it has no direct knowledge of the Registry's storage format.

### Core contracts

```typescript
/** Describes one node type available on the canvas palette. Implemented once per node type and registered at startup. */
export interface INodeTypeDefinition {
  readonly typeId: string;              // e.g. "toolkit.playwright.click"
  readonly category: "action" | "decision" | "human" | "control";

  /** JSON Schema used to render and validate the node's property editor. */
  getPropertySchema(): JsonSchema;

  /**
   * Validates one node instance beyond generic schema validation —
   * e.g. a loop-control node must reference a valid exit condition.
   *
   * Steps:
   * 1. Validate the node's properties against getPropertySchema().
   * 2. Run type-specific structural rules (e.g. "a loop node must have
   *    at least one outgoing edge tagged as an exit edge").
   * 3. Return a list of ValidationIssue, empty if the node is valid —
   *    never throw; validation issues are data, not exceptions.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[];
}

/** Structural validator for the graph as a whole, run before publish. */
export interface IGraphValidator {
  /**
   * Steps:
   * 1. Confirm exactly one Start node and at least one terminal node.
   * 2. Confirm every node is reachable from Start (no orphaned islands).
   * 3. For every cycle detected in the graph, confirm at least one edge
   *    in the cycle carries an exit condition or iteration cap —
   *    a cycle with no possible exit fails validation outright.
   * 4. Delegate node-level checks to each node's INodeTypeDefinition.
   * 5. Aggregate and return all ValidationIssues found.
   */
  validate(graph: WorkflowGraph): ValidationIssue[];
}
```

### Checklist

**Design & build**
- [ ] Publish button disabled until `IGraphValidator` returns zero blocking issues
- [ ] Every loop-forming edge requires an exit condition or max-iteration value at authoring time — not deferred to runtime
- [ ] Simulation mode executes against mocked `IToolConnector` implementations, never real connectors
- [ ] Undo/redo operates on the graph document, not on DOM state

**Testing**
- [ ] Golden-file tests: a fixed set of sample graphs with known validation outcomes (valid, unreachable node, exit-less cycle) regression-tested on every validator change

---

## 3. .NET Web API (Control Plane Gateway)

### Responsibility
Authenticated HTTP entry point for the Console and Studio. Enforces authn/authz and tenant scoping, then delegates to the Registry, Approvals, and dispatch services — it holds no workflow business logic itself.

### SOLID application
- **SRP** — controllers translate HTTP ↔ application calls only; `IWorkflowRunService` holds the actual orchestration-triggering logic, independently testable without ASP.NET Core in the loop.
- **OCP** — new authorization rules are added as named `AuthorizationPolicy` registrations, not by editing existing controller action filters.
- **LSP** — a test double for `IWorkflowRunService` must satisfy the same contract (including throwing `RunNotFoundException` on a bad ID) as the real implementation, so controller tests don't need the real database.
- **ISP** — `IWorkflowRunReader` and `IWorkflowRunDispatcher` are separate interfaces; a reporting endpoint depends only on the reader.
- **DIP** — controllers depend on interfaces resolved from DI; concrete EF Core repositories and the event-bus client are wired at the composition root only.

### Core contracts

```csharp
/// <summary>
/// Application-layer contract for triggering and reading workflow runs.
/// Consumed by RunsController; implemented by an infrastructure class
/// that talks to the Workflow Registry and the event bus.
/// </summary>
public interface IWorkflowRunService
{
    /// <summary>
    /// Validates and enqueues a new run of a published workflow version.
    /// </summary>
    /// <param name="request">Workflow ID, version, and input payload.</param>
    /// <param name="tenantId">Resolved from the caller's claims — never taken from the request body.</param>
    /// <returns>The new run's ID in <c>Queued</c> state.</returns>
    /// <exception cref="WorkflowNotPromotedException">
    /// Thrown if the requested version isn't promoted to the calling tenant's environment.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Load the workflow version's promotion record; reject if not
    ///    promoted to the environment this API instance serves.
    /// 2. Check the tenant's active-run quota via IMultiTenancyQuota;
    ///    reject with 429 if exceeded.
    /// 3. Persist a RunHistory row in state "Queued" with a new RunId.
    /// 4. Publish a RunRequested message to the event bus, keyed by
    ///    RunId, containing only the workflow version pointer and input
    ///    payload reference (not the full graph — Runners fetch that
    ///    from the Registry to avoid stale copies in the queue).
    /// 5. Return the RunId immediately; dispatch is fire-and-forget from
    ///    the caller's perspective — the Console polls run status separately.
    /// </remarks>
    Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId);

    /// <summary>Reads current status and metadata for a run, tenant-scoped.</summary>
    Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId);
}
```

### Checklist

**Design & build**
- [ ] Every write endpoint accepts an `Idempotency-Key` header and de-duplicates on it
- [ ] Tenant ID is always resolved server-side from claims, never accepted from the request body or query string
- [ ] API versioned from day one (`/api/v1/...`); breaking changes ship as `/api/v2/...`, not in place
- [ ] Health endpoint checks real dependencies (DB, event bus, Registry reachability), not just "process is up"

**Security**
- [ ] OIDC bearer-token authentication; short-lived access tokens, refresh handled by the Console
- [ ] Policy-based authorization per endpoint (`[Authorize(Policy = "CanPromoteWorkflow")]`), no role checks inlined in controller bodies
- [ ] Input validation (FluentValidation or equivalent) rejects malformed payloads before they reach application services

**Testing**
- [ ] Controller tests use a fake `IWorkflowRunService`; integration tests hit a real (test) database and event bus
- [ ] Contract tests verify the OpenAPI spec matches actual responses, so Console/Studio never drift from the documented contract

---

## 4. Workflow Registry & Scheduler

### Responsibility
System of record for workflow graph definitions: versioning, promotion across environments, and time/event-based triggers. Runners read from here; they never receive a full graph via the event bus.

### SOLID application
- **SRP** — `IWorkflowDefinitionStore` (persistence), `IPromotionService` (environment promotion + approval gate), and `ITriggerScheduler` (cron/webhook/file triggers) are three separate services sharing one deployable, not one god-class.
- **OCP** — new trigger kinds implement `ITrigger`; the scheduler loop iterates registered triggers polymorphically and never grows a new `case` per trigger type.
- **LSP** — every `ITrigger` must be safely callable by the scheduler even if misconfigured (it reports a fault via `TriggerResult`, it never throws into the scheduler loop).
- **ISP** — `IWorkflowVersionReader` (used by Runner/Studio) is separate from `IPromotionApprover` (used only by the approval UI) — a Runner fetching a graph never links against promotion-approval code.
- **DIP** — `ITriggerScheduler` depends on `IWorkflowRunTrigger` (an abstraction that ultimately calls the Web API or event bus) rather than constructing an HTTP client itself.

### Core contracts

```csharp
/// <summary>
/// Versioned storage for workflow graph documents. A version, once
/// promoted, is immutable — edits always create a new version.
/// </summary>
public interface IWorkflowDefinitionStore
{
    /// <summary>
    /// Saves a new draft version of a workflow graph.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Run IGraphValidator's server-side equivalent (never trust the
    ///    client-side validation alone) — reject on any blocking issue.
    /// 2. Compute a content hash of the graph document; if it matches
    ///    the current draft's hash, no-op and return the existing version.
    /// 3. Insert a new WorkflowVersions row with Status = Draft.
    /// 4. Return the new version identifier.
    /// </remarks>
    Task<WorkflowVersionId> SaveDraftAsync(WorkflowId workflowId, WorkflowGraphDocument graph, UserId author);

    /// <summary>Fetches the exact graph document a Runner should execute for a promoted version.</summary>
    Task<WorkflowGraphDocument> GetPromotedGraphAsync(WorkflowId workflowId, EnvironmentName environment);
}

/// <summary>Maker-checker promotion of a draft version into an environment.</summary>
public interface IPromotionService
{
    /// <remarks>
    /// Steps:
    /// 1. Confirm the requesting user is not the same user who authored
    ///    the draft (maker-checker — configurable per tenant policy).
    /// 2. Confirm the target environment's prior promoted version, if
    ///    any, is recorded, so a rollback target always exists.
    /// 3. Mark the version Status = Promoted for the given environment
    ///    and record an immutable PromotionHistory entry (who, when,
    ///    from-version, to-version).
    /// 4. Emit a WorkflowPromoted event so Runners can pre-warm caches.
    /// </remarks>
    Task PromoteAsync(WorkflowVersionId versionId, EnvironmentName environment, UserId approver);

    /// <summary>Reverts an environment to its immediately prior promoted version.</summary>
    Task RollbackAsync(WorkflowId workflowId, EnvironmentName environment, UserId approver);
}

/// <summary>
/// Tenant-wide, read-only view of what is live in each environment, for the Console's Release >
/// Environments list. Added 2026-11-07 (amended; `build-release-console`). Kept apart from the
/// per-workflow version reads (ISP): the list needs one paged cross-workflow read and nothing else,
/// and it never changes promotion state or rules.
/// </summary>
public interface IReleaseOverviewReader
{
    /// <remarks>
    /// Steps:
    /// 1. Read one page of the caller's tenant's workflows, ordered by name then id, optionally
    ///    narrowed to one project. Soft-deleted workflows are excluded. Page size defaults to 25
    ///    and is clamped to 1..100.
    /// 2. Read the environment codes from `ref.EnvironmentCodes` and return them in the response,
    ///    in promotion order (Dev, Staging, Prod, then any others alphabetically, because the table
    ///    has no sort column yet).
    /// 3. For each workflow return its latest draft (if the newest version is still a draft) and, per
    ///    environment, the live version, when it was promoted and by whom, plus a derived
    ///    `DraftAheadOfLive` flag (the latest draft is newer than what is live, or nothing is live).
    /// 4. Return an opaque `NextCursor`; a cursor this reader did not issue is a 400.
    /// Exposed as `GET /api/v1/workflows/release-overview?projectId=&amp;pageSize=&amp;cursor=`. Tenant
    /// scoping is the EF tenant filter, so another tenant's data is simply absent. No persona check
    /// yet (`build-permission-enforcement`), and no new table or migration.
    /// </remarks>
    Task<ReleaseOverviewPage> GetPageAsync(Guid? projectId, int? pageSize, string? cursor);
}

/// <summary>One pluggable trigger kind (cron, webhook, file-arrival, queue-message).</summary>
public interface ITrigger
{
    string TriggerType { get; }

    /// <summary>Polled or invoked by the scheduler; never throws — faults are reported in the result.</summary>
    Task<TriggerResult> EvaluateAsync(TriggerContext context);
}
```

### Checklist

**Design & build**
- [ ] Promoted versions are immutable rows — a "fix" is a new version, never an in-place update
- [ ] Rollback is a first-class operation, not "re-promote an old version by hand"
- [ ] Trigger evaluation is idempotent — a cron trigger firing twice due to a scheduler restart must not double-start a run
- [ ] Amended 2026-11-07: `DraftAheadOfLive` is derived, never stored, and the Release console does not
      present it as a pending promotion request. A persisted request arrives with `build-promotion-review`;
      no table or status is invented before then

**Security**
- [ ] Maker-checker enforced server-side, not just hidden in the UI
- [ ] Webhook triggers authenticate the caller (shared secret or mTLS) before evaluating

**Testing**
- [ ] Promotion and rollback covered by tests that assert immutability (attempting to mutate a promoted version fails)
- [ ] Each `ITrigger` implementation tested in isolation with a fake `TriggerContext`

---

## 5. Approvals / HITL Service

### Responsibility
Owns the lifecycle of human approval tasks raised by a paused workflow run: creation, notification, SLA tracking, and resolution — which in turn signals the waiting orchestration.

### SOLID application
- **SRP** — `IApprovalTaskStore`, `INotificationDispatcher`, and `ISlaMonitor` are separate; a change to how Teams notifications are formatted never touches task-storage code.
- **OCP** — new notification channels implement `INotificationChannel` and are added to the dispatcher's registered list; the dispatcher's send loop is unchanged.
- **LSP** — every `INotificationChannel` must complete or fault via the same `NotificationResult`, so the dispatcher can fan out to all channels uniformly.
- **ISP** — `IApprovalTaskResolver` (used by the resolve endpoint) is separate from `IApprovalTaskQuery` (used by dashboards) — the read path never depends on resolution logic.
- **DIP** — the service depends on `IWorkflowEventPublisher` to signal the paused orchestration, not on the Durable Task Framework client directly — swapping the execution engine later doesn't touch this service.

### Core contracts

```csharp
/// <summary>Raises, tracks, and resolves a human approval gate inside a running workflow.</summary>
public interface IApprovalTaskService
{
    /// <remarks>
    /// Steps:
    /// 1. Persist an ApprovalTasks row: RunId, NodeId, AssigneeRule,
    ///    CreatedAt, SlaDeadline (computed from the node's configured SLA).
    /// 2. Resolve concrete assignees from AssigneeRule (a user, a role,
    ///    or a group) via the identity provider.
    /// 3. Fan the task out through every configured INotificationChannel
    ///    for the resolved assignees; channel failures are logged but
    ///    never block task creation — the task exists even if the ping doesn't land.
    /// 4. Return the created task's ID for correlation.
    /// </remarks>
    Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request);

    /// <summary>
    /// Resolves a pending task, then signals the waiting orchestration.
    /// </summary>
    /// <exception cref="TaskAlreadyResolvedException">
    /// Thrown on a double-resolution race; callers should treat this as
    /// a benign "someone else already handled it," not a failure.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Atomically transition the task from Pending to Resolved
    ///    (a conditional update — "WHERE Status = Pending" — is the
    ///    concurrency guard; a second concurrent resolve affects zero
    ///    rows and throws TaskAlreadyResolvedException).
    /// 2. Record who resolved it, when, decision, and optional comment.
    /// 3. Publish the resolution via IWorkflowEventPublisher, keyed by
    ///    the task's RunId, so the paused orchestration resumes.
    /// 4. Cancel any pending SLA-escalation notifications for this task.
    /// </remarks>
    Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment);
}
```

### Checklist

**Design & build**
- [ ] Resolution is implemented as a conditional update, not read-then-write, to close the double-resolve race at the database level
- [ ] SLA breach triggers escalation (reassign or notify a manager), not just a log line
- [ ] Task creation never fails because a notification channel is down

**Security**
- [ ] Only a task's resolved assignee (or a role with override permission) can call `ResolveAsync` — enforced server-side against the assignee record, not the caller's claimed identity alone

**Testing**
- [ ] Concurrency test: two simultaneous `ResolveAsync` calls on the same task — exactly one succeeds
- [ ] SLA monitor tested with a fake clock, not real elapsed time

---

## 6. Agent Runtime

### Responsibility
Bootstraps an execution session on a target system — checks out a short-lived credential and opens a session (mainframe, thick client, server) — then hands a session handle to the Runner. It does not interpret the workflow graph.

### SOLID application
- **SRP** — `ISessionProvider` opens/closes a session; it has no knowledge of what the Runner will do with it.
- **OCP** — a new target type (say, an SSH-based Unix host) is added as a new `ISessionProvider` implementation; Runtime's dispatch code is untouched.
- **LSP** — every `ISessionProvider` must expose the same `OpenAsync`/`CloseAsync`/`HealthCheckAsync` contract regardless of target, so Runtime can manage any of them identically.
- **ISP** — `ISessionOpener` and `ISessionHealthMonitor` are separate — a background health-check sweep doesn't need open/close capability.
- **DIP** — Runtime depends on `ICredentialBrokerClient`, never on the Vault SDK directly; swapping CyberArk for HashiCorp changes only the Broker's internals.

### Core contracts

```csharp
/// <summary>Opens and manages the lifecycle of one session on a target system.</summary>
public interface ISessionProvider
{
    string TargetType { get; } // e.g. "mainframe-tn3270", "thick-client-rdp"

    /// <remarks>
    /// Steps:
    /// 1. Request a short-lived credential from ICredentialBrokerClient,
    ///    scoped to this specific RunId and TargetType.
    /// 2. Establish the underlying connection (protocol-specific).
    /// 3. Start session recording if the target's policy requires it.
    /// 4. Return an ISessionHandle wrapping the live connection and the
    ///    credential lease, so CloseAsync can revoke both together.
    /// </remarks>
    /// <exception cref="SessionCapacityExceededException">
    /// Thrown when the target system's concurrent-session limit is reached;
    /// callers should queue and retry, not fail the run outright.
    /// </exception>
    Task<ISessionHandle> OpenAsync(SessionRequest request, CancellationToken ct);

    /// <summary>Closes the session and revokes its credential lease, in that order.</summary>
    Task CloseAsync(ISessionHandle handle);
}
```

### Checklist

**Design & build**
- [ ] Session capacity tracked per target system (a semaphore, not an assumption of infinite scale) — see Scalability notes in the blueprint
- [ ] `CloseAsync` always runs (via `try/finally` or a DTF activity's compensation logic) even when the Runner's execution faults
- [ ] Session pooling policy (keep-warm vs. spin-down) is configurable per target type, not hardcoded

**Security**
- [ ] Credential lease and session lifetime are bound together — a session can never outlive its credential
- [ ] Session recording starts before any command is issued on the target, never after

**Testing**
- [ ] Fault-injection test: `OpenAsync` succeeds but the process crashes before `CloseAsync` — verify the credential is still revoked via the Broker's own TTL expiry as a backstop

---

## 7. Agent Runner / Executor

### Responsibility
Interprets a promoted workflow graph as a Durable Task Framework orchestration: walks nodes, evaluates edges (including loop-back edges), and dispatches each node to the right executor.

### SOLID application
- **SRP** — `IGraphInterpreter` (walks the graph) is separate from `INodeExecutor` (executes one node) is separate from `IEdgeConditionEvaluator` (decides which edge to follow).
- **OCP** — new node types are added as new `INodeExecutor` implementations registered in `INodeExecutorRegistry`; the interpreter's core loop never changes.
- **LSP** — every `INodeExecutor` must honor the same `ExecuteAsync(NodeContext) -> NodeResult` contract; the interpreter calls it uniformly regardless of node type.
- **ISP** — `INodeExecutor` exposes exactly `CanHandle` and `ExecuteAsync` — node-type-specific configuration lives in the node's own strongly-typed options class, not bloating the shared interface.
- **DIP** — the interpreter depends on `INodeExecutorRegistry` (an abstraction) to resolve an executor; it never `new`s a concrete executor by type name.

### Core contracts

```csharp
/// <summary>
/// The Durable Task Framework orchestrator function that interprets a
/// workflow graph. One instance of this orchestration = one workflow run.
/// </summary>
/// <remarks>
/// CRITICAL: orchestrator code must be deterministic — no direct calls to
/// DateTime.Now, no direct I/O, no unseeded randomness. All such calls
/// happen inside DTF activities, which are replayed from their recorded
/// results, not re-executed. Violating this corrupts replay after any
/// process restart. Non-deterministic calls belong in INodeExecutor
/// implementations invoked as activities, never inline in this function.
/// </remarks>
public interface IWorkflowOrchestrator
{
    /// <remarks>
    /// Steps:
    /// 1. Load the graph document (an activity call — fetched once from
    ///    the Workflow Registry, then held in orchestration state).
    /// 2. Set current node = Start; enter the interpretation loop.
    /// 3. On each iteration: resolve the current node's INodeExecutor via
    ///    the registry, invoke it as a DTF activity (giving replay-safety
    ///    for the node's real side effects), and record the NodeResult.
    /// 4. Evaluate outgoing edges via IEdgeConditionEvaluator against the
    ///    NodeResult to choose the next node — this is how loop-back
    ///    edges are followed; there is no special "loop" primitive, a
    ///    loop is just an edge whose condition points backward.
    /// 5. Enforce a hard iteration ceiling (from configuration) independent
    ///    of the graph author's own exit condition, as a safety net.
    /// 6. If the resolved node is a human-approval node, call
    ///    context.WaitForExternalEvent("ApprovalResolved") and suspend —
    ///    DTF dehydrates the orchestration until the Approvals service
    ///    raises that event.
    /// 7. Repeat until a terminal node is reached; persist final RunStatus.
    /// </remarks>
    Task RunAsync(OrchestrationContext context, WorkflowRunInput input);
}

/// <summary>Executes exactly one node type. Invoked as a DTF activity — side effects are safe to perform here.</summary>
public interface INodeExecutor
{
    bool CanHandle(string nodeType);

    /// <remarks>
    /// Steps:
    /// 1. Deserialize the node's typed options from NodeContext.Properties.
    /// 2. Perform the node's real work (call the Harness, call a Toolkit
    ///    connector, etc.) — this method IS the side-effecting boundary.
    /// 3. Wrap failures into a typed NodeResult.Failure with an error
    ///    category (Transient / ToolFailure / CredentialFailure / ...)
    ///    so the orchestrator's retry policy can react appropriately —
    ///    never let an exception escape uncategorized.
    /// </remarks>
    Task<NodeResult> ExecuteAsync(NodeContext context);
}
```

### Checklist

**Design & build**
- [ ] Orchestrator function contains zero direct I/O or non-deterministic calls — verified by code review checklist item, not just convention
- [ ] Every `INodeExecutor` implementation is idempotent, or explicitly documents why it's safe not to be (ties to the reliability discussion — replay can re-invoke an activity)
- [ ] Hard iteration ceiling enforced in code, independent of graph-authored exit conditions
- [ ] Orchestrator versioning strategy defined (DTF requires care: changing an in-flight orchestration's code shape breaks replay) — new orchestrator logic ships under a new version identifier, old in-flight runs finish on the old version

**Security**
- [ ] `NodeContext` never carries raw credentials — only a reference the executor exchanges via the Credential Broker at the moment of use

**Testing**
- [ ] Replay test: serialize a partial orchestration history, restart the host, confirm it resumes correctly (this is the single most important test class for this component)
- [ ] Each `INodeExecutor` unit-tested in isolation, independent of DTF, since it's a plain async method

---

## 8. Agent Harness

### Responsibility
Drives one agent's reasoning loop for a single node: assembles the prompt, calls the LLM Gateway, parses tool calls, invokes tools, and manages context growth across iterations.

### SOLID application
- **SRP** — `IPromptAssembler`, `IToolCallParser`, and `IContextCompactor` are separate collaborators inside the Harness, each independently testable.
- **OCP** — new tool-call formats (should a provider change its function-calling schema) are handled by swapping `IToolCallParser`, without touching the harness loop.
- **LSP** — any `IContextCompactor` implementation (sliding-window, summarization-based) must return a context that still satisfies the token budget — the harness doesn't care which strategy produced it.
- **ISP** — `IContextStore` (append/read turns) is separate from `IContextCompactor` (reduce turns) — a component that only needs to log history doesn't depend on compaction logic.
- **DIP** — the Harness depends on `ILlmClient` (implemented by the LLM Gateway) and `IToolInvoker` (implemented by the Toolkit), never on a concrete model SDK or connector.

### Message roles and tool-call caps (Amended 2026-11-12, `build-agent-tool-calling`)

An agent run (`agent.invoke`, the only caller that passes `HarnessRequest.Agent`) sends the model **separate typed messages**, never one
flattened string:

| Role | Holds | Never holds |
|---|---|---|
| `system` | The pinned agent version's system instructions, and nothing else | Tool results, task input, summaries of either |
| `user` | The task input, and a compaction summary of earlier turns | Tool results as text |
| `assistant` | The model's own earlier output, with the tool calls it made (id, name, arguments JSON) | |
| `tool` | One tool result per call, carrying the id of the call it answers, flagged as an error when the call failed or was refused | Instructions: a tool result is data and is never promoted to `system` |

- **Stable content first.** The system message and the tool definitions come first, the growing transcript last, so the Gateway's prompt cache
  keeps working. Tool schemas travel as typed tool definitions on the request (§9), not as prompt text.
- **Pairing.** A provider rejects a tool result with no matching call and a call with no result, so `IPromptAssembler` drops a result whose call was
  compacted away and removes a call whose result is missing.
- **`harness.turn` wire behaviour is unchanged**: it still sends its assembled prompt as one `user` message and never carries typed messages. On `harness.turn`, duplicate or unsafe ids are also replaced by platform ids (`dup_*`/`tc_*`), used only for correlation (invoker request id, stored context); its dispatch behaviour is unchanged (malformed reasons are not enforced there, as before), and since it sends no typed messages, nothing changes on the wire.
- **Malformed and unknown calls.** The provider adapter marks a tool call malformed (missing id or name, arguments that are not valid JSON or not
  a JSON object, or an id repeated within the response or reusing an earlier id on the node: reason `duplicate_id`, where the Harness first gives the
  repeat a collision-free, deterministic platform id such as `dup_{iteration}_{n}` so the conversation keeps unique ids for the provider; every id sent to a provider matches
  `^[A-Za-z0-9_-]{1,40}$`, and a model id that does not is silently renamed `tc_{iteration}_{n}` and still dispatched, since the id is only a correlation key). For agent runs (`agent.invoke`) the Harness refuses such a call as a recorded `tool_call_malformed` outcome, and refuses a name that is not on the pinned
  allow-list as `tool_not_allowed`; neither reaches `IToolInvoker` or the tool binding in an agent run (the `harness.turn` path is pre-existing and unchanged), and each is returned to the model as an error `tool` message.
  The model never selects a connector, an operation or a credential scope.
- **Caps replace the fixed ceiling.** The old fixed 8 calls per response and 32 per node execution are now data: each agent version carries
  `MaxToolCallsPerResponse` (1 to 64) and `MaxToolCallsPerNode` (1 to 1000, never below the per-response value), both under a tenant-wide
  maximum (§21). `HarnessAgentOptions` receives min(version cap, current tenant maximum) from the executor; calls over a cap are refused as
  `tool_limit_exceeded` and refused calls do not count toward a cap. The iteration ceiling (`MaxIterations`) is separate and unchanged.

### Core contracts

```csharp
/// <summary>Drives the assemble → call → parse → invoke loop for one agent turn sequence.</summary>
public interface IAgentHarness
{
    /// <remarks>
    /// Steps:
    /// 1. Load current context via IContextStore; if it exceeds the
    ///    configured token budget, invoke IContextCompactor before
    ///    building the next prompt — never send an over-budget prompt.
    /// 2. Build the prompt via IPromptAssembler (stable content — system
    ///    instructions, tool schemas, knowledge — first; volatile content
    ///    last, to maximize prompt-cache hits at the Gateway).
    /// 3. Call ILlmClient.CompleteAsync; on a rate-limit response, the
    ///    Gateway itself handles backoff — the Harness simply awaits.
    /// 4. Parse the response via IToolCallParser. If it contains tool
    ///    calls, invoke each via IToolInvoker, append results to context,
    ///    and loop back to step 1 (this is the agent's own internal
    ///    loop — distinct from the workflow graph's loop-back edges).
    /// 5. If the response is a final answer (no tool calls), append it
    ///    to context and return control to the calling INodeExecutor.
    /// 6. Enforce a max-tool-call-iterations ceiling independent of any
    ///    model-side stopping behavior, as a cost and runaway-loop guard.
    /// </remarks>
    Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct);
}

/// <summary>Reduces accumulated context to fit a token budget without discarding decision-relevant information.</summary>
public interface IContextCompactor
{
    /// <remarks>
    /// Steps:
    /// 1. Partition turns into "recent" (kept verbatim, last N turns) and
    ///    "older" (candidates for compaction).
    /// 2. Summarize older turns via a cheap/fast model call — this is
    ///    itself an LLM call routed through the Gateway, so it is also
    ///    subject to the same telemetry and cost accounting.
    /// 3. Replace the older turns with the summary; retain any turn
    ///    flagged as "pinned" (e.g. the original task instructions)
    ///    regardless of age.
    /// </remarks>
    Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget);
}
```

### Checklist

**Design & build**
- [ ] Token budget check happens before every LLM call, not after a failure response
- [ ] Prompt shape puts stable content first, volatile content last (cache-friendly ordering) — a lint rule, not a convention people remember by hand
- [ ] Max-iteration ceiling on the tool-call loop, separate from and in addition to the workflow graph's own loop guard

**Testing**
- [ ] Compaction tested for information loss on a fixed transcript fixture — pinned instructions must always survive compaction
- [ ] Harness loop tested with a fake `ILlmClient` that returns scripted tool-call sequences, including a runaway sequence that must hit the iteration ceiling

---

## 9. LLM Gateway / Model Router

### Responsibility
The single point every prompt and response passes through: provider abstraction, model routing, rate limiting, redaction, cost accounting, and telemetry emission.

### SOLID application
- **SRP** — `IModelRoutingPolicy`, `IRateLimiter`, `IRedactionFilter`, and `ILlmSpanEmitter` are four separate collaborators the Gateway composes, not one monolithic class.
- **OCP** — a new provider (say, a newly added Bedrock-hosted model) is onboarded by implementing `ILlmProviderClient`; the Gateway's routing and rate-limiting logic is unaffected.
- **LSP** — every `ILlmProviderClient` must accept the same normalized `LlmRequest` and return the same normalized `LlmResponse`, including how it reports rate-limit errors — the Gateway's retry logic works identically regardless of provider.
- **ISP** — `ILlmProviderClient` exposes only `CompleteAsync`/`StreamAsync`; provider-specific extras (e.g. embeddings) live on a separate optional interface, not bolted onto the core contract.
- **DIP** — the Gateway depends on `ILlmProviderClient` abstractions resolved by `IModelRoutingPolicy`; it never references a concrete Anthropic/OpenAI/Azure SDK type outside the provider adapters themselves.

### Request shape: message roles and typed tool definitions (Amended 2026-11-12, `build-agent-tool-calling`)

The normalized `LlmRequest` carries typed messages and typed tool definitions; each provider adapter turns them into its own wire shape, and
provider-specific JSON stays inside the adapters.

```csharp
public sealed record LlmMessage(
    string Role,                          // "system" | "user" | "assistant" | "tool"
    string Content,
    bool IsSensitive = false,             // forces a hard mask in any role
    IReadOnlyList<LlmToolCall>? ToolCalls = null,   // assistant messages: id, name, arguments JSON
    string? ToolCallId = null,            // tool messages: the call being answered
    bool IsToolError = false);            // tool messages: the call failed or was refused

public sealed record LlmToolDefinition(string Name, string Description, string InputSchemaJson); // Name matches ^[A-Za-z0-9_-]{1,64}$

// LlmRequest gains: IReadOnlyList<LlmToolDefinition>? Tools   (the response keeps ToolCallsJson: [{ id, name, argumentsJson, malformed? }])
```

- **Tool definitions** carry only a name, a description and an argument schema built from the pinned, published, captured tool identity. Nothing a
  model could use to choose a connector, an operation or a credential scope is in them. A name outside `^[A-Za-z0-9_-]{1,64}$`, or a repeated name, is
  refused by the Gateway before routing, budget, key resolution and any provider call (error category `InvalidToolDefinition`); an adapter also
  refuses it. A name is never silently renamed.
- **Anthropic Messages.** Top-level `system` (only `system` messages); `tools[]` with `input_schema`; an assistant message with tool calls becomes
  `tool_use` blocks; consecutive `tool` messages become ONE `user` message of `tool_result` blocks with `tool_use_id` (and `is_error`);
  `tool_use` blocks in the response become `ToolCallsJson`.
- **OpenAI Chat Completions.** `tools[]` of `type: "function"`; an assistant message carries `tool_calls` with string `arguments`; each `tool` message
  is its own `role: "tool"` message with `tool_call_id`; `message.tool_calls` in the response become `ToolCallsJson`.
- **Redaction (step 1) covers every role.** Tool-message content, assistant tool-call arguments and system text all pass through `IRedactionFilter`;
  a message flagged sensitive is hard-masked, and the arguments of a sensitive assistant message are emptied. Redacted arguments stay a JSON object.
- **Per turn.** Every model turn is its own `CompleteAsync` call, so redaction, routing, the per-call project key (carried on the
  `HttpRequestMessage`, never cached in an adapter, never logged as a header), the budget check and the usage row (project, user, key reference, node)
  apply to every turn of a tool-calling run.
- **Malformed provider tool calls** (missing id or name, arguments that are not a JSON object) are not provider failures: the adapter passes them on with a
  `malformed` reason and the Harness refuses them (§8).

### Core contracts

```csharp
/// <summary>Normalized contract every model provider adapter implements.</summary>
public interface ILlmProviderClient
{
    string ProviderId { get; }
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}

/// <summary>Decides which provider/model handles a given call.</summary>
public interface IModelRoutingPolicy
{
    /// <remarks>
    /// Steps:
    /// 1. Read the calling node's declared complexity hint (e.g.
    ///    "classification" vs "deep-reasoning") from LlmRequest.Metadata.
    /// 2. Look up the tenant's configured routing table for that hint —
    ///    tenants may pin specific models for cost or compliance reasons.
    /// 3. If the preferred provider is circuit-broken (see reliability
    ///    notes), fall back to the next configured provider in order.
    /// 4. Return the resolved ILlmProviderClient plus the resolved model
    ///    identifier to use.
    /// </remarks>
    Task<ResolvedRoute> ResolveAsync(LlmRequest request);
}

/// <summary>Entry point the Agent Harness calls; composes routing, limits, redaction, and telemetry around a provider call.</summary>
public interface ILlmGateway
{
    /// <remarks>
    /// Steps:
    /// 1. Run IRedactionFilter over the outbound prompt, masking any
    ///    field tagged sensitive by the calling context (e.g. data
    ///    pulled from a mainframe screen in this run).
    /// 2. Resolve a route via IModelRoutingPolicy.
    /// 3. Acquire a rate-limit token via IRateLimiter for the resolved
    ///    provider; if unavailable, queue with backoff rather than fail
    ///    immediately, up to a configured max wait.
    /// 4. Call the resolved ILlmProviderClient inside a circuit breaker.
    /// 5. Record token counts and cost against the run's budget; if the
    ///    run's per-workflow token budget is now exceeded, mark the
    ///    result accordingly so the caller can halt gracefully.
    /// 6. Emit an OpenInference-shaped span via ILlmSpanEmitter, tagged
    ///    with RunId, NodeId, and TenantId, regardless of success/failure.
    /// 7. Return the (possibly redacted-on-the-way-back) response.
    /// </remarks>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}
```

### Checklist

**Design & build**
- [ ] Every LLM call in the platform goes through this Gateway — no node executor or harness holds a direct provider SDK reference
- [ ] Provider fallback chain configurable per tenant, with circuit-breaker state tracked per provider
- [ ] Per-run and per-tenant token budgets enforced here, not left to after-the-fact billing review

**Security**
- [ ] Redaction runs before the network call is made, not as a post-hoc log scrub
- [ ] Provider API keys loaded from the Credential Broker / Vault, never from appsettings or environment variables checked into source control

**Testing**
- [ ] Fallback chain tested by simulating a primary-provider outage (fake client returning a fault) and asserting the secondary is used
- [ ] Redaction filter tested against a fixture list of known-sensitive field patterns

---

## 10. Agent Toolkit (Connectors)

### Responsibility
Uniform abstraction over every real-world action a workflow can take — web automation (Playwright/CDP), thick-client automation, mainframe terminals, databases, and APIs — so the Harness and Runner never need to know which underlying technology a given tool call uses.

### SOLID application
- **SRP** — each connector class handles exactly one target technology; a Playwright connector never grows mainframe-specific branches.
- **OCP** — a new connector is added by implementing `IToolConnector` and registering it; existing connectors and the dispatch code are untouched.
- **LSP** — every `IToolConnector` honors the same `ConnectAsync` / `InvokeAsync` / `DisconnectAsync` lifecycle, so the Runner can manage any of them uniformly, including timeout and retry wrapping.
- **ISP** — capability-specific behavior (screenshot capture, screen recording) is exposed via optional marker interfaces (`ISupportsScreenshot`) that a connector implements only if it actually supports them, rather than one bloated `IToolConnector` with unused methods on most connectors.
- **DIP** — the Harness's `IToolInvoker` depends on `IToolConnector` abstractions resolved from an `IConnectorRegistry`, never a concrete `PlaywrightConnector` type.

### Core contracts

```csharp
/// <summary>Base lifecycle every connector implements, regardless of target technology.</summary>
public interface IToolConnector
{
    string ConnectorType { get; } // e.g. "web.playwright", "mainframe.tn3270", "db.sql"

    /// <remarks>
    /// Steps:
    /// 1. Obtain the session handle for this run from Agent Runtime
    ///    (the connector never opens its own out-of-band connection —
    ///    it rides the session Runtime already established).
    /// 2. Perform any connector-specific handshake (e.g. attach a
    ///    Playwright browser context, or a mainframe screen-scrape library
    ///    to the underlying terminal session).
    /// </remarks>
    Task ConnectAsync(ISessionHandle session, CancellationToken ct);

    /// <remarks>
    /// Steps:
    /// 1. Deserialize the tool call's typed arguments.
    /// 2. Perform the action against the connected target.
    /// 3. Capture and return structured output, trimmed/summarized per
    ///    the connector's configured output-size policy — raw multi-KB
    ///    screen dumps are not passed back verbatim (see token-optimization
    ///    guidance: trim at the source, not in the Harness).
    /// 4. On failure, classify the error (Transient / TargetRejected /
    ///    Timeout) so the orchestrator's retry policy can react correctly.
    /// </remarks>
    Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct);

    Task DisconnectAsync();
}

/// <summary>Optional capability — implemented only by connectors that can produce visual evidence.</summary>
public interface ISupportsScreenshot
{
    Task<byte[]> CaptureScreenshotAsync();
}
```

### Checklist

**Design & build**
- [ ] Every connector reads its session from `ISessionHandle`, never opens a parallel out-of-band connection with its own credentials
- [ ] Output trimming/summarization happens inside the connector, before the result reaches the Harness's context
- [ ] Connector-level retry and circuit-breaker policy configurable per connector type (a flaky mainframe screen-scrape needs different tolerances than a REST API call)

**Security**
- [ ] Connectors never log raw captured screen content or API payloads at a verbosity level enabled in production, given the potential for sensitive data exposure
- [ ] Sandboxed execution for web connectors (isolated browser context per run, destroyed on completion — no shared cookies/storage across tenants)

**Testing**
- [ ] Each connector has a contract test suite it must pass to be registered (verifies lifecycle compliance, error classification correctness)
- [ ] Simulation-mode fakes exist for every connector type, used by Agent Studio's dry-run feature

### Amendment 2026-11-14: connector framework (ADR 0001, accepted)
`docs/architecture/decisions/0001-connector-framework.md` governs connectors from now on and overrides the "one connector class per target technology" model above where they differ.
- **Engines** (code, few): HTTP, relational database, document database, tabular files, file and object storage, MCP client; browser (Playwright) later; mainframe skipped until a validation environment exists (owner, 2026-11-15). **Providers** are small driver adapters inside an engine (SQL Server, PostgreSQL and Oracle first in the relational engine).
- **Connector definitions are data:** versioned manifests (engine, provider, auth through the Credential Broker, connection parameters, operations with input and output schemas, limits), maker-checker publish, published versions immutable, tools pin a definition version. Created **at tenant level only**, available to every project in the tenant (`connectors.manage`, `connectors.publish`). Built by OpenAPI or Postman import, database introspection, MCP sync, an Agent Hub builder or a manifest file.
- **Connections** are tenant-level instances of a definition with a credential scope; projects use them through tools.
- **Data sources are read-only** in the first release. Queries are parameterised; natural-language queries come last.
- **Results:** at most 1,000 records per call (hard cap, `truncated` flag); larger-than-sample results go to the artifact store (`Local` or `S3`, `AzureBlob` later) and the model receives a summary and a reference.
- **Placement:** engines run in the Agent Runner (execution zone); introspection and "test connection" run there too, never in the Platform API. No on-premises gateway: sources must be reachable from where the platform runs.

### Connector framework as built (Amended 2026-11-18, `build-connector-framework`)
Amended 2026-11-18 (`build-connector-framework`). Detail of the 2026-11-14 amendment above, as decided and built; migration `0045`.
- **Definitions and versions:** `connectors.ConnectorDefinitions` (tenant, unique key of 2 to 64 characters, engine, provider) and `ConnectorDefinitionVersions` (Draft, Published, Deprecated, Archived; one open Draft; manifest JSON up to 1 MiB, SHA-256 stored at publish). A Published version is immutable by trigger; publish needs `connectors.publish` and a person other than the author; `If-Match` carries the row version, compared under the lock (missing 428, malformed 400, stale 409).
- **Validator rules (one shared validator, run at save, at publish and again at run time):** only engines and providers registered in the Runner (startup registration) are accepted; no literal secret anywhere (masked paths in errors, never the value); read operations only (`GET`, `HEAD`); every operation key, parameter and header name is checked against fixed patterns; static headers may not name an auth, trace or hop header; limits are clamped (records 1 to 1,000, timeout at most 30 s, response bytes at most 32 MiB); the auth block is declarative and always names a credential scope, never a value.
- **Connections and revisions:** `Connections` (tenant-level, name unique per tenant, optional archive as the kill switch) with `ConnectionRevisions` (Draft, Active, Superseded, Discarded). Parameters are validated against the definition's parameter schema, the base URL against the platform base-URL policy (scheme, port, allow-listed host, no private literal, no userinfo), the credential pair against the operator-curated allowed scopes. Activating a revision needs `connectors.publish` and a person other than the revision's author (second-person activation); the archived check runs inside the same lock.
- **Tool pins and fixed parameters:** `agents.ToolVersions` gains `ConnectorDefinitionVersionId`, `ConnectionId`, `DefinitionOperationKey`, `MaxRecordsPerCall` and `FixedParametersJson`. A pinned tool is forced to HttpApi, operation `definition`, `ReadOnly` and an empty config; the credential pair is copied from the active revision; the input schema is derived from the operation's declared parameters. Fixed parameters (a JSON object, at most 8,192 characters) must name declared parameters, obey their type, enum, length and pattern, and hold no secret-like value; they are removed from the model's schema, merged into the request and cannot be set by the model. All pin columns are frozen at publish.
- **Permissions:** `connectors.manage` (create, edit, import, archive), `connectors.publish` (publish a definition version, activate a revision) and `artifacts.download` (download a full artifact), all seeded to Admin; download also needs project access.
- **Test connection** is a Runner job: the Platform API only inserts a Pending row of ids (one open test per connection, ten a minute per tenant under a per-tenant lock); the Runner claims it (`UPDLOCK, READPAST`), reloads everything from the ids, and checks reachability only (egress policy, DNS, TLS, one unauthenticated GET, redirects off). It stores a generic result code, the HTTP status and the elapsed time and nothing the peer sent; it requests no credential.
- **Results:** at most 1,000 records per call (`truncated` flag). Up to 50 records and 64 KiB return inline. Larger results become an artifact and the model receives `{columns, rowCount, truncated, sample, artifactId}`: the sample is at most 50 records and 64 KiB, the column list at most 8 KiB (whole columns), and never any other record.
- **Artifact store:** `IArtifactStore` with a `Local` folder backend (refused in Production unless explicitly allowed) and an `S3` backend (the only code that references the AWS SDK); keys are built from Guid columns only (tenant, project, run, step, artifact); envelope encryption (AES-256-GCM data key per artifact, wrapped by a key-encryption key from configuration; the ring must hold the active key; a row naming a missing key is an error); write order is quotas and Pending row, encrypt, put, verify size, Committed. Quotas: 16 MiB per artifact, 500 and 512 MiB per run, a per-tenant byte limit, checked and inserted as one step under a per-tenant lock. Retention is per tenant (1 to 365 days, default 30) and applies to existing artifacts; a purge under a SQL lease deletes the object, then the row; a row that fails is skipped and backed off. The Platform API holds the read side only. Backend failures are `ARTIFACT_UNAVAILABLE`, never "not found".
- **Download route:** `GET /api/v1/artifacts/{id}/content` (`artifacts.download` plus project access); every unreachable case is the same 404; the audit row (Granted, Denied, IntegrityFailed, Unavailable) is written before any byte is sent; fixed headers (attachment, nosniff, no-store, sandbox).
- **`read_artifact` and `artifactRef`:** `read_artifact` is offered only with a definition tool; it pages the run's own artifact at most 50 records and 64 KiB per call, with a budget of 200 records and 256 KiB per node visit (one `ExecuteAsync`). `artifactRef` is accepted on `agent.invoke` only, where the node receives the summary and never the full content.
- **Refusal codes:** `INVALID_REQUEST_TARGET`, `DEFINITION_INVALID`, `REDIRECT_NOT_FOLLOWED`, `PAGING_ORIGIN_MISMATCH`, `RESPONSE_TOO_LARGE`, `RESPONSE_NOT_JSON`, `TIMEOUT`, `HOST_NOT_ALLOWED`, `UPSTREAM_ERROR`, `RATE_LIMITED`, `CONNECT_FAILED`, `invalid_arguments`; tool pins: `DEFINITION_PIN_INVALID`, `DEFINITION_VERSION_NOT_PUBLISHED`, `CONNECTION_ARCHIVED`, `CONNECTION_NOT_ACTIVE`, `CONNECTION_CHANGED`, `FIXED_PARAMETERS_INVALID`; artifacts: `artifact_not_found`, `artifact_unavailable`, `ARTIFACT_TOO_LARGE`, `ARTIFACT_RUN_QUOTA`, `ARTIFACT_TENANT_QUOTA`, `ARTIFACT_WRITE_FAILED`, `ARTIFACT_STORE_NOT_CONFIGURED`, `ARTIFACT_READ_BUDGET_EXHAUSTED`; probe: `OK`, `HOST_NOT_ALLOWED`, `PRIVATE_ADDRESS`, `DNS_FAILED`, `CONNECT_FAILED`, `TLS_FAILED`, `TIMEOUT`, `HTTP_STATUS`, `REDIRECT_NOT_FOLLOWED`.
- **Agent publish warning:** publishing an agent version that pins a definition-backed tool and a Write tool succeeds and returns the non-blocking warning `READ_AND_WRITE_TOOLS_COMBINED`.
- **Open items (escalations, owner decisions pending):** E1 credential scope names are platform-wide, not per tenant (the Broker must namespace backend paths before it returns secret material); E2 authenticated connectors do not authenticate yet (the Broker issues metadata-only leases, so the framework works only with APIs that need no credentials); E3 S3 credentials come from workload identity or user secrets, not the Broker; E4 model access to full results is limited to the `read_artifact` budget; E5 no run deletion exists, so artifacts are deleted by retention only; E6 definitions and connection revisions always need a second person with `connectors.publish`.

---

## 11. Credential Broker

### Responsibility
A narrowly-scoped policy layer in front of Vault/CyberArk: decides whether a specific run is allowed to check out a specific credential right now, issues it with a short TTL, and revokes it deterministically. It is not a general secrets store — Vault/CyberArk remain that.

### SOLID application
- **SRP** — `IPolicyEvaluator` (is this allowed) is separate from `ISecretBackend` (talks to Vault/CyberArk) is separate from `IAuditLogger` (immutable record of every issuance).
- **OCP** — a new secrets backend is added by implementing `ISecretBackend`; policy logic is entirely unaffected by which backend is in use.
- **LSP** — every `ISecretBackend` implementation must support the same lease/revoke contract, so switching from HashiCorp to CyberArk (or running both) never changes calling code.
- **ISP** — `ISecretIssuer` and `ISecretRevoker` are separate — a monitoring job that only needs to check active leases doesn't depend on issuance capability.
- **DIP** — the Broker's API layer depends on `IPolicyEvaluator` and `ISecretBackend` abstractions; the concrete Vault client library is confined to one adapter class.

### Core contracts

```csharp
/// <summary>Decides whether a run may check out a given credential right now.</summary>
public interface IPolicyEvaluator
{
    /// <remarks>
    /// Steps:
    /// 1. Confirm the requesting RunId corresponds to an actually
    ///    Running orchestration (query the Registry/run-history, not
    ///    the caller's self-reported state).
    /// 2. Confirm the workflow version this run is executing is
    ///    authorized to use this specific credential scope (declared at
    ///    authoring time in the graph, checked here at runtime).
    /// 3. Confirm the tenant's active-credential quota isn't exceeded.
    /// 4. Return Allow or Deny with a reason string, always logged
    ///    regardless of outcome.
    /// </remarks>
    Task<PolicyDecision> EvaluateAsync(CredentialRequest request);
}

/// <summary>Thin adapter over a concrete secrets backend (Vault, CyberArk).</summary>
public interface ISecretBackend
{
    /// <remarks>
    /// Steps:
    /// 1. Request a dynamic/short-lived secret from the backend, scoped
    ///    to the minimum permissions the target system requires.
    /// 2. Record the backend-issued lease ID alongside our own
    ///    CredentialLease record so revocation can reference either.
    /// </remarks>
    Task<CredentialLease> IssueAsync(CredentialScope scope, TimeSpan ttl);

    Task RevokeAsync(CredentialLease lease);
}

/// <summary>Public contract Agent Runtime calls — composes policy, backend, and audit.</summary>
public interface ICredentialBroker
{
    /// <remarks>
    /// Steps:
    /// 1. Evaluate policy via IPolicyEvaluator; on Deny, write an audit
    ///    entry and throw CredentialDeniedException — never issue on a
    ///    Deny regardless of caller retries.
    /// 2. On Allow, issue via ISecretBackend with the shortest TTL that
    ///    covers the expected session duration.
    /// 3. Write an immutable IAuditLogger entry: RunId, TargetType,
    ///    Scope, IssuedAt, ExpiresAt — before returning to the caller.
    /// 4. Return the lease; the caller (Agent Runtime) is responsible
    ///    for calling RevokeAsync when the session closes.
    /// </remarks>
    Task<CredentialLease> RequestAsync(CredentialRequest request);

    Task RevokeAsync(CredentialLease lease);
}
```

### Checklist

**Design & build**
- [ ] Deployed as its own service, reachable only from the execution-plane network segment — never co-located with the public-facing Web API (see blueprint decision)
- [ ] TTL defaults to the shortest value that covers a typical session, with a hard maximum regardless of what a caller requests
- [ ] Revocation is deterministic on session close and additionally backstopped by the backend's own TTL expiry — never rely on revocation alone

**Security**
- [ ] Every issuance and revocation is audit-logged before the response returns to the caller, not asynchronously after
- [ ] Policy evaluation always runs, even for callers on the trusted internal network — network location is not a substitute for authorization

**Testing**
- [ ] Policy evaluator tested against fixtures for every Deny reason (run not active, scope not authorized, quota exceeded)
- [ ] Chaos test: kill the Broker process immediately after issuance, before the caller's session opens — confirm the backend's own TTL still expires the credential

---

## 12. Multi-Tenancy Library

### Responsibility
Cross-cutting tenant resolution and data isolation, shared by every service in the platform. Not a service of its own — a library each service references.

### SOLID application
- **SRP** — `ITenantResolver` (resolve the current tenant) is separate from `ITenantContextAccessor` (ambient access to it) is separate from the EF Core query-filter extension.
- **OCP** — new resolution strategies (claim-based, subdomain-based, header-based) implement `ITenantResolutionStrategy` and are added to a resolution pipeline without touching existing strategies.
- **LSP** — every `ITenantResolutionStrategy` returns the same `TenantId?` shape (null meaning "this strategy found nothing," never an exception for the not-found case) so the pipeline can try the next strategy uniformly.
- **ISP** — read access (`ITenantContextAccessor.Current`) is separate from the administrative `ITenantProvisioningService` — application code that only needs to know "who am I serving" never links against tenant-creation logic.
- **DIP** — every service depends on `ITenantContextAccessor`, never reads `HttpContext.User` claims directly outside the one composition-root piece of middleware that populates it.

### Core contracts

```csharp
/// <summary>Populated once per request/orchestration by middleware; read everywhere else.</summary>
public interface ITenantContextAccessor
{
    TenantId Current { get; }
}

/// <summary>One strategy for resolving a tenant from an incoming request.</summary>
public interface ITenantResolutionStrategy
{
    /// <returns>The resolved tenant, or null if this strategy found no match — never throws for "not found."</returns>
    Task<TenantId?> TryResolveAsync(HttpContext context);
}

/// <summary>Applied once at the EF Core model-building stage; adds a global filter to every tenant-scoped entity.</summary>
public static class TenantQueryFilterExtensions
{
    /// <remarks>
    /// Steps:
    /// 1. For every entity type implementing IHasTenant, add a global
    ///    query filter: e.Property(x => x.TenantId) == accessor.Current.
    /// 2. This filter applies to every LINQ query automatically —
    ///    cross-tenant access requires an explicit, reviewed
    ///    IgnoreQueryFilters() call, making it a visible exception in
    ///    code review rather than a silent possibility.
    /// </remarks>
    public static void ApplyTenantFilters(this ModelBuilder builder, ITenantContextAccessor accessor);
}
```

### Checklist

**Design & build**
- [ ] Every table storing tenant-scoped data implements `IHasTenant` and has the global query filter applied — enforced by a startup check that fails fast if any entity is missing it
- [ ] `IgnoreQueryFilters()` usages are grep-able and require a code-review comment explaining why cross-tenant access is intentional at that call site
- [ ] Per-tenant quotas (active runs, credential issuance rate) enforced through this library's context, not duplicated per service

### Known limitation: `ApplyTenantFilters` only reaches entities with their own `TenantId` column

Found and proven during `build-workflow-registry` (Tier 2). In the real schema (`data-model-specification.md` §4), only root-of-context tables carry `TenantId` directly — `WorkflowDefinitions`, `RunHistory`, `Tenants`/`KnowledgeBundles`/`CostLedger` themselves. Everything hanging off them (`WorkflowVersions`, `ApprovalTasks`, `CredentialAuditLog`, `NodeExecutionLog`, and most other child tables across every schema) links via `WorkflowId`/`RunId`, not a repeated `TenantId` column — `IHasTenant`'s global filter has nothing to attach to on those tables.

This is not a bug to fix in this library; it's the normalization design working as intended (repeating `TenantId` on every child table would be exactly the kind of transitive-dependency duplication the data model's 3NF discussion argues against). The accepted, tested pattern instead: **a child table's isolation is enforced by always resolving through its tenant-filtered parent first** — e.g. `WorkflowRegistryDbContext` reaches `WorkflowVersions` only via a `WorkflowDefinitions` navigation that already carries the tenant filter, never via a direct `DbSet<WorkflowVersions>` query. Every chunk with a child table in this shape (`build-approvals-hitl` off `RunHistory`, `build-credential-broker`'s audit log off `RunHistory`, and others) should follow the same pattern and prove it with the same kind of real cross-tenant test `build-workflow-registry` wrote — not assume this library covers it for them automatically.

**Security**
- [ ] Resolution strategy order is fixed and documented (e.g. claim first, subdomain fallback) — ambiguity here is a tenant-isolation bug waiting to happen
- [ ] A request that resolves to no tenant is rejected outright, never defaulted to a "default" tenant

**Testing**
- [ ] Isolation test: seed two tenants' data, query as tenant A, assert zero rows from tenant B are ever returned — run against every entity implementing `IHasTenant`, not spot-checked

---

## 13. Observability Library

### Responsibility
Shared instrumentation wired into every service (traces, logs, metrics) plus the LLM-specific span emission used by the Gateway to feed Arize/Phoenix.

### SOLID application
- **SRP** — `ITraceEnricher`, `IMetricRecorder`, and `ILlmSpanEmitter` are separate collaborators; adding a new metric never touches trace-enrichment code.
- **OCP** — new export destinations (App Insights, Grafana/Tempo, Arize) implement `ITelemetryExporter` and are registered at startup; instrumentation call sites never change.
- **LSP** — every `ITelemetryExporter` accepts the same normalized span/metric shape, so adding a second exporter (dual-writing during a migration) never requires touching call sites.
- **ISP** — `ILlmSpanEmitter` (LLM-specific, OpenInference-shaped) is separate from the general-purpose `ITraceEnricher` — a service with no LLM calls never references LLM span types.
- **DIP** — all instrumentation code depends on these interfaces; concrete OTel SDK and Arize client wiring is confined to the composition root of each service.

### Core contracts

```csharp
/// <summary>Enriches the ambient trace with platform-standard attributes on every span.</summary>
public interface ITraceEnricher
{
    /// <remarks>
    /// Steps:
    /// 1. Attach RunId, TenantId, and WorkflowVersionId to the current
    ///    Activity as OTel baggage, so every downstream span — across
    ///    process and service boundaries — inherits them automatically.
    /// 2. This is called once, at the entry point of a run (Web API
    ///    dispatch, or orchestration start), not per span.
    /// </remarks>
    void EnrichCurrentTrace(RunId runId, TenantId tenantId, WorkflowVersionId versionId);
}

/// <summary>Emits an LLM-call span in the OpenInference/OTel GenAI convention.</summary>
public interface ILlmSpanEmitter
{
    /// <remarks>
    /// Steps:
    /// 1. Build a span carrying model ID, provider, token counts
    ///    (prompt/completion/total), latency, and cost — with the
    ///    prompt/response payloads themselves redacted per the same
    ///    IRedactionFilter policy the Gateway already applied outbound.
    /// 2. Tag the span with RunId/NodeId/TenantId, inherited from the
    ///    ambient trace context set by ITraceEnricher — never re-derived.
    /// 3. Hand off to every registered ITelemetryExporter; a failure in
    ///    one exporter must not block or delay the caller's response.
    /// </remarks>
    void EmitLlmCallSpan(LlmCallTelemetry telemetry);
}
```

### Checklist

**Design & build**
- [ ] `ITraceEnricher.EnrichCurrentTrace` is called exactly once per run, at the true entry point — never re-derived per node, or baggage drifts
- [ ] Exporter failures are fire-and-forget from the caller's perspective — telemetry must never be on the critical path of a workflow's success
- [ ] Sampling policy defined for high-volume traces (e.g. tail-based sampling that always keeps error traces, regardless of sample rate)

**Security**
- [ ] LLM spans carry redacted content only — the same redaction policy applied before the outbound call, applied again to what gets recorded
- [ ] Exporter destinations (especially SaaS ones like Arize) are configurable per tenant/environment, so a tenant requiring data residency can be routed to a self-hosted Phoenix instance instead

**Testing**
- [ ] Correlation test: trigger a run, assert the same RunId appears in the Web API log, the orchestrator's trace, and the emitted LLM span, end to end
- [ ] Exporter-failure test: a fake exporter that always throws must never cause a node execution to fail

---

## 14. Data Model (SQL Server)

### Responsibility
System-of-record schema for workflow metadata, run history, approvals, and tenancy. The Durable Task Framework's own instance-store tables (via `DurableTask.SqlServer`) live in the same database but are treated as DTF-owned — application code reads them for the run-history/replay view but never writes to them directly.

### Design principle (schema-level analogue of SRP)
Each table has exactly one owning service. `WorkflowDefinitions`/`WorkflowVersions` are owned by the Registry; `ApprovalTasks` is owned by the Approvals service; nothing else writes to them directly, even though other services may hold read replicas or projections. A shared mega-table serving multiple bounded contexts is exactly the schema-level violation SRP warns against in code.

### Core tables

```sql
-- Owned by: Workflow Registry
CREATE TABLE WorkflowDefinitions (
    WorkflowId       UNIQUEIDENTIFIER PRIMARY KEY,
    TenantId         UNIQUEIDENTIFIER NOT NULL,
    Name             NVARCHAR(200)    NOT NULL,
    CreatedAt        DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_WorkflowDefinitions_Tenant (TenantId)
);

-- Owned by: Workflow Registry. Immutable once Status moves past Draft.
CREATE TABLE WorkflowVersions (
    WorkflowVersionId UNIQUEIDENTIFIER PRIMARY KEY,
    WorkflowId        UNIQUEIDENTIFIER NOT NULL REFERENCES WorkflowDefinitions(WorkflowId),
    GraphDocument     NVARCHAR(MAX)    NOT NULL, -- validated JSON graph
    Status            NVARCHAR(20)     NOT NULL, -- Draft | Promoted | Archived
    ContentHash       BINARY(32)       NOT NULL,
    AuthorId          UNIQUEIDENTIFIER NOT NULL,
    CreatedAt         DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_WorkflowVersions_Workflow (WorkflowId, Status)
);

-- Owned by: Workflow Registry. One row per (workflow, environment); rewritten on promote/rollback.
CREATE TABLE WorkflowPromotions (
    WorkflowId        UNIQUEIDENTIFIER NOT NULL REFERENCES WorkflowDefinitions(WorkflowId),
    Environment       NVARCHAR(20)     NOT NULL,
    PromotedVersionId UNIQUEIDENTIFIER NOT NULL REFERENCES WorkflowVersions(WorkflowVersionId),
    PromotedBy        UNIQUEIDENTIFIER NOT NULL,
    PromotedAt        DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (WorkflowId, Environment)
);

-- Owned by: Web API / Run dispatch. Thin pointer row; full history lives in DTF's own instance store.
CREATE TABLE RunHistory (
    RunId             UNIQUEIDENTIFIER PRIMARY KEY,
    TenantId          UNIQUEIDENTIFIER NOT NULL,
    WorkflowVersionId UNIQUEIDENTIFIER NOT NULL REFERENCES WorkflowVersions(WorkflowVersionId),
    Status            NVARCHAR(20)     NOT NULL, -- Queued|Dispatched|Running|Paused|Retrying|Completed|Failed|Cancelled
    StartedAt         DATETIME2        NULL,
    CompletedAt       DATETIME2        NULL,
    INDEX IX_RunHistory_Tenant_Status (TenantId, Status)
);

-- Owned by: Approvals / HITL service
CREATE TABLE ApprovalTasks (
    ApprovalTaskId    UNIQUEIDENTIFIER PRIMARY KEY,
    RunId             UNIQUEIDENTIFIER NOT NULL REFERENCES RunHistory(RunId),
    NodeId            NVARCHAR(100)    NOT NULL,
    Status            NVARCHAR(20)     NOT NULL, -- Pending|Resolved
    AssigneeRule      NVARCHAR(200)    NOT NULL,
    SlaDeadline       DATETIME2        NOT NULL,
    ResolvedBy        UNIQUEIDENTIFIER NULL,
    Decision          NVARCHAR(20)     NULL,
    ResolvedAt        DATETIME2        NULL,
    INDEX IX_ApprovalTasks_Run (RunId),
    INDEX IX_ApprovalTasks_Pending (Status, SlaDeadline) WHERE Status = 'Pending'
);

-- Owned by: Credential Broker. Append-only; never updated, only inserted.
CREATE TABLE CredentialAuditLog (
    AuditId       UNIQUEIDENTIFIER PRIMARY KEY,
    RunId         UNIQUEIDENTIFIER NOT NULL,
    TargetType    NVARCHAR(50)     NOT NULL,
    Decision      NVARCHAR(10)     NOT NULL, -- Allow|Deny
    Reason        NVARCHAR(200)    NULL,
    IssuedAt      DATETIME2        NULL,
    ExpiresAt     DATETIME2        NULL,
    RevokedAt     DATETIME2        NULL,
    INDEX IX_CredentialAuditLog_Run (RunId)
);
```

### Checklist

**Design & build**
- [ ] Every table above carries `TenantId` (directly or via its parent `RunId`/`WorkflowId`) so the Multi-Tenancy library's global query filters apply uniformly
- [ ] `WorkflowVersions.GraphDocument` writes are append-only past Draft — enforced by an application-layer guard, mirrored by a database trigger as a backstop
- [ ] `CredentialAuditLog` is insert-only — no application role has UPDATE/DELETE grants on this table, enforced at the database permission level, not just by convention
- [ ] Retention/archiving job moves `RunHistory` and DTF instance-store rows older than the tenant's configured retention window to cold storage

**Security**
- [ ] `CredentialAuditLog` and any column holding redacted-but-still-sensitive metadata encrypted at rest (Always Encrypted or TDE, per column sensitivity)
- [ ] Database roles scoped per service — the Approvals service's connection string has no grants on `WorkflowVersions`, and vice versa, mirroring the "one owning service per table" principle above

**Testing**
- [ ] Migration tests run against a representative data volume, not an empty database, before any schema change ships
- [ ] Index usage verified against the actual query patterns in `IWorkflowRunReader`/`IApprovalTaskQuery` — an index nobody's query plan uses is a maintenance cost with no benefit

---

## 15. Projects Service

### Responsibility
A grouping context above workflows, runs, queues, and assets — the UI-facing unit everything else
scopes to, the same role UiPath's "Folder" plays. Owns `projects.Projects` and
`projects.ProjectMembers` only; it does not own workflows, runs, queues, or assets themselves —
those remain owned by their existing services and merely carry an optional `ProjectId` pointer
added by an additive migration (§15 DDL note below). Tenant isolation (§12) sits above projects.

**Project membership is enforced (amended 2026-11-13, `build-admin-users`, owner decision 2026-11-12).** A caller may reach a project, and anything in it, only as a member or as a tenant Admin (`personas.manage`). `IProjectAccessPolicy` is the only implementation of that check, used by the Gateway, the Registry and the Approvals API. A resource in a project the caller cannot reach is indistinguishable from a missing one (same status and body). Lists are filtered server-side. Membership writes, update, archive and restore (`IProjectService.RestoreAsync`) require `projects.manage` and Admin or owner of the project. Creation makes the creator a Project Owner member. Member personas are limited to Project Owner, Author, Approver and Viewer. Resources with no project are not restricted (owner, 2026-11-13).

### SOLID application
- **SRP** — `IProjectService` (CRUD on the project itself) is separate from `IProjectMembershipService`
  (who belongs to it, with what persona) — a caller that only lists projects for a picker never links
  against membership-management capability.
- **OCP** — new project-scoped resource types (a future "Project Dashboard" widget, say) register
  against the project by `ProjectId` alone; this service never grows a new method per consumer.
- **LSP** — "no project" (`ProjectId == null`) and "a specific project" are both valid, uniformly
  handled values everywhere a `ProjectId?` is accepted — never a special-cased null check scattered
  per caller.
- **ISP** — read (`IProjectReader`, used by every other service's scoping query) is separate from
  write (`IProjectService`, used only by the Console's project-management module; it now has three
  methods, create, archive and update, amended 2026-11-07).
- **DIP** — every other service depends on `IProjectReader` to validate a `ProjectId` belongs to the
  caller's tenant before accepting it as a scope filter; none of them re-implements that check.

### Core contracts

```csharp
/// <summary>Read-only project lookups — the seam every other scoped service depends on.</summary>
public interface IProjectReader
{
    /// <remarks>
    /// Steps:
    /// 1. Look up the project by id.
    /// 2. Return null if it doesn't exist OR belongs to a different
    ///    tenant than the caller's current TenantContext — the two
    ///    cases are indistinguishable to the caller, by design, so a
    ///    cross-tenant project id can never be used to probe existence.
    /// </remarks>
    Task<ProjectSummary?> FindAsync(Guid projectId);

    Task<IReadOnlyList<ProjectSummary>> ListForTenantAsync();
}

/// <summary>Project lifecycle management — Console's project-management module only.</summary>
public interface IProjectService
{
    /// <remarks>Corrected 2026-10-02 (post-completion escalation E1, Architect Luke Cage +
    /// security reviewer Blade): the original draft left both methods on this interface
    /// ungated, reasoning that endpoint authorization belongs to the hosting *.Api layer — but
    /// that makes this library-only chunk a confused deputy the moment any host forgets to gate
    /// it, and every other Tier 4 write surface (IAssetWriter, IQueueWriter/IQueueConsumer,
    /// IPersonaAssignmentService) already enforces its own permission check at this layer, not
    /// just the host's. Both methods now require projects.manage, checked through
    /// IPermissionChecker, for consistency and defense in depth — this is not deferred to a
    /// future chunk remembering to add it.</remarks>
    Task<Guid> CreateAsync(string name, string? description);

    /// <remarks>Archiving is soft — ProjectId references on workflows/queues/assets are never
    /// cascaded or nulled; an archived project's resources stay queryable, just hidden from the
    /// default "active projects" list. Requires projects.manage, checked through
    /// IPermissionChecker, same as CreateAsync.</remarks>
    Task ArchiveAsync(Guid projectId);

    /// <remarks>Amended 2026-11-07 (ratifies code added 2026-11-01, the Edit Project gap): renames a
    /// project and/or replaces its description in place; before this there was no update path at
    /// any layer, so a typo meant archiving and re-creating. Requires projects.manage through
    /// IPermissionChecker, the same gate as CreateAsync and ArchiveAsync.
    ///
    /// Steps:
    /// 1. Reject the caller unless they hold projects.manage in their own ambient tenant
    ///    (ProjectAuthorizationException), before looking the project up.
    /// 2. Resolve projectId within the ambient tenant only; a missing project and another
    ///    tenant's project are indistinguishable (ProjectNotFoundException).
    /// 3. Reject a blank name; update name and description in place.
    /// 4. A name already used by a different project in the tenant is refused
    ///    (ProjectNameAlreadyExistsException), backed by the real UQ_Projects_Tenant_Name
    ///    constraint, exactly as CreateAsync relies on it.</remarks>
    Task UpdateAsync(Guid projectId, string name, string? description);
}

/// <summary>Project membership, scoped by persona (see §18) rather than a project-local role.</summary>
public interface IProjectMembershipService
{
    Task AddMemberAsync(Guid projectId, Guid userId, Guid personaRoleId);

    Task RemoveMemberAsync(Guid projectId, Guid userId);

    Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId);
}
```

### Checklist

**Design & build**
- [ ] `registry.WorkflowDefinitions` — an existing, `Approved` table — gains `ProjectId` via an
      additive, nullable-FK `ALTER TABLE ... ADD` only, never a drop/recreate. `queues.WorkQueues`
      and `assets.Assets` carry `ProjectId` inline from their own brand-new `CREATE TABLE`
      statements (owned by `build-queues-service`/`build-assets-service` respectively) — this
      chunk never alters either, since neither exists yet when this chunk's migration applies
- [ ] Deleting a project is never exposed — only archive; nothing in this platform hard-deletes a
      row another service's history references
- [ ] `IProjectReader.FindAsync` is the only accepted way for another service to validate a
      `ProjectId` — no service queries `projects.Projects` directly via its own EF model

**Security**
- [ ] Cross-tenant project id probing returns an identical "not found" whether the project doesn't
      exist or belongs to another tenant (see contract remarks above) — never a distinguishable 403
- [ ] `IProjectService.CreateAsync`/`ArchiveAsync` **and** `IProjectMembershipService` writes all
      require the caller to hold `projects.manage` (§18), checked through `IPermissionChecker` at
      this layer — not deferred to the hosting `*.Api` project (corrected 2026-10-02, escalation E1)
- [ ] `projects.ProjectMembers.UserId` is tenant-contained — `(TenantId, UserId)` FKs the composite
      `tenancy.TenantUsers(TenantId, UserId)`, not the global `tenancy.Users` alone, so a caller
      cannot grant membership to a user who doesn't actually belong to that tenant (corrected
      2026-10-02, escalation E2); the store's own write additionally verifies the target project
      belongs to the same tenant before writing — the FK alone cannot express that second check

**Testing**
- [ ] Isolation test: tenant A can never `FindAsync` tenant B's project id, confirmed by assertion,
      not by absence of a failing test
- [ ] Archiving a project does not orphan or cascade-delete any workflow/queue/asset row referencing it
- [ ] A real unauthorized-caller test confirms `CreateAsync`/`ArchiveAsync` are rejected server-side
      when the caller lacks `projects.manage` — not just `IProjectMembershipService`'s writes
- [ ] A real cross-tenant test confirms a membership write targeting a user from a different tenant
      than the project is rejected, not just a user who doesn't exist at all

---

## 16. Work Queues Service

### Responsibility
Transactional work-item queues — UiPath's "Queues" concept — as a distinct execution paradigm
alongside this platform's own cyclic-graph workflows: a queue holds discrete units of work a
consumer (an agent session, or any external worker) claims one at a time, processes, and reports a
terminal outcome for, with automatic retry up to a configured ceiling. This is additive scope, not a
replacement for graph-based execution — a workflow node can both read from and write to a queue
(e.g. `toolkit.http` fetches a batch and fans it into a queue; a separate node drains it), but the
queue itself has no graph, no nodes, and no DTF orchestration behind it.

### SOLID application
- **SRP** — `IQueueWriter` (add items) is separate from `IQueueConsumer` (claim/complete/fail an
  item) is separate from `IQueueMaintenanceService` (the abandoned-item sweep) — three different
  callers (a workflow node, an external worker, a background job) each depend on exactly one.
- **OCP** — a new claim strategy (priority-weighted vs. strict FIFO) implements `IQueueClaimStrategy`
  without touching `IQueueConsumer`'s contract. **Corrected 2026-10-02** (`build-queues-service`
  pre-start, Architect Nightcrawler): `queues.WorkQueues` has no column to persist a per-queue
  strategy choice, and `IX_QueueItems_Claimable` supports only priority-then-`CreatedAt` ordering —
  the data model doesn't yet support "selected per queue at creation time." One
  `IQueueClaimStrategy` implementation (priority, then `CreatedAt`) applies platform-wide for now;
  the seam exists so a second implementation and a per-queue selector column can be added later
  without touching `IQueueConsumer`, not so one is expected at first build.
- **LSP** — every `IQueueClaimStrategy` returns the same `QueueItem?` shape (null meaning "nothing
  claimable right now," never an exception for the empty-queue case).
- **ISP** — `IQueueConsumer.ClaimNextAsync`/`CompleteAsync`/`FailAsync` is the entire surface a
  worker needs; it never pulls in `IQueueWriter`'s add-item capability.
- **DIP** — the claim/complete path depends on `IQueueClaimStrategy` and the conditional-update
  persistence abstraction, never a hardcoded `ORDER BY`/`UPDATE` inline in the service.

**Retry history (amended 2026-11-07, owner decision).** "Retry history" means the item's current
`RetryCount` plus its last `ExceptionMessage`, as `queues.QueueItems` already stores them. There is no
per-attempt history table for now; the Console must not imply one. A per-attempt table would be a new
chunk proposal, not something to add inside the re-queue work. Note for readers of
`ref.QueueItemStatusCodes`: the stale-claim sweep retries an item whose claim went stale (its worker
stopped or crashed) while it has retries left: back to `New`, claim cleared, "worker stopped" as the
last error. Once retries run out it writes `Abandoned` instead of `Failed`, so a crashed worker is
distinguishable from a real processing failure (owner decisions 2026-11-07 and 2026-11-08, "option
B"; delivered by `build-queue-operations`, migration 0032). `Failed` and `Abandoned` items qualify
for manual re-queue.

### Core contracts

```csharp
/// <summary>Adds work items to a queue. Called by workflow nodes and external producers.</summary>
public interface IQueueWriter
{
    /// <remarks>
    /// Steps:
    /// 1. If Reference is provided, this is an insert-first idempotent
    ///    add: a filtered unique index on (QueueId, Reference) WHERE
    ///    Reference IS NOT NULL makes a retried add with the same
    ///    Reference a no-op (return the existing
    ///    ItemId), the same insert-first pattern already proven in
    ///    IApprovalTaskService.CreateAsync and the Gateway's run-start
    ///    idempotency key.
    /// 2. New items start in QueueItemStatus.New, never any other status.
    /// </remarks>
    Task<Guid> AddItemAsync(Guid queueId, string specificContentJson, string? reference, int priority, DateTime? dueDate);
}

/// <summary>Claims, completes, or fails items. Called by whatever is consuming the queue.</summary>
public interface IQueueConsumer
{
    /// <remarks>
    /// Steps:
    /// 1. Claim exactly one item via a single conditional UPDATE
    ///    (WHERE Status = 'New' AND QueueId = @queueId, ordered by the
    ///    configured IQueueClaimStrategy, TOP(1), OUTPUT the claimed
    ///    row) — never read-then-write; two concurrent consumers racing
    ///    for the same item must never both succeed, the identical
    ///    reasoning already proven in IApprovalTaskService.ResolveAsync.
    /// 2. Stamp ProcessedByConsumerId and StartedAt atomically with the
    ///    claim, in the same statement.
    /// 3. queues.QueueItems carries no TenantId of its own (§5.1's 3NF
    ///    argument — it would be functionally dependent on QueueId,
    ///    duplicating a value reachable through the parent row). Because
    ///    this UPDATE is necessarily raw SQL (no ORM can express an
    ///    UPDATE...TOP(1)...ORDER BY...OUTPUT in one statement), it
    ///    bypasses the Multi-Tenancy library's EF query filters entirely
    ///    — the WHERE clause must itself join queues.WorkQueues and
    ///    require WorkQueues.TenantId = the caller's tenant, the same
    ///    through-the-tenant-filtered-parent pattern build-approvals-hitl
    ///    already proved for hitl.ApprovalTasks (EfApprovalTaskStore).
    /// </remarks>
    Task<QueueItem?> ClaimNextAsync(Guid queueId, Guid consumerId, Guid tenantId);

    /// <remarks>Conditional update WHERE Status = 'InProgress' AND
    /// ProcessedByConsumerId = @consumerId — a consumer can only complete
    /// or fail the specific item it claimed, never another consumer's.</remarks>
    Task CompleteAsync(Guid itemId, Guid consumerId, string? outputJson);

    /// <remarks>On failure, increments RetryCount; if it has not reached
    /// the queue's configured MaxRetries, resets Status to New (eligible
    /// to be claimed again) rather than Failed.</remarks>
    Task FailAsync(Guid itemId, Guid consumerId, string exceptionMessage);
}

/// <summary>
/// Queue lifecycle management and listing for the Console's Queues module. Amended 2026-11-07
/// (ratifies code added 2026-10-29): §16 originally had no way to create a queue or to list queues
/// and items for a management UI. Additive; it does not change IQueueWriter or IQueueConsumer.
/// </summary>
public interface IWorkQueueManagementService
{
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller unless they hold queues.manage in their own ambient tenant.
    /// 2. If projectId is given, validate it through IProjectReader (§15); a missing project and
    ///    another tenant's project get the same 404.
    /// 3. Insert a queues.WorkQueues row for the ambient tenant. A duplicate name in the tenant is
    ///    a 409 (insert-first, catching the unique-index violation on UQ_WorkQueues_Tenant_Name).
    /// 4. Return the new queue's id.
    /// </remarks>
    Task<Guid> CreateQueueAsync(string name, int maxRetries, Guid? projectId);

    /// <remarks>Lists the tenant's queues, each with a live per-status item count. Read-only and not
    /// gated by queues.manage ("reads are open, writes are gated", as for Projects). With projectId
    /// the list is that project's queues only; with null it is every queue in the tenant, an explicit
    /// "All projects" query and never a client-side merge.</remarks>
    Task<IReadOnlyList<WorkQueueSummary>> ListQueuesAsync(Guid? projectId = null);

    /// <remarks>Lists one queue's items, newest first, paged. The queue must belong to the ambient
    /// tenant or QueueNotFoundException is thrown, so a wrong-tenant queue and a missing one are
    /// indistinguishable. Each item carries its current RetryCount and ExceptionMessage, which is all
    /// the "retry history" there is (see below).</remarks>
    Task<IReadOnlyList<QueueItemSummary>> ListItemsAsync(Guid queueId, int page, int pageSize);

    /// <remarks>
    /// Amended 2026-11-07 (owner decision, §23 defaults); delivered by `build-queue-operations`.
    /// Manual re-queue: puts one stuck item back in the queue. A given queueId must match the item's
    /// queue, or the item is not found.
    ///
    /// Steps:
    /// 1. Reject the caller unless they hold queues.manage in their own ambient tenant, before any
    ///    lookup.
    /// 2. In one conditional UPDATE that joins queues.WorkQueues and requires its TenantId to equal
    ///    the caller's (the same through-the-parent tenant check as ClaimNextAsync), move the item
    ///    from Failed or Abandoned to New. Any other status is refused (a conflict, 409) and nothing
    ///    changes. An unknown item and another tenant's item are both not found, indistinguishably.
    /// 3. In that same statement reset RetryCount to 0 and clear ProcessedByConsumerId, StartedAt and
    ///    EndedAt, so the item is claimable again by ClaimNextAsync under the normal ceiling. Keep
    ///    ExceptionMessage (owner decision 2026-11-07), so the last failure stays visible until the next
    ///    attempt replaces it.
    /// 4. Never re-queues Successful, InProgress or New items.
    /// </remarks>
    Task RequeueItemAsync(Guid itemId);
}

/// <summary>Background sweep recovering items stuck InProgress past a stale threshold.</summary>
public interface IQueueMaintenanceService
{
    /// <remarks>Mirrors the SLA monitor pattern from Approvals/HITL: driven
    /// by an injected clock abstraction so it is testable without real
    /// elapsed time. An item InProgress longer than the threshold is
    /// treated as an abandoned consumer (crashed/killed): RetryCount + 1. With
    /// retries left it goes back to New, claim and times cleared, "worker
    /// stopped" as the last error. With retries used up it is written Abandoned
    /// (EndedAt = now), keeping ProcessedByConsumerId/StartedAt so a late
    /// Complete/Fail from the dead worker is refused, and waits for a manual
    /// RequeueItemAsync. (Owner decision 2026-11-08, option B.)</remarks>
    Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold);
}
```

### Checklist

**Design & build**
- [ ] `ClaimNextAsync` is a single atomic statement — no implementation may read candidate rows
      then issue a separate UPDATE
- [ ] `MaxRetries` is enforced in `FailAsync` itself, not left to the caller to check and re-add manually
- [ ] `queues.WorkQueues` carries `TenantId` (mandatory) and `ProjectId` (§15, optional); `queues.QueueItems`
      carries neither directly — correct per §5.1's 3NF argument, not an omission; every item-level
      query reaches tenant/project scope through its parent `WorkQueues` row, never a cached copy
- [ ] New migration script (schema + both tables + the filtered unique index + `ref.QueueItemStatusCodes`
      seed + `app_role` grant) is this chunk's own deliverable — it is not created by any other chunk

**Security**
- [ ] A consumer can only complete/fail the specific item it holds the current claim on — enforced
      by the conditional update's `ProcessedByConsumerId` predicate, not by trusting the caller's
      self-reported item id alone
- [ ] `ClaimNextAsync`'s raw-SQL UPDATE joins `queues.WorkQueues` and requires its `TenantId` match
      the caller's — this is the one write path in this chunk that bypasses the Multi-Tenancy
      library's EF query filters by necessity, so the tenant check must be written into the SQL
      itself, not assumed from a filter that doesn't apply here
- [ ] Amended 2026-11-07: `IWorkQueueManagementService.CreateQueueAsync` and `RequeueItemAsync` require
      `queues.manage` the same way, and a `ProjectId` on create is validated through `IProjectReader`
- [ ] `IQueueWriter`/`IQueueConsumer` mutations require `queues.manage`, checked through
      `IPermissionChecker` (§18) — code against that interface's signature now; do not block
      starting on that sibling chunk's own completion

**Testing**
- [ ] Concurrency test: N consumers racing `ClaimNextAsync` against a queue with fewer than N items
      — every item claimed exactly once, zero double-claims
- [ ] Cross-tenant test: tenant B's `ClaimNextAsync` call against tenant A's queue id claims nothing
      — proven by assertion, the identical isolation proof `build-approvals-hitl` already gave for
      `hitl.ApprovalTasks`
- [ ] `IQueueMaintenanceService` tested with a fake clock, not real elapsed time, mirroring the SLA
      monitor's own test discipline
- [ ] Idempotent-add test: two `AddItemAsync` calls with the same `Reference` return the same `ItemId`
      and create exactly one row

---

## 17. Assets Service

### Responsibility
Typed, named configuration values a workflow or UI can look up by name — UiPath's "Assets" —
scoped to a tenant and optionally a project, with project-level values overriding tenant-level
defaults of the same name. Non-secret types (`Text`/`Integer`/`Bool`/`Json`) are owned and stored
here directly. The `Credential` type is a pointer only: this service never stores, returns, or
logs a secret value itself — it stores the `(TargetType, ScopeName)` pair the real
`CredentialScope` value object (§11) requires and delegates every actual retrieval to the
existing Credential Broker, preserving that component's sole-secrets-store role rather than
standing up a second one.

**Corrected 2026-10-02** (found during `build-assets-service` pre-start review, Architect Moon
Knight): the Broker's shipped `CredentialScope` is a required `(TargetType, ScopeName)` pair, not
a single name — a one-string pointer cannot construct one. There is also no tenant-level "scope
catalog" to validate a pointer against at write time: `registry.CredentialScopeDeclarations` is
keyed per `(WorkflowVersionId, TargetType, ScopeName)`, so authorization is necessarily evaluated
by the Broker's own `IPolicyEvaluator` at request time, against the *calling run's* workflow
version — not something this service can or should pre-validate when an asset is created. This
service depends on `ICredentialBroker` the same way Agent Runtime does: its own
`ICredentialBrokerClient` + local mirror types over HTTP (never a direct in-process reference to
the Broker's assembly, per §11's "never co-located" deployment rule) — architect.md 6a's
real-implementation test is a real integration test against an actually-running Broker process
through that client, the same proof Agent Runtime's own chunk already gave.

### SOLID application
- **SRP** — `IAssetReader` (runtime lookup) is separate from `IAssetWriter` (management) — a
  workflow node resolving an asset at execution time never links against create/update/delete
  capability.
- **OCP** — a new asset type is added as a new `AssetType` enum member plus a new typed getter on
  `IAssetReader`; existing getters and their callers are unaffected.
- **LSP** — every typed getter (`GetTextAsync`, `GetIntegerAsync`, ...) throws the same
  `AssetTypeMismatchException` shape when the stored type doesn't match what was asked for — never
  a silent null or a type-specific exception per getter.
- **ISP** — `IAssetReader` (read) and `IAssetWriter` (write) are separate interfaces; a component
  reading `Credential`-type assets (via `GetCredentialAsync`) never needs to see the raw value
  because the return type is this chunk's own mirror `CredentialLease` type, not a string.
- **DIP** — `GetCredentialAsync` depends on this chunk's own `ICredentialBrokerClient` (an HTTP
  port, mirroring Agent Runtime's — see the correction above); this service has no direct
  Vault/CyberArk client of its own, and no in-process reference to the Broker's assembly either.

### Core contracts

```csharp
/// <summary>Runtime asset lookup. The only asset capability a workflow node depends on.</summary>
public interface IAssetReader
{
    /// <remarks>
    /// Steps:
    /// 1. Look up by (TenantId, ProjectId, Name) first; if ProjectId was
    ///    supplied and no project-level row exists, fall back to
    ///    (TenantId, ProjectId = null, Name) — the tenant-level default.
    /// 2. If no row exists at either scope, throw AssetNotFoundException
    ///    — never return a default value silently.
    /// 3. If the row's AssetType doesn't match the requested getter,
    ///    throw AssetTypeMismatchException naming both the stored and
    ///    requested type.
    /// </remarks>
    Task<string> GetTextAsync(string name, Guid? projectId);
    Task<long> GetIntegerAsync(string name, Guid? projectId);
    Task<bool> GetBoolAsync(string name, Guid? projectId);
    Task<JsonDocument> GetJsonAsync(string name, Guid? projectId);

    /// <remarks>Builds a CredentialScope from this asset's stored
    /// (TargetType, ScopeName) pair and delegates entirely to
    /// ICredentialBrokerClient.RequestAsync — this method itself never
    /// touches a secret value, and never validates the pair against any
    /// catalog of its own: whether the pair is actually authorized for
    /// runId's workflow version is the Broker's own IPolicyEvaluator's
    /// call to make, at request time, not this service's.</remarks>
    Task<CredentialLease> GetCredentialAsync(string name, Guid? projectId, Guid runId);
}

/// <summary>
/// Asset listing for the Console's Assets module. Amended 2026-11-07 (ratifies code added
/// 2026-10-29): IAssetReader is a lookup-by-name port for workflow nodes, not a listing port, so
/// §17 never specified how a management UI lists assets. Additive; IAssetReader and IAssetWriter are
/// unchanged. Read-only and not gated by assets.manage ("reads are open, writes are gated"). It
/// never returns a credential value: a Credential row carries only its name and its
/// (TargetType, ScopeName) pointer.
/// </summary>
public interface IAssetManagementReader
{
    /// <remarks>Lists the tenant's assets, newest-updated first. With projectId the list is that
    /// project's own rows only (the Project page's Assets tab); with null it is unfiltered, tenant
    /// defaults plus every project-level override, an explicit "All projects" query. Row identity is
    /// (name, projectId), so a caller acting on a row (delete) must use the row's own projectId, not
    /// the page's.</remarks>
    Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null);
}

/// <summary>Asset management — Console's assets module only.</summary>
public interface IAssetWriter
{
    Task UpsertTextAsync(string name, Guid? projectId, string value);
    Task UpsertIntegerAsync(string name, Guid? projectId, long value);
    Task UpsertBoolAsync(string name, Guid? projectId, bool value);
    Task UpsertJsonAsync(string name, Guid? projectId, JsonDocument value);

    /// <remarks>Stores only the (TargetType, ScopeName) pair — the secret
    /// itself is never passed through this service. No catalog check is
    /// performed here (none exists to check against; see the Responsibility
    /// section's 2026-10-02 correction) — an unauthorized pointer simply
    /// Denies, fail-closed, the first time GetCredentialAsync is actually
    /// called for a real run.</remarks>
    Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName);

    Task DeleteAsync(string name, Guid? projectId);
}
```

**IAssetCreator (added 2026-11-07, `build-console-module-fixes`).** This is an additive companion to
`IAssetWriter`; the signatures of `IAssetWriter` and `IAssetManagementReader` are unchanged.
- **Members:**
  - `CreateTextAsync(name, projectId, string)`
  - `CreateIntegerAsync(name, projectId, long)`
  - `CreateBoolAsync(name, projectId, bool)`
  - `CreateJsonAsync(name, projectId, JsonDocument)`
  - `CreateCredentialPointerAsync(name, projectId, targetType, scopeName)`
- **Permission:** each member requires `assets.manage` and a project in the caller's tenant, exactly
  as `IAssetWriter` does.
- **Never overwrites:** if a row already exists at (tenant, project, name), the member throws
  `AssetAlreadyExistsException` and leaves the row untouched. The decision is atomic, made by
  `UQ_Assets_Tenant_Project_Name`, never by a prior read.
- **Editing:** `Upsert*` keeps replace semantics and is the Edit path. An edit cannot change an
  asset's name, type or scope.
- **Validation:** all writes throw `AssetInvalidInputException` for a blank name, or for a blank
  credential target or scope.
- **Gateway mapping:** authorization failure gives 403, an unknown project gives 404,
  `AssetAlreadyExistsException` gives 409, and `AssetInvalidInputException` gives 400.
- **HTTP:** `PUT /api/v1/assets` takes `createOnly` in the body to choose create or edit. It also
  returns 400 for a missing Integer or Bool, and for missing or invalid Json.

### Checklist

**Design & build**
- [ ] Project-level-overrides-tenant-level lookup order is implemented once, inside `IAssetReader`,
      not re-derived per caller
- [ ] `assets.Assets` has no column capable of holding a raw secret — the `Credential` type's only
      value columns are the `TargetType`/`ScopeName` pair, enforced by the table shape itself, not
      application discipline alone
- [ ] New migration script (schema + `Assets` table + `ref.AssetTypeCodes` seed + `app_role` grant)
      is this chunk's own deliverable — it is not created by any other chunk

**Security**
- [ ] `GetCredentialAsync`'s full call (asset lookup → Broker request) is audit-logged exactly once,
      by the Broker's own `IAuditLogger` (§11) — this service does not keep a second, parallel audit
      trail that could drift from it
- [ ] `IAssetWriter` mutations require `assets.manage`, checked through `IPermissionChecker` (§18) —
      code against that interface's signature now; do not block starting on that sibling chunk's own
      completion

**Testing**
- [ ] Override test: a project-level `Text` asset shadows a tenant-level one of the same name; a
      different project without its own override still sees the tenant-level value
- [ ] Type-mismatch test: calling `GetIntegerAsync` on a `Text`-typed asset throws
      `AssetTypeMismatchException`, never silently coerces
- [ ] `GetCredentialAsync` is covered by a real integration test against the real Credential Broker
      process through this chunk's own `ICredentialBrokerClient`, not only a fake substituted in
      test setup — per the real-implementation-testing rule (architect.md 6a)
- [ ] A real unauthorized-caller test confirms `IAssetWriter` mutations are rejected server-side
      when the caller lacks `assets.manage`

---

## 18. Identity & Access Service (Personas / RBAC)

### Responsibility
The one source of truth for "can this user do this, in this tenant" — read by every other
service's authorization filter instead of each reimplementing its own role check. Builds on the
`tenancy.Roles`/`tenancy.TenantUserRoles` tables already shipped in Tier 1 (§12's companion data
model) by adding `tenancy.Permissions` and `tenancy.RolePermissions`: a role becomes a named,
describable bundle of fine-grained permission codes — the product-facing term for this bundle is
**persona**.

**Corrected 2026-10-02** (found during `build-identity-access-service` pre-start review, Architect
Cyclops, against the real `.\SRI`/`AgentPlatformDev` database): `tenancy.Roles` was already seeded
in Tier 1 with four rows under a live `UQ_Roles_Name` constraint — `Viewer`, `Author`, `Approver`,
`Admin` — with real assignments already against them (45 `Admin`, 13 `Approver` at review time,
including the dev-seed user). The original draft of this section invented a five-name set
(Administrator/Project Owner/Developer/Approver/Viewer) that both collides with that constraint
and silently renames `Admin`, which `build-approvals-hitl` already depends on by that exact string
(historical: `ApprovalsHitlOptions.OverrideRoleName`/`EscalationRoleName` defaulted to the literal `"Admin"`; `build-membership-hardening` removed them, and Approvals now has one Admin check, the `personas.manage` permission).
**The reconciled, binding persona set reuses the four existing role names as-is and adds exactly
one new row:** `Admin`, `Author`, `Approver`, `Viewer` (unchanged, get `RolePermissions` rows
attached to their existing `RoleId`s — never re-inserted, never renamed) plus **`Project Owner`**
(new — the only plain `INSERT`, needed because project-scoped resource management has no
pre-existing role). This is a zero-blast-radius reconciliation: no existing row changes identity,
`build-approvals-hitl`'s defaults keep resolving correctly, and the 45 existing `Admin` assignments
become meaningful the moment `RolePermissions` rows exist for that role. The **last-Administrator
guard keys on the role literally named `Admin`** — not an invented "Administrator" string. (§1's
own route-guard checklist already named `viewer`/`author`/`approver`/`admin` — four names; this
service's contribution is enforcing them for real, plus the one new `Project Owner` persona for
project-scoped management.)

### SOLID application
- **SRP** — `IPersonaCatalog` (list personas and their permissions) is separate from
  `IPersonaAssignmentService` (assign/revoke a persona for a user) is separate from
  `IPermissionChecker` (the hot-path "does this caller have this permission" query every other
  service's filter calls).
- **OCP** — a new permission code is added to `ref`-style seed data and attached to a persona via
  `RolePermissions`; no code change is needed in any service that already depends on
  `IPermissionChecker` for an existing code.
- **LSP** — `IPermissionChecker.HasPermissionAsync` returns `false` for an unknown user, an unknown
  permission code, or a genuinely-denied grant alike — never an exception for any of the three,
  so every calling authorization filter can treat the result uniformly.
- **ISP** — a service that only needs to gate its own endpoints depends on `IPermissionChecker`
  alone; it never links against persona-management (`IPersonaAssignmentService`) just to ask "can
  this user do X."
- **DIP** — every `*.Api` project's authorization policies evaluate through `IPermissionChecker`;
  none of them queries `tenancy.RolePermissions` directly.

### Core contracts

```csharp
/// <summary>The hot-path check every other service's authorization filter depends on.</summary>
public interface IPermissionChecker
{
    /// <remarks>
    /// Steps:
    /// 1. Resolve the caller's assigned persona(s) for TenantId from
    ///    tenancy.TenantUserRoles.
    /// 2. Return true iff any assigned persona's RolePermissions include
    ///    the requested PermissionCode.
    /// 3. Never throws for an unknown user/code/tenant combination —
    ///    returns false, so a caller never needs a try/catch just to
    ///    gate a button or an endpoint.
    /// </remarks>
    Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode);
}

/// <summary>Read-only catalog of personas and what each one grants. Console's Personas module.</summary>
public interface IPersonaCatalog
{
    Task<IReadOnlyList<Persona>> ListPersonasAsync(Guid tenantId);
}

/// <summary>Assign or revoke a persona for a user. Every mutating call here is the highest-blast-
/// radius write in the platform's UI surface — see §1's addendum.</summary>
public interface IPersonaAssignmentService
{
    /// <remarks>Writing TenantUserRoles directly — this is additive (a
    /// user may hold more than one persona at once); it is not a
    /// single-slot "set the role" operation.</remarks>
    Task AssignAsync(Guid tenantId, Guid userId, Guid personaRoleId);

    Task RevokeAsync(Guid tenantId, Guid userId, Guid personaRoleId);

    Task<IReadOnlyList<Persona>> ListAssignedAsync(Guid tenantId, Guid userId);
}
```

### Checklist

**Design & build**
- [ ] `tenancy.Permissions`/`tenancy.RolePermissions` created and seeded in the same migration pass;
      `RolePermissions` rows attach to the existing `Admin`/`Author`/`Approver`/`Viewer` `RoleId`s
      (looked up by `Name`, never re-inserted) plus one new `INSERT` for `Project Owner` — per the
      2026-10-02 reconciliation above, not the originally-drafted five-name set
- [ ] Every other service's `*.Api` project replaces any ad hoc role check with a call through
      `IPermissionChecker` — this is a revision item against any chunk found still checking roles
      its own way, logged the same as any other cross-chunk finding, not silently patched
- [ ] `IPermissionChecker.HasPermissionAsync` is cacheable per (tenantId, userId) for the lifetime
      of a single request — it must not become an extra round-trip on every authorization check in
      a hot path, but the cache is request-scoped only, never cross-request

**Security**
- [ ] `AssignAsync`/`RevokeAsync` themselves require the caller to hold `personas.manage` —
      checked through `IPermissionChecker` itself, so persona management is self-hosting rather than
      exempt from its own model
- [ ] A user can never revoke the last `Admin`-persona assignment in a tenant that would leave it
      with zero Admins — an explicit guard keyed on the literal role name `Admin`, not an accident
      of the generic revoke path
- [ ] No endpoint anywhere computes an authorization decision from a client-supplied role/persona
      claim without re-checking `IPermissionChecker` server-side — a JWT claim is a hint for the UI,
      never the authority (same principle §1 already states for publish/approve/promote)

**Testing**
- [ ] Every seeded persona's permission set is asserted explicitly in a test, not just "it exists" —
      a regression that silently drops a permission from a persona must fail a test, not ship unnoticed
- [ ] Last-Admin guard is tested directly: revoking the sole `Admin`-persona assignment in a tenant
      is rejected; revoking one of two is allowed
- [ ] `IPermissionChecker` tested against a real `tenancy.RolePermissions` table via a real
      implementation, not only a fake substituted in test setup (architect.md 6a)

---

## 19. Platform Dashboard (Metrics Aggregation)

### Responsibility
A read-only rollup surface for the Console's new landing page (§1 addendum): run status counts,
approval SLA health, queue throughput, cost/token spend, and recorded agent sessions, each scoped
to the current tenant, and the run family additionally to an optional project (amended 2026-11-07;
see Core contracts). This is **not a new service with its own tables** — it
is a set of new controllers hosted in the already-`Approved` Web API Gateway (§3), reading across
`execution.RunHistory`, `hitl.ApprovalTasks`, `queues.QueueItems`, `observability.CostLedger`, and
Agent Runtime's session table. Adding read-only controllers to an already-approved component is the
same kind of additive change already made once for the connector-catalog endpoint in Tier 3 — it
does not reopen that chunk's verdict.

### SOLID application
- **SRP** — **Amended 2026-11-07 (owner decision, §23 defaults):** the dashboard is read through **one
  summary call**, `GetDashboardSummaryAsync`, which returns every card's data at once; the Dashboard
  page always renders every card on first paint, so a per-family call would only add round trips. The
  single-responsibility split moves inside the implementation: each metric family (runs, approvals,
  queues, cost, recorded sessions) keeps **its own private query method**, so one family's change never
  edits another's. This replaces the original five public methods (`GetRunSummaryAsync` and the
  rest).
- **OCP** — a new metric card is a new field on `DashboardSummary` plus a new private query; existing
  families and their callers are untouched.
- **LSP** — **Amended 2026-11-07:** every public method takes the caller's `TenantId` and returns an
  empty/zeroed result when nothing matches, never an exception — "nothing happened in this window" is
  an entirely ordinary outcome, not an error. The earlier text said every method also took
  `ProjectId?` and a `TimeWindow`; that contradicted the contract, which gave `ProjectId` to one
  method only, and `TimeWindow` was never defined anywhere. The ratified shapes are in Core contracts.
- **ISP** — N/A beyond the split above; there is no broader capability to over-expose here since every
  method is read-only by construction.
- **DIP** — **Amended 2026-11-07 (owner decision, §23 defaults), recorded exception:** no per-component
  read abstraction exists for cross-schema aggregates (for example `IWorkflowRunReader` has only a
  single get and a paged list, and there is no aggregate reader for queues, cost or sessions), so
  `IPlatformMetricsService`'s implementation may issue **read-only, tenant-scoped SQL** across
  `execution`, `hitl`, `queues`, `observability` and `security` itself. The exception is guarded by
  tests (see the checklist), not by a comment. Adding a per-component aggregate reader later is
  allowed and would remove the exception; it is not required now.

### Core contracts

```csharp
/// <summary>Read-only cross-schema rollups for the Console's dashboard. Never writes anything.</summary>
/// <remarks>
/// Amended 2026-11-07 (owner decision, §23 defaults; ratifies the shipped shape). The five per-family
/// public methods this section first specified are replaced by one summary call and one project call.
/// The window is a plain `DateTimeOffset windowStart` (the window is `windowStart` up to now);
/// the Gateway computes it from a `windowDays` query value clamped to 1..90, default 7. There is no
/// `TimeWindow` type.
/// </remarks>
public interface IPlatformMetricsService
{
    /// <remarks>
    /// Steps:
    /// 1. Scope every query to tenantId. RunHistory, CostLedger and SessionRecordingIndex carry the
    ///    tenant themselves or resolve it through RunHistory; ApprovalTasks and QueueItems resolve it
    ///    through their real owning parent (RunHistory, WorkQueues), never a direct TenantId column
    ///    assumption on a child table that has none (§12's known-limitation pattern).
    /// 2. When projectId is supplied, additionally scope the run family through
    ///    WorkflowDefinitions.ProjectId, after validating the project through IProjectReader for the
    ///    caller's tenant (a missing and a foreign project id get the same 404). [Confirmed by the owner 2026-11-07] Only the run family is
    ///    project-scoped; approvals, queues, cost and sessions stay tenant-wide, and the Console says
    ///    so on those cards. This resolves the earlier contradiction: ProjectId belongs to this one
    ///    contract, not to every method.
    /// 3. [Confirmed by the owner 2026-11-07] Runs. In-flight statuses (Queued, Running, Paused) are CURRENT counts at the moment of the
    ///    call, whatever the window; "Running" includes Dispatched and Retrying. Completed, Failed and
    ///    Cancelled are counted by RunHistory.CompletedAt inside the window. Success rate is
    ///    Completed / (Completed + Failed) over those terminal rows, null when the denominator is zero.
    /// 4. Approvals. Pending and breached-SLA counts (SlaDeadline passed while still Pending) are
    ///    current. Median resolution time (ResolvedAt - CreatedAt, a true median, not an average) is
    ///    over tasks resolved inside the window, null when none. Only tasks a person resolved count;
    ///    tasks closed because their run was cancelled are excluded (owner decision 2026-11-07).
    /// 5. [Confirmed by the owner 2026-11-07] Queues. New, InProgress and Abandoned item counts are
    ///    current (abandonedCount). Successful and Failed are counted by QueueItems.EndedAt inside the
    ///    window. averageProcessingSeconds covers items completed in the window. Both abandonedCount
    ///    and averageProcessingSeconds were ratified by the owner on 2026-11-07.
    /// 6. Cost. Sums observability.CostLedger rows inside the window. Token sums are 64-bit; a
    ///    32-bit SUM overflows and would fail the whole dashboard.
    /// 7. Recorded sessions. Counts security.SessionRecordingIndex rows: sessions with no EndedAt, and
    ///    sessions started inside the window. There is no per-status breakdown, because the table has
    ///    no status column. Only sessions with recording on are indexed, so this is "recorded
    ///    sessions", not total agent activity.
    /// 8. A family with no rows returns zeroes, never null or an exception.
    /// 9. RunHistory.Status is the status the Runner records as it happens (§22 durable run status),
    ///    so the counts reflect live runs without anyone opening them.
    /// </remarks>
    Task<DashboardSummary> GetDashboardSummaryAsync(Guid tenantId, Guid? projectId, DateTimeOffset windowStart);

    /// <remarks>
    /// Ratified 2026-11-07 (added in code 2026-10-30 for the Projects page's overall-metrics header).
    /// All-time rather than windowed: workflow count, run-status counts (the same RunSummary shape),
    /// asset count and queue-item status counts (the same QueueThroughputSummary shape) for one project.
    /// Every query is scoped by tenantId as well as projectId, never by projectId alone, and projectId
    /// is validated through IProjectReader first (404 for a missing or foreign id). It carries no
    /// approvals, cost or sessions; it is not a replacement for the project-scoped summary above.
    /// </remarks>
    Task<ProjectMetricsSummary> GetProjectMetricsAsync(Guid tenantId, Guid projectId);
}

/// <summary>Every dashboard card's data for one tenant in one call: Runs (RunSummary), Approvals
/// (ApprovalSlaSummary), Queues (QueueThroughputSummary), Cost (CostSummary), and the recorded-sessions
/// card (AgentActivitySummary: active count and count started in the window).</summary>
public sealed record DashboardSummary(RunSummary Runs, ApprovalSlaSummary Approvals,
    QueueThroughputSummary Queues, CostSummary Cost, AgentActivitySummary AgentActivity);
```

**Cost ledger ownership (amended 2026-11-07).** `observability.CostLedger` is written by the **LLM
Gateway** (§9) as it records each model call; the Observability library (§13) does not write it. The
dashboard only aggregates what the LLM Gateway has recorded and adds no cost-tracking logic of its own.

**Session card wording (owner decision, §23 defaults).** The card is labelled **"Recorded sessions"**
until a real agent-activity source exists, because it counts recorded sessions only. The response field
keeps its name, and the Console must not call the number "agent activity".

### Checklist

**Design & build**
- [ ] Every method is read-only — a code-review/grep check confirms zero `INSERT`/`UPDATE`/`DELETE`
      anywhere in this controller set, matching its "aggregator, not an owner" responsibility
- [ ] Amended 2026-11-07: the allowed read-only SQL (see DIP) is guarded by tests: a test that fails on
      any `INSERT`/`UPDATE`/`DELETE`/`MERGE` in the metrics service, and a two-tenant test proving each
      family counts only the caller's tenant, so the exception cannot quietly become a leak
- [ ] Amended 2026-11-07: tenant-scoped SQL that crosses schemas resolves tenant through the owning
      parent row (RunHistory, WorkQueues), as in §12, never a direct column on a child that has none
- [ ] Each summary method tolerates a window with zero matching rows and returns a
      zeroed/empty result rather than null or an exception

**Security**
- [ ] Every method requires the caller to hold at least `runs.view` (§18) in the requested tenant;
      a `ProjectId` filter additionally requires the project to resolve via `IProjectReader` (§15)
      for the caller's own tenant — the same cross-tenant-probe protection as §15's own checklist

**Testing**
- [ ] Each metric family tested with a seeded window containing a representative mix (some
      Completed, some Failed, some still Running, one Queued, one Paused, one old Running run outside
      the window) and asserted against hand-computed expected values, not just "it returns 200"
- [ ] The run family with a `ProjectId` filter tested against two projects' runs in the same
      tenant, confirming cross-project leakage is zero

---

## 20. Identity Provider Integration

### Responsibility
Authenticates people and services through a standard OIDC provider, resolves each validated token
to one platform user and tenant, and leaves every authorization decision to `IPermissionChecker`
(§18). **Decision (2026-11-03): Keycloak is the first provider; provider-specific behavior stays
behind this section's seams so it can be replaced by Entra ID, Okta, or another OIDC provider.**

OAuth2 and JWT are not the provider choice: OIDC on OAuth2 handles sign-in (Authorization Code with
PKCE for the Console, client credentials for services), and JWT is the access-token format.

This section corrects a shipped conflict with §18's rule that a claim is "never the authority": the
Gateway's four named policies currently read a JWT `role` claim, including an `Operator` role that
is not a persona, and the Registry has no role or permission check. Both move to `IPermissionChecker`.

### SOLID application
- **SRP** — token validation, identity mapping, caller resolution, service tokens, and directory
  administration are separate contracts.
- **OCP** — a new provider is added through configuration, mapping rows, and at most one new
  `IIdentityDirectory` adapter, without changing controllers or policies.
- **LSP** — every provider must yield the same `ExternalIdentity` shape, and any `IIdentityDirectory`
  must honor the same contract.
- **ISP** — request-path code depends only on `ICallerIdentityResolver`; only user-administration
  code sees `IIdentityDirectory`.
- **DIP** — Application code depends on these interfaces, and only the adapter and deployment files
  know Keycloak exists.

### Core contracts

```csharp
/// <summary>Provider-neutral facts taken from one validated token.</summary>
public sealed record ExternalIdentity(
    string Issuer,
    string Subject,
    string? Email,
    bool EmailVerified,
    string? DisplayName,
    string? ExternalTenantValue);

/// <summary>Reads configured claim names, so no other code knows what a provider calls a claim.</summary>
public interface IExternalIdentityMapper
{
    ExternalIdentity Map(ClaimsPrincipal principal);
}

/// <summary>The platform identity a request acts as.</summary>
public sealed record ResolvedCaller(Guid UserId, Guid TenantId);

public interface ICallerIdentityResolver
{
    /// <remarks>
    /// Steps:
    /// 1. Look up (Issuer, Subject) in tenancy.UserIdentities.
    /// 2. If absent, link only through a pending, unexpired tenancy.TenantInvitations row whose
    ///    email matches a verified token email; otherwise refuse.
    /// 3. Map (Issuer, ExternalTenantValue) through tenancy.TenantIdentityMappings. An unmapped
    ///    value is refused. With no value, use the user's only tenant membership; if there are
    ///    several, refuse.
    /// 4. Confirm tenancy.TenantUsers membership.
    /// 5. Return the caller; never returns a partial identity.
    /// </remarks>
    Task<ResolvedCaller?> ResolveAsync(ExternalIdentity identity, CancellationToken cancellationToken);
}

/// <summary>Obtains a client-credentials token for a platform service.</summary>
public interface IServiceTokenProvider
{
    Task<string> GetAccessTokenAsync(string audience, CancellationToken cancellationToken);
}

/// <summary>Provider administration needed by the Console. Keycloak's Admin API lives only behind this.</summary>
public interface IIdentityDirectory
{
    Task SendInvitationAsync(string email, string? displayName, CancellationToken cancellationToken);
    Task DisableUserAsync(string issuer, string subject, CancellationToken cancellationToken);
}
```

```typescript
/** The Console's only sign-in contract. The implementation uses a generic OIDC library. */
export interface IAuthClient {
  signIn(returnTo?: string): Promise<void>;
  signOut(): Promise<void>;
  restoreSession(): Promise<boolean>;
  getAccessToken(): Promise<string | null>;
}
```

`GET /api/v1/session/me` additionally returns the caller's `permissionCodes`, which drive route
guards and navigation in the Console. These remain UX only; the server re-checks every call.

### Schema additions (`tenancy`)

```sql
-- More than one row per user is deliberate: it lets old and new providers overlap during a switch.
CREATE TABLE tenancy.UserIdentities (
    Issuer    NVARCHAR(256)    NOT NULL,
    Subject   NVARCHAR(256)    NOT NULL,
    UserId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    LinkedAt  DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_UserIdentities PRIMARY KEY (Issuer, Subject)
);

CREATE TABLE tenancy.TenantIdentityMappings (
    Issuer               NVARCHAR(256)    NOT NULL,
    ExternalTenantValue  NVARCHAR(256)    NOT NULL,
    TenantId             UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    CONSTRAINT PK_TenantIdentityMappings PRIMARY KEY (Issuer, ExternalTenantValue)
);

CREATE TABLE tenancy.TenantInvitations (
    InvitationId   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId       UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Email          NVARCHAR(256)    NOT NULL,
    PersonaRoleId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    InvitedBy      UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId), -- NULL only for first-Admin bootstrap
    ExpiresAt      DATETIME2        NOT NULL,
    AcceptedAt     DATETIME2        NULL,
    INDEX IX_TenantInvitations_Email (Email, AcceptedAt)
);
```

`tenancy.Users.IdentityProviderSubject` is specified but unused by C# code today. Backfill it into
`UserIdentities`, stop reading it, and remove it in a later migration once no environment needs it.

### Decisions
- **Service callers:** a shared client-credentials token cannot carry a per-tenant claim. A fired
  trigger sends its workflow's tenant as an acting-tenant value, accepted **only** from an
  allow-listed service client. The Gateway confirms the workflow belongs to that tenant, and audit
  records name the service client. User tokens can never use this path.
- **Provisioning:** a valid token grants nothing without an accepted invitation or an existing
  membership. The first Admin of a tenant is created through an operator-run bootstrap command.
- **Revocation:** personas are checked per request, so revoking one applies immediately. Disabling a
  user in the provider stops new sign-ins, and access tokens stay short-lived (15 minutes or less).
- **New permission codes:** `workflows.view` (Admin, Project Owner, Author, Approver, Viewer),
  `workflows.author` (Admin, Project Owner, Author), `workflows.promote` (Admin, Project Owner,
  Approver). `CanReadConnectorCatalog` becomes `workflows.view`, and `CanCancelRun` (§22) becomes
  `runs.cancel`.
- **Other service callers:** the Runner's approval-task token (§22) moves to `IServiceTokenProvider`
  under the same acting-tenant rule, confirmed against the run's tenant.

### Checklist

**Design & build**
- [ ] Gateway, Registry, and Approvals API share one authentication setup driven only by configuration
- [ ] No controller reads `sub`, `role`, or a tenant claim; each per-service caller accessor is
      populated from `ResolvedCaller`
- [ ] Dev token issuer, symmetric signing key, and `PlatformRoles` are removed
- [ ] Registry ignores any client-supplied author or creator value and uses `ResolvedCaller`

**Security**
- [ ] Discovery metadata and signing keys are validated over HTTPS outside local development, along
      with issuer, audience, lifetime, and an allow-listed asymmetric algorithm
- [ ] Unlinked users, unverified emails, unmapped tenants, and non-members all fail closed
- [ ] Every sign-in denial is logged with a correlation ID and without token contents
- [ ] Console keeps access tokens in memory or an HttpOnly cookie, never `localStorage`

**Testing**
- [ ] The identity integration suite passes against a second OIDC issuer with only configuration and
      mapping rows changed
- [ ] Real `ICallerIdentityResolver` and `IPermissionChecker` implementations are exercised against
      real tables, not only fakes (architect.md 6a)
- [ ] E2E sign-in, refresh, and sign-out run against the real local Keycloak

---

## 21. Agent Catalog (Agents, Tools, Agent Hub)

### Responsibility
Owns reusable Agent and Tool definitions and their immutable versions. **Decision (2026-11-03):
Agents are first-class objects, not prompts embedded in a node.** A workflow references an agent
through an `agent.invoke` node pinned to one exact version. Today a `harness.turn` node carries only
a prompt and retry policy, and `HarnessActionNodeExecutor` always sends an empty `ToolSchemas` list.

This component owns definitions only. The Harness still runs the reasoning loop (§8), the Toolkit
still performs tool calls (§10), the LLM Gateway still routes models (§9), and the Credential Broker
still issues credentials (§11).

### SOLID application
- **SRP** — catalog definition, publishing, execution, and credential issuance stay in separate
  components.
- **OCP** — `agent.invoke` registers through Studio's node type registry and the Runner's executor
  registry, with no new switch.
- **LSP** — `harness.turn` keeps working exactly as before; existing workflows are not migrated.
- **ISP** — the Runner depends only on read contracts; authoring code depends on write contracts.
- **DIP** — the Runner, Gateway, and Registry depend on catalog interfaces, not its `DbContext`.

### Core contracts

```csharp
public interface IAgentCatalogReader
{
    /// <remarks>Returns null for a missing or other-tenant version. A published version's content
    /// never changes, so the Runner can read it safely inside a DTF activity.</remarks>
    Task<AgentVersionDefinition?> GetVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <remarks>Amended 2026-11-08 (matches the shipped code): the agent with all its versions, drafts
    /// included, or null for a missing or other-tenant agent. Each version carries its row version.
    /// Reading a draft by version id (GET agents/versions/{id}) also returns drafts today; that is
    /// left to `build-agent-invoke`, which must refuse a Draft pin at run time.</remarks>
    Task<AgentDetail?> GetAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
}

public interface IAgentCatalogWriter
{
    Task<Guid> CreateAgentAsync(CreateAgentRequest request, CancellationToken cancellationToken);
    Task<Guid> SaveDraftVersionAsync(Guid agentId, AgentDraft draft, CancellationToken cancellationToken);

    /// <remarks>
    /// Steps:
    /// 1. Require agents.publish for the validated caller.
    /// 2. Validate limits, the model alias, the tool-call caps against the tenant maximum read just before (amended 2026-11-12),
    ///    and that every tool version is Published in this tenant, not archived, and has a provider-safe name.
    /// 3. If any tool writes or needs a credential scope, refuse when the caller authored the draft,
    ///    and (amended 2026-11-08) refuse when the caller authored any pinned tool version that
    ///    writes or has a credential scope.
    /// 4. Lock the row (UPDLOCK), then compare expectedRowVersion with the row's current version;
    ///    a mismatch is a conflict (409) and nothing changes. Null or empty is refused (428), a
    ///    malformed token is refused (400). The token only ever adds a refusal; every check above
    ///    still runs.
    /// 5. Set Published; the row's content is immutable from here.
    /// </remarks>
    Task PublishVersionAsync(Guid agentVersionId, string? expectedRowVersion, CancellationToken cancellationToken);
    Task ArchiveAgentAsync(Guid agentId, CancellationToken cancellationToken);
}

public interface IToolCatalogReader
{
    Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <remarks>Amended 2026-11-08 (matches the shipped code): the tool with all its versions, or null
    /// for a missing or other-tenant tool. A Published version reports the name and description
    /// captured when it was published, never the tool's current ones.</remarks>
    Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);
}

public interface IToolCatalogWriter
{
    Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken);
    Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken);

    /// <remarks>
    /// Amended 2026-11-08 (`build-agent-catalog-hardening`).
    ///
    /// Steps:
    /// 1. Require tools.publish for the validated caller (tools.manage alone no longer publishes).
    /// 2. Lock the draft row (UPDLOCK) in the publish transaction.
    /// 3. Refuse a tool name outside ^[A-Za-z0-9_-]{1,64}$ (amended 2026-11-12). If the version writes or has
    ///    a credential scope, refuse when the caller authored it (maker-checker, same error shape as agent publish). A ReadOnly version with no credential
    ///    scope may be self-published.
    /// 4. Compare expectedRowVersion with the locked row's version: missing 428, malformed 400,
    ///    stale 409, nothing changed.
    /// 5. Capture the tool's current name and description onto the version, set Published.
    /// </remarks>
    Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <remarks>Amended 2026-11-12 (`build-agent-tool-calling`). Requires tools.manage; sets ArchivedAt if unset (idempotent); a missing or
    /// other-tenant tool is NotFound. An archived tool is refused at agent draft save, agent publish,
    /// promotion and run time.</remarks>
    Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken);
}

/// <summary>Amended 2026-11-12 (`build-agent-tool-calling`). The tenant-wide maximum for agent tool calls.</summary>
public interface ITenantAgentSettingsService
{
    /// <remarks>No row means the configured platform defaults (8 and 32 unless configured).</remarks>
    Task<AgentToolCallSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <remarks>Per response 1 to 64, per node 1 to 1000, per response not above per node; never edits a version.</remarks>
    Task<AgentToolCallSettings> SetAsync(Guid tenantId, int maxToolCallsPerResponse, int maxToolCallsPerNode, Guid actorUserId, CancellationToken cancellationToken);
}
```

### Schema (`agents`)

```sql
CREATE TABLE agents.Agents (
    AgentId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId), -- NULL = tenant-wide
    Name         NVARCHAR(200)    NOT NULL,
    Description  NVARCHAR(1000)   NULL,
    OwnerUserId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    INDEX IX_Agents_Tenant_Project (TenantId, ProjectId)
);

CREATE TABLE agents.AgentVersions (
    AgentVersionId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    [RowVersion]        ROWVERSION       NOT NULL, -- added 2026-11-08: the publish concurrency token
    AgentId             UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Agents(AgentId),
    VersionNumber       INT              NOT NULL,
    Status              NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    SystemInstructions  NVARCHAR(MAX)    NOT NULL,
    ModelAlias          NVARCHAR(100)    NULL, -- NULL = the tenant's default route
    MaxIterations       INT              NOT NULL,
    MaxContextTokens    INT              NOT NULL,
    MaxToolCallsPerResponse INT          NOT NULL DEFAULT 8  CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64),  -- 0038
    MaxToolCallsPerNode     INT          NOT NULL DEFAULT 32 CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000),    -- 0038; per response <= per node
    AuthoredBy          UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    PublishedBy         UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    CreatedAt           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt         DATETIME2        NULL,
    CONSTRAINT UQ_AgentVersions_Number UNIQUE (AgentId, VersionNumber)
);

CREATE TABLE agents.Tools (
    ToolId       UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name         NVARCHAR(100)    NOT NULL, -- the name the model sees
    Description  NVARCHAR(1000)   NOT NULL,
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    CONSTRAINT UQ_Tools_Tenant_Name UNIQUE (TenantId, Name)
);

CREATE TABLE agents.ToolVersions (
    ToolVersionId         UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ToolId                UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Tools(ToolId),
    VersionNumber         INT              NOT NULL,
    Status                NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    ConnectorType         NVARCHAR(100)    NOT NULL, -- validated against connectors.ConnectorRegistry
    OperationConfigJson   NVARCHAR(MAX)    NOT NULL,
    InputSchemaJson       NVARCHAR(MAX)    NOT NULL,
    SideEffect            NVARCHAR(20)     NOT NULL CHECK (SideEffect IN ('ReadOnly', 'Write')),
    CredentialTargetType  NVARCHAR(50)     NULL, -- a pointer only, never a secret
    CredentialScopeName   NVARCHAR(100)    NULL,
    AuthoredBy            UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    [RowVersion]               ROWVERSION     NOT NULL,  -- added 2026-11-08: the publish concurrency token
    CapturedToolName           NVARCHAR(100)  NULL,      -- added 2026-11-08: set at publish, what the model sees
    CapturedToolDescription    NVARCHAR(1000) NULL,      -- added 2026-11-08: set at publish; Published rows require both
    CreatedAt             DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt           DATETIME2        NULL,
    CONSTRAINT UQ_ToolVersions_Number UNIQUE (ToolId, VersionNumber)
);

CREATE TABLE agents.AgentVersionTools (
    AgentVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES agents.AgentVersions(AgentVersionId),
    ToolVersionId   UNIQUEIDENTIFIER NOT NULL REFERENCES agents.ToolVersions(ToolVersionId),
    CONSTRAINT PK_AgentVersionTools PRIMARY KEY (AgentVersionId, ToolVersionId)
);

-- 0038: one optional row per tenant; NO ROW means the platform defaults (8 and 32), applied in code.
CREATE TABLE agents.TenantAgentSettings (
    TenantId                UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TenantAgentSettings PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    MaxToolCallsPerResponse INT              NOT NULL CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64),
    MaxToolCallsPerNode     INT              NOT NULL CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000),
    UpdatedAt               DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedByUserId         UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    CONSTRAINT CK_TenantAgentSettings_Order CHECK (MaxToolCallsPerResponse <= MaxToolCallsPerNode)
);
```

### Decisions
- **Pinning:** `agent.invoke` stores `AgentId` and `AgentVersionId`. There is no "latest" at run
  time, so editing an agent never changes a promoted workflow and DTF replay stays deterministic.
- **Maker-checker:** an agent version with any `Write` tool or credential scope cannot be published
  by its author. Read-only, no-credential versions may be self-published.
- **Tool maker-checker (2026-11-08):** publishing a tool version needs `tools.publish`. The author of
  a tool version that is `Write` or has a credential scope cannot publish it; a ReadOnly version with
  no credential scope may be self-published. The check repeats in the publish transaction under the
  row lock, and a database trigger repeats it for anything that bypasses the service.
- **Publisher-authored tools (2026-11-08):** an agent publish is also refused when the publisher
  authored any pinned tool version that writes or has a credential scope, checked under the same lock.
- **Publish concurrency token (2026-11-08):** `AgentVersions` and `ToolVersions` carry a SQL
  `rowversion`. The version read returns it as an `ETag` header and a body field, and both publish
  routes require it as `If-Match`: missing is 428, malformed is 400, stale is 409 with nothing
  changed. It is compared inside the transaction after the server's own lock, so it can only add a
  refusal and never skips a check. A reviewer therefore publishes exactly what was reviewed.
- **Captured tool identity (2026-11-08):** the tool name and description the model sees are copied
  onto the `ToolVersions` row in the publish transaction (`CapturedToolName`,
  `CapturedToolDescription`). Later edits to `agents.Tools` cannot change a published version. A
  Draft carries NULL, a Published row must carry both, and the immutability trigger freezes them.
- **Drafts and invoke (2026-11-08):** `GET agents/versions/{id}` still returns drafts of the caller's
  tenant. `build-agent-invoke` must refuse a Draft pin when it loads a definition at run time.
- **Promotion gate:** a workflow version can only be promoted if every pinned version is `Published`
  and every tool credential scope is declared in `registry.CredentialScopeDeclarations`, so the
  Credential Broker's existing per-run check still decides access.
- **Models:** the alias is a logical name such as `standard` or `high-accuracy`, resolved by LLM
  Gateway routing. Provider keys and real model IDs never appear in an agent definition.
- **Permissions:** `agents.view` (all personas), `agents.manage` (Admin, Project Owner, Author),
  `agents.publish` (Admin, Project Owner, Approver), `tools.manage` (Admin, Project Owner, Author),
  `tools.publish` (Admin, Project Owner, Approver; added 2026-11-08, migration `0034`).
- **Message roles:** Amended 2026-11-12 (`build-agent-tool-calling`). an agent run sends system instructions only in the `system` role, the task input in `user`,
  the model's tool calls on `assistant` messages, and every tool result as a `tool` message answering its call id. A tool result is data and is
  never placed in the system role or concatenated into a user string (§8, §9). Provider adapters own the native shapes.
- **Tool-call caps and the tenant maximum:** Amended 2026-11-12 (`build-agent-tool-calling`); migration `0038`. every agent version carries
  `MaxToolCallsPerResponse` (1 to 64; default 8) and `MaxToolCallsPerNode` (1 to 1000; default 32; per response never above per node), replacing
  the fixed 8 and 32. A draft save fills an omitted cap with the platform default (configuration `AgentCatalog:DefaultMaxToolCallsPerResponse` and
  `...PerNode`) lowered to the tenant maximum. `agents.TenantAgentSettings` holds one optional row per tenant with the tenant maximum; **no row means
  the platform defaults, which then ARE the tenant maximum**, so a version above 8 or 32 needs the tenant to raise it first. Both caps are validated against
  the tenant maximum on draft save and again on publish (a draft saved under a higher maximum is refused after the tenant lowers it, and stays a Draft).
  Publish is the snapshot: the immutability trigger freezes both columns, so a pinned version's caps never change. The Runner enforces
  **min(version cap, the tenant's current maximum)** inside the activity; lowering the maximum tightens every later run and never edits a version, and a newer
  version with different caps never changes a run pinned to an older one.
  `GET` and `PUT /api/v1/agents/settings` read and change the maximum (body and response: `maxToolCallsPerResponse`, `maxToolCallsPerNode`; the response also
  has `isPlatformDefault`, the platform defaults, `updatedAt` and `updatedByUserId`). They need `agents.manage` AND a tenant administrator (the rule of the
  tenant LLM settings; Project Owner and Author hold `agents.manage` and are refused); the tenant and actor come from the validated token only. The draft body
  and the version DTOs carry `maxToolCallsPerResponse` and `maxToolCallsPerNode`.
- **Cross-project agent pins:** Amended 2026-11-12 (`build-agent-tool-calling`). a workflow may pin an agent version from another project in the same tenant, and that stays allowed. The pin is
  checked by tenant only (the version must be Published, belong to the named agent, and its agent must not be archived); the project of the agent and the
  project of the workflow are not compared. A tool scoped to another project still cannot be added to an agent of a different project, and nothing crosses a tenant.
- **Archived tools:** Amended 2026-11-12 (`build-agent-tool-calling`). `POST /api/v1/tools/{toolId}/archive` (`tools.manage`, idempotent, 204; a missing or other-tenant tool is the same 404;
  `IToolCatalogWriter.ArchiveToolAsync`) sets `agents.Tools.ArchivedAt`. An archived tool disappears from lists and is refused when added to an agent draft, at agent
  publish (a tool archived after the draft was saved), at the promotion gate (`TOOL_ARCHIVED`), and at run time by the pinned-agent loader (a Validation failure before
  any model call). Nothing is deleted and published versions stay readable.
- **Tool-name pattern:** Amended 2026-11-12 (`build-agent-tool-calling`). Anthropic and OpenAI accept only names matching `^[A-Za-z0-9_-]{1,64}$`, while the catalog used to allow 100 characters of anything.
  The pattern is checked when a tool version is published, when an agent version is published, at run time before any provider call (the loader and the
  Gateway), and a new tool name is also refused at create (which additionally requires a leading letter). A bad name is refused with a clear message, never renamed.
- **Deferred:** knowledge and retrieval until a runtime exists; approval of individual tool calls.
  Use a workflow `approval.human` node before a sensitive agent step until then.

### Console: Agent Hub
Renamed from "Library" by the owner on 2026-11-12. A top-level **Agent Hub** section with Agents, Tools, Connectors, and Node types tabs, all through
narrow injected client interfaces (`IAgentCatalogClient`, `IToolCatalogClient`, `IConnectorOperationsClient`, `INodeTypeReferenceClient`). Agents and Tools show their owner,
version, status, and where they are used. Connectors and Node types are no longer read-only views of the registry (amended 2026-11-14,
`build-connector-operations-catalog`): the Connectors tab lists each connector with its engine type, source and Available/Planned operation counts, and
its detail groups operations by category with schemas, side effect, risk and credential scope hint; the Node types tab, which Workflow Studio's palette
also opens, shows the server's descriptors (properties, outputs, behaviour, limits, an example). Both are still read only: nothing in the Console writes the
catalog. Tabs ship only for capabilities that really run; a Planned operation is shown as described only.

### Connector operations (amended 2026-11-14)
- **Operations catalog:** `connectors.ConnectorOperations` holds one row per operation (key, category, input and output JSON Schema, side effect, risk,
  credential scope hint, status `Available` or `Planned`, schema version), and `connectors.ConnectorRegistry` rows carry an `EngineType` and a`n  `Source` (`Builtin`, `Migration` or `Definition`). It is versioned data; an engine (code) runs it.
- **Registration:** runtime connectors register themselves when the Agent Runner starts, from embedded manifests (`Manifests/*.connector.json` in
  `AgentPlatform.AgentToolkit.Infrastructure`, registered by `ConnectorCatalogRegistrationHostedService`). Planned connectors are seeded by a schema migration.
  No API writes the catalog.
- **Node types:** `GET /api/v1/node-types` serves the descriptor catalog kept beside the Runner's executors; Studio's registry is tested against a committed copy.
- **Tools name an operation:** a tool version carries an optional `connectorOperationKey`; an empty key means the connector's default (`request` for HttpApi, none otherwise).
- **Refusal:** a tool on a connector with no Available operation is refused with `CONNECTOR_NOT_AVAILABLE`, and one that names a Planned operation of a partly
  available connector with `OPERATION_NOT_AVAILABLE`, at draft save, publish, promotion and run.
- **Direction:** `docs/architecture/decisions/0001-connector-framework.md` (engines in code, connectors as data); only the HTTP engine exists today.

### Connector framework (Amended 2026-11-18, `build-connector-framework`)
Amended 2026-11-18 (`build-connector-framework`).
- **Console: Agent Hub.** The Connectors tab becomes a builder: create, edit, import (OpenAPI 3, Postman v2.1, manifest file), diff versions and publish definitions; manage connections and their revisions; run "test connection" and read its result; the tool editor picks connection, then operation, shows the derived schema, and sets optional fixed parameters (`fixedParameters`) and a record cap. The artifact download appears where a run shows a result artifact, for callers who hold `artifacts.download`. An agent publish shows the `READ_AND_WRITE_TOOLS_COMBINED` warning from the response (`200` with `{ "warnings": [ { "code", "message" } ] }`; `204` when there is none).
- **Decisions.** Definitions and connections are tenant-level; a second person publishes a definition version and activates a connection revision; tools pin a definition version, a connection and an operation, never a URL; the model supplies only declared, non-fixed parameters; results over the sample go to the artifact store and the model reads further only through `read_artifact`; nothing here is written to a data source (read-only).
- **Permissions.** `connectors.manage`, `connectors.publish`, `artifacts.download` (see section 10); the existing `tools.manage` and `tools.publish` still govern the pinned tool and its publish.
- **Schema.** `agents.ToolVersions`: `ConnectorDefinitionVersionId`, `ConnectionId`, `DefinitionOperationKey`, `MaxRecordsPerCall`, `FixedParametersJson` (nullable, `ISJSON`, at most 8,192 characters, definition tools only), the check `CK_ToolVersions_DefinitionBinding`, the pin guard trigger `TR_ToolVersions_DefinitionPinGuard` (tenant match, same definition, new pins Published only) and the publish-time freeze in `TR_ToolVersions_PublishedImmutable`. New schemas `connectors` (definitions, versions, connections, revisions, tests) and `artifacts` (artifacts, tenant settings, access log), with the rules in the section 10 amendment.
- **Open items.** E1 to E6, as listed in the section 10 amendment, remain open for the owner.

### Checklist

**Design & build**
- [ ] Published versions are immutable at both the service and database-grant level
- [ ] `agent.invoke` loads its definition through a DTF activity, never from the orchestrator body
- [ ] A tool version's `ConnectorType` must exist in `connectors.ConnectorRegistry`
- [ ] `harness.turn` behavior and its replay tests are unchanged

**Security**
- [ ] Every requested tool call is checked against the pinned allow-list before dispatch
- [ ] Model output cannot select a connector, credential scope, or operation outside the tool version
- [ ] Tool results are passed as data, not as system instructions, and stay on the existing redaction path
- [ ] All reads and writes are tenant-scoped, and cross-tenant probes return the same 404 as a missing record

**Testing**
- [ ] Golden-path, replay, immutability, allow-list, limits, maker-checker, and promotion-gate tests
      all use real implementations where the behavior is claimed (architect.md 6a)
- [ ] Studio golden-file validation covers a missing agent reference and an unpublished pin
- [ ] Agent Hub component tests mock client interfaces and cover loading, empty, error, and 403 states

---

## 22. Run Operations (Approvals, Cancel, Execution)

### Responsibility
Closes the core run loop in the Console. This section owns no new domain: it connects the Gateway,
Approvals service, Runner, and Console so a run can be started, watched, approved or rejected,
cancelled, and run again. The run timeline (`GET /api/v1/runs/{runId}/timeline`, derived from DTF
history) comes from `build-studio-feature-pass` wave 2 and is reused here.

It corrects two shipped defects: the Gateway's `IApprovalTaskService` is
`UnavailableApprovalTaskService`, which always returns 503, and `AgentPlatform.ApprovalsHitl.Api`
has tenant resolution but no authentication, so real requests to it cannot resolve a tenant.

### SOLID application
- **SRP** — the Approvals service owns task state, the Runner owns cancellation and cleanup, the
  Gateway only translates HTTP, and the Console only renders state.
- **OCP** — cancellation is added as a new orchestration event without changing node executors.
- **LSP** — the real Gateway `IApprovalTaskService` honors the same contract, including
  `TaskAlreadyResolvedException`, that the placeholder's callers already handle.
- **ISP** — `IWorkflowRunControlClient` is separate from `IWorkflowRunReadClient`, so read-only
  views still cannot import write capability.
- **DIP** — the Gateway depends on `IWorkflowRunCanceller`; only Infrastructure knows it raises a DTF event.

### Core contracts

```csharp
public interface IWorkflowRunCanceller
{
    /// <remarks>
    /// Amended 2026-11-07 (matches the shipped code, `build-run-operations`): cancel is a **stored
    /// request plus the RunCancelRequested event**, and a run that is still Queued has no
    /// orchestration instance to signal, so it is cancelled directly.
    ///
    /// Steps:
    /// 1. Confirm the run belongs to the caller's tenant; otherwise report not found, identical for
    ///    another tenant's run. (Reading it also reconciles its status.)
    /// 2. Refuse a terminal run with RunAlreadyTerminalException (409).
    /// 3. Record the request in execution.RunCancellationRequests. A repeat request records nothing new.
    /// 4. A run still Queued (no orchestration instance yet) is cancelled directly, by the same
    ///    conditional update the starter uses to claim it (Queued to Dispatched), so exactly one of the
    ///    two wins.
    /// 5. Otherwise raise the "RunCancelRequested" DTF event through the task hub. If the instance is
    ///    not there yet (the starter has claimed the run but not finished creating it), the starter's
    ///    own post-dispatch check delivers the signal, so a cancel is never lost.
    /// </remarks>
    Task RequestCancelAsync(RunId runId, TenantId tenantId, UserId requestedBy, string? reason, CancellationToken cancellationToken);
}

public interface IWorkflowRunRerunner
{
    /// <remarks>Reads the source run's input from execution.RunInputs and starts a new run of the
    /// workflow's **currently promoted version** (not the version the source run used), recording
    /// RerunOfRunId. Never edits the source run. Amended 2026-11-07, refusals, all 409: the workflow has
    /// no promoted version (WorkflowNotPromotedException); the workflow has since been soft-deleted
    /// (RunRerunWorkflowDeletedException), because a deleted workflow is gone as far as running goes
    /// while its old run rows stay as history; or the source run kept no input
    /// (RunRerunSourceUnavailableException). Over the run quota is 429. An unknown or other-tenant
    /// source run is 404.</remarks>
    Task<RunId> RerunAsync(RunId sourceRunId, TenantId tenantId, CancellationToken cancellationToken);
}
```

```typescript
/** Write operations on a run, kept apart from IWorkflowRunReadClient. */
export interface IWorkflowRunControlClient {
  startRun(workflowId: string, inputPayloadJson: string): Promise<{ runId: string }>;
  cancelRun(runId: string, reason?: string): Promise<void>;
  rerun(runId: string): Promise<{ runId: string }>;
}
```

### Schema additions

```sql
CREATE TABLE execution.RunCancellationRequests (
    RunId        UNIQUEIDENTIFIER PRIMARY KEY REFERENCES execution.RunHistory(RunId),
    RequestedBy  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    RequestedAt  DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason       NVARCHAR(500)    NULL
);

ALTER TABLE execution.RunHistory
    ADD RerunOfRunId UNIQUEIDENTIFIER NULL REFERENCES execution.RunHistory(RunId);

-- A task closed by its run being cancelled is neither approved nor rejected.
INSERT INTO ref.ApprovalStatusCodes (StatusCode, Description)
VALUES ('Cancelled', 'Closed because its run was cancelled');
```

Amended 2026-11-07: these shipped as migration `0030`
(`0030_RunOperations_CancellationAndRerun.sql`, plus `0030_RunOperations_SecurityGrants.sql` for the
`app_role` grants). It also seeds the `runs.cancel` permission; how that permission is granted to
personas is owned by the permission work (§20), not here.

The Approvals service gains `CancelForRunAsync(RunId)`, which closes the run's pending tasks as
`Cancelled` and stops their SLA notifications. Resolving a closed task returns the same 409.

Amended 2026-11-07: **approval task creation is idempotent.** If the same run and node already has a
`Pending` task, creating it again returns that task instead of a second one, because the Runner's
activity can be delivered twice (a lock expiry, a replay). A concurrent resolve of one task has exactly
one winner; the loser gets the 409 "already handled".

### Decisions
- **Cooperative cancel:** the Gateway raises a DTF event through the shared task hub, needing no new
  network path into the execution plane. The orchestration checks it before each node and races it
  against approval and timer waits. An in-flight activity finishes, then a DTF cleanup activity
  closes pending approval tasks, and the run ends `Cancelled`. (Amended 2026-11-07: cleanup does not itself
  revoke credentials or close sessions; those are closed per activity, see the next bullet.)
- **Why not terminate:** `TerminateInstanceAsync` skips cleanup, and the dispatcher currently maps
  `Terminated` to `Failed`. It remains an operator last resort, not a Console action in this chunk.
- **What cleanup does and does not do (amended 2026-11-07):** the cleanup activity a cancelled
  top-level run schedules closes that run's pending approval tasks, and nothing else. It does not
  sweep credential leases or runtime sessions: every node executor opens its session inside its own
  activity and closes it (which revokes the lease) in a `finally` before the activity returns, and the
  cancel check runs only between activities, so no session of a cancelled run is open when cleanup
  starts. There is no run-level lease or session registry, and none was added. It is idempotent.
- **Child runs (amended 2026-11-07):** cancel reaches sub-workflow children and fork/for-each
  branches because the orchestration forwards `RunCancelRequested` to them. A run started **before**
  commit `3dd613c` cannot cancel its sub-workflows: that is a known limit, and the forwarding is not retrofitted onto
  instances already in flight.
- **Statuses are observable (amended 2026-11-07):** the engine's states map to run statuses as
  follows. `Queued`: the run row exists but no orchestration instance does. `Dispatched`: the
  instance is in the task hub and no worker has started it, which is the engine's own Pending state.
  `Running`: a worker has started it. `Paused`: running and suspended on an open approval task.
  `Retrying`: running and in a retry backoff. `Cancelled`: the engine reports Completed, but the run's
  own output says it ended by cancellation or by an approval rejection (a cooperative end is an engine
  "Completed", so the output is the only place the difference lives). The Runner writes these as they
  happen, behind a terminal guard in SQL, so a finished status is never overwritten.
- **Rejection ends the run `Cancelled` (owner decision, §23 defaults, confirmed 2026-11-07):**
  atlas §03 and `ref.RunStatusCodes` say so. Implemented in `RunEndClassifier`: a run whose approval
  was rejected and whose path ends at a terminal node with a Failed outcome ends `Cancelled`, reason
  `ApprovalRejected`. A graph whose author routes the rejection onward to a Succeeded terminal (for
  example "notify and finish") stays `Completed`, as the author chose that ending. The owner
  confirmed this narrower rule on 2026-11-07. Any other failure
  stays as it was.
- **Pending cancellation:** shown as a "Cancellation requested" fact on a `Running` or `Paused` run,
  since the Console must not add a ninth run status.
- **Approval authentication:** the Approvals API validates the same bearer tokens as the Gateway. The
  Gateway forwards the caller's token, and the Runner uses a short-lived service token for the run's
  tenant. `build-identity-provider` later moves all of these to its shared setup.
- **Approval visibility:** the inbox lists tasks whose rule matches the caller, plus all tasks for
  tenant Admins (callers holding `personas.manage`; no role is matched by name).
- **Authorization (updated 2026-11-07, `build-permission-enforcement`):**
  - One `IPermissionChecker`-backed handler serves every policy.
  - `CanCancelRun` requires `runs.cancel` (Admin, Project Owner, Author).
  - Rerun has its own `CanRerunRun`, which requires `runs.start`.
  - Operator and `PlatformRoles` are removed, and tokens carry identity only.
  - Studio routes:
    - chat, chat-session writes and layout save require `workflows.author`;
    - Studio reads, comments, audit and the member directory require `workflows.view`.
  - **Updated 2026-11-13 (`build-admin-users`):** personas decide the action, membership decides the project. A member row's persona confers no project powers; only the Project Owner member row does. Admin sees all projects of their own tenant. Email addresses are returned only by the Admin-only user directory (`GET /api/v1/admin/users`). The last Admin cannot be revoked (409, code `LastAdmin`). Resources with no project stay open to persona holders.

### Checklist

**Design & build**
- [ ] `UnavailableApprovalTaskService` and its exception are removed
- [ ] Cancellation changes keep existing in-flight orchestrations replayable
- [ ] Console reuses Studio's runs client and timeline view model instead of adding a second one
- [ ] Run list filters and pagination are server-side, with no client-side merge across projects

**Security**
- [ ] The Approvals API rejects unauthenticated calls, and takes the resolver only from the validated caller
- [ ] Cross-tenant run and task IDs return the same 404 as a missing record on every new route
- [ ] Run input and output appear only to callers allowed to read the run, and pass through existing redaction

**Testing**
- [ ] The atlas §02 approve and reject paths run against real services with no test-only auth handler
- [ ] Cancel is exercised from every non-terminal state against the real orchestration, including
      replay after a restart mid-cancellation (architect.md 6a)
- [ ] The two-session double-resolve race is tested end to end

### Redaction
Added 2026-11-07 by `build-permission-enforcement`. It defines the "existing redaction" that the
Security checklist above refers to.

- **Where:** every Gateway response that returns run data: the run list and run detail
  (`InputPayloadJson`, `OutputPayloadJson`), the run timeline (node inputs, outputs and error
  messages), and approval task detail (`RunInputJson`, `PrecedingOutputJson`). Redaction is
  applied in the Gateway's Application layer, at the point where those responses are built, so no
  controller can skip it.
- **What it uses:** the shared `IRedactionFilter` from the Observability library (§13), reached
  through a Gateway-owned Application interface with an Infrastructure adapter, the same pattern as
  the LLM Gateway's `IPromptRedactor`. There is no second
  pattern list, and any new pattern is added to that filter.
- **JSON awareness:** a payload that parses as JSON stays valid JSON. A property name is sensitive
  when, lowercased with `-` and `_` removed, it **contains** `password`, `passwd`, `secret`,
  `apikey`, `authorization`, `credential`, `privatekey` or `connectionstring`, or it **ends with**
  `token` (so `dbPassword`, `x-api-key`, `awsSecretAccessKey` and `sessionToken` match, while
  `tokenCount` and `maxTokens` do not). Its value is replaced with `"[REDACTED]"`, whatever its
  type. Every other string value, and the raw text of every number, passes through
  `IRedactionFilter`; a number the filter changes becomes that redacted string. A payload that is
  not JSON passes through `IRedactionFilter` as plain text. (Revised 2026-11-07 at post-completion
  review: exact name matching let common names such as `dbPassword` through.)
- **Order:** redact first, then shorten. The approval detail's 8,000-character limit applies to
  the redacted text, so shortening can never cut a secret in half and let part of it escape.
- **Stored data is unchanged:** redaction applies only to responses. `execution.RunInputs`,
  DTF history and rerun keep the original input, so a rerun behaves exactly like the source run.
- **Fail closed:** if redaction throws, the field is returned as `null` with a logged warning, and
  the raw value is never returned.
- **Who sees raw values:** no one, through the Gateway. A permission to view unredacted payloads
  is not part of this section.

---

## 23. Gap Closure Program

### Responsibility
Splits every remaining product gap into chunks small enough to finish in one specialist session.
Added 2026-11-05 after two large chunks stopped on usage limits. This section allocates scope and
records default decisions; contracts stay in the sections named below.

### Chunk rules
- **Size:** at most about eight deliverables, one primary specialist, and one review.
- **Isolation:** each chunk works on its own branch from current `master`, in a short-path worktree,
  and never merges itself. Chunks changing shared services run one at a time.
- **Progress:** commit working increments, so a stopped session can resume without losing work.
- **Evidence:** a chunk is not done until its behavior is exercised through real implementations.
- **Migrations:** take the next free number when the branch is finished, not when it starts, because
  `master` keeps moving.

### Allocation of earlier sections
| Scope | Chunk |
|---|---|
| §22 Approvals API auth, Gateway approvals, cancel, rerun, run list API | `build-run-operations` |
| §22 durable run status for lists and metrics | `build-run-status-sync` |
| §22 Execution section | `build-execution-console` |
| §22 inbox context and resolved view | `build-approval-inbox-ui` |
| §18 and §20 permission checks on existing identity | `build-permission-enforcement` |
| §20 Keycloak, identity mapping, service tokens, invitations | `build-identity-provider` |
| §20 Console sign-in and dev issuer removal | `build-console-sign-in` |
| §21 catalog schema, services, and API | `build-agent-catalog` |
| §21 `agent.invoke`, tools at run time, model alias | `build-agent-invoke` |
| §21 Library section and Studio picker | `build-library-console` |

### Default decisions
The owner confirmed all of these on 2026-11-07. Amended 2026-11-07 (`build-spec-reconciliation`):
each is now written into the section that owns it, as listed after the bullets.
- **Dashboard reads:** tenant-scoped, read-only SQL is allowed in the metrics service, guarded by tests.
- **Dashboard shape:** one summary call stays, and each metric family keeps its own private query.
- **Session card:** renamed "Recorded sessions" until a real activity source exists.
- **Project scoping:** the Project-tab model stays. Standalone lists add an explicit "All projects" filter.
- **Selected project:** held in the URL, not `localStorage`.
- **Retry history:** current retry count plus last error, with no per-attempt table for now.
- **Manual re-queue:** Failed or Abandoned items only, requires `queues.manage`, and resets retries.
- **Destructive actions:** asset delete and project archive both ask for confirmation.
- **Rejected approvals:** the run ends `Cancelled`, as atlas §03 and `ref.RunStatusCodes` specify.

Where each default now lives (added 2026-11-07):
- Dashboard reads, dashboard shape and session card: §19 (SRP, DIP, Core contracts, session card wording).
- Project scoping and selected project in the URL: §1 addendum (Projects) and its checklist.
- Retry history and manual re-queue: §16 (`IWorkQueueManagementService.RequeueItemAsync`, "Retry history").
- Destructive actions: §1 addendum (Assets, Projects) and its checklist.
- Rejected approvals: §22 Decisions ("Rejection ends the run `Cancelled`") and atlas §§02 and 03.

### Decisions only the owner can make
`build-connector-expansion`, `build-knowledge-store`, and `build-deployment-target` stay
unscheduled until the owner names target systems, a knowledge source, and a hosting platform.
