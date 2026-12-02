<!-- File: demo-projects-brief.md. Brief for the three living demo and validation projects on the side-port app (owner, 2026-11-29). A side track: it never replaces or delays a build-queue chunk. -->
# Demo and validation projects (owner, 2026-11-29)

## Why
Three projects in the side-port app hold workflows that show and check everything the platform can do. The owner uses them:
- to demo the product;
- to re-check features after merges;
- at the end, to test moving projects from one installation to another, when they are ported to master.

They are a **side track**. They never become a chunk and never delay the build queue (`.claude/build-queue.json`). Work on them happens between merges, in small pieces.

## Where
- **Side-port app,** on the latest master: Console http://localhost:5190, Platform API http://localhost:8800, Broker 8844. Database `AgentPlatformOwnerTest`. Started with `scratchpad\rt\restart-m21-artifacts.ps1`, which includes the artifact store settings.
- **Tenant and users:** Dev Tenant. Alice Admin builds. The seeded Approver is the second person for approvals.

## The three projects
| Project | Purpose | Shape |
|---|---|---|
| **Swyft Demo** (exists, id `8c74e520-f5e4-456b-baa1-c7ddd531c2ce`) | The story a buyer sees: invoice email in, ERP updated, report out | Three end-to-end workflows: 1. Dispatcher, 2. Performer, 3.Reporter. The owner's descriptions are the spec. |
| **Swyft Feature Checks** (to create) | One small check per merged feature, re-run after merges | One workflow per feature, numbered `F01 …`. 2 to 5 steps each, test data where possible. |
| **Swyft Agents** (create when step 17a/17b land) | The real agents and capabilities | One scenario workflow per agent use case, plus one small check per agent and per capability (for example "Browser on Vendor Portal", "SQL on ERP"). Same naming pattern: `A01 …` checks, `S01 …` scenarios. |

### Swyft Demo rules
- A feature is added only when it is part of the invoice process. Otherwise it goes to Feature Checks.
- The graphs stay readable.
- A gap (a step the product cannot do yet) is built as the nearest honest version and listed in the gap list below. It is never faked.

### Swyft Feature Checks rules
- **One workflow per feature,** named `F<nn> <feature in plain words>`, for example `F01 Queue bulk add`. The description says what it checks and what a pass looks like.
- **Connections:** the project has its own connection links, approved by the second person. That also checks the per-project link rule.
- **Inputs:** each check runs from a manual start, its own trigger or a small fixed input. Prefer test data and the demo lab over outside systems.
- **Shared inputs:** a check that needs a file uses the shared sample files kept with this brief.
- **Small:** if a check needs more than five steps, split it.

### Initial checks (merged features)
| # | Check | What passes |
|---|---|---|
| F01 | Queue bulk add | file.read_table rows are added in bulk with a reference per row. Duplicates follow OnDuplicate. |
| F02 | Queue trigger and item results | One run per item. The End step's Result and ReportingFields appear on the item. Typed fields accept text. |
| F03 | Business vs System failure | A Failed End step gives a Business failure, not retried. A broken step gives a System failure, retried. |
| F04 | Read queue items and CSV export | queue.read_items returns the items. Runs > Queues CSV export matches. |
| F05 | Email intake start | An email with an attachment starts a run, and `input.attachments[0].artifactId` reads. |
| F06 | Read CSV and Excel | file.read_table on both formats, with "Row n of m". |
| F07 | Read a PDF | Document reading returns text and tables from a PDF attachment. |
| F08 | Run tool step | tool.run calls a published tool with no model. The output binds to the next step. |
| F09 | HTTP request | toolkit.http to the mock ERP API through an approved connection. |
| F10 | Agent with a contract | agent.invoke returns the typed output. A mismatch is refused at promotion. |
| F11 | Approval approve and reject | Approve continues. Reject ends the run Cancelled. Reassign works. |
| F12 | Decision and For Each | A branch on a value. A loop shows the frame and the Each row / After all rows / Next row lines. |
| F13 | On error and continue | An on-error path catches a failing step. "Continue if this step fails" carries on with the error. |
| F14 | Browser read | The browser opens the portal, reads text and runs extract_table on a grid (truncatedReason shown). |
| F15 | Browser crash retry option | The option is visible and saved on the step. A crash before a click retries. |
| F16 | Relational read | readTable and an approved query with @inputs through the project link. |
| F17 | Secret asset | A secret Text asset is used by a step and never shown back. |
| F18 | Send email | The test email button sends. The Send email step sends once, in HTML, with an attachment. A re-run does not send again. |
| F19 | Schedule trigger | A Cron trigger starts a run. Disabling it stops further runs. |
| F20 | Studio assistant by name | The assistant picks a queue by name. A foreign or ID-like name is refused without being echoed. |

Each check's description names the merge commit of its feature, from `docs/implementation-log.md`.

## Keeping them current
At every merge the coordinator:
1. adds one Feature Check for the merged feature, or extends one;
2. adds the feature to Swyft Demo only if it belongs to the invoice story;
3. updates the gap list.

This is coordinator work at merge time, a few API calls and no builder chunk. If a check needs more than an hour, it waits and is listed as a gap.

## Rules
- Build only through the product's APIs and Console.
- No SQL writes; read-only queries for inspection only.
- Never touch AgentPlatformDev.
- Reach DemoLabErp only through the platform's approved connections.
- No new tenants or users.
- Real maker-checker approvals, using the seeded Approver.
- Never print tokens or secrets.
- Scripts live in the session scratchpad. Durable sample files live in `C:\wt-data\swyft-demo\`.

## Port to master (end)
When the owner says so, move all three projects to the main environment. The move is the test of migrating projects between installations. It needs an export and import of projects: workflows and versions, queues, connection links with re-approval, intakes, triggers, and asset names without values. That is a future chunk, tied to ADR 0006 (deployment stages, owner discussion pending). Its design is proposed when the move comes up.

### 4. Exception Resolver (hero workflow, owner 2026-11-29)
- Runs from its own Queue trigger on the "Swyft Demo exceptions" work queue; the Performer adds every invoice there (sub-workflows cannot hold tools, agents or approvals yet: G18).
- Pass 1: fork/join to gather PO lines, goods receipts and vendor; For Each three-way match per line (price variance over 2%, short quantity, closed PO); duplicate check over the work queue; exception classifier agent with a typed contract (low confidence goes to a person); routing: under 1,000 price-only auto-accept, up to 10,000 one approval, over 10,000 two approvals with SLA and escalation; reason codes and reporting fields.
- Pass 2: vendor query loop (agent drafts, Send email sends once, item ends WAITING_ON_VENDOR, a reply re-queues it).
- The Reporter groups by exception type (counts, value, average resolution time).
- Agents only for classification and drafting. The Performer portal check is deterministic Run tool browser steps (owner, 2026-11-29); the agentic portal version belongs in Swyft Agents.

## Gap list
Filled from the Swyft Demo build report (2026-11-29) and kept current.

### Gaps found building Swyft Demo (2026-11-29)
| # | Gap | Nearest honest version today | Suggested fix |
|---|---|---|---|
| G1 | No step writes a CSV file | Reporter email body carries the count and items as text; Runs > Queues > Export CSV | A "Write table to file" step (rows to a CSV artifact) that Send email can attach |
| G2 | SCHEDULED as step 17.5 (owner 2026-12-02, design .claude/g2-queue-item-attachments-proposal.md): a performer run cannot read the dispatcher run's PDF (document reading allows only the current run's files) | Extract step on "Continue if this step fails" | queue.add_item grants performer runs read access to named artifacts of the adding run |
| G3 | The demo portal is read-only, so "update ERP" has no target | Portal step reads and verifies with a screenshot | A portal or mock-ERP "mark matched" action with a REST connection |
| G4 | No TLS SMTP in the dev lab; plain SMTP is allowed only on port 25 and nothing listens there | Reporter send not exercised | Publish GreenMail SMTP on a TLS port with a dev pin in `email-test-server.ps1` |
| G5 | The shared DemoLab login can write, so project links that run queries are refused (by design) | DB step not linked | A read-only project login for DemoLab backed by `demolab_reader` |
| G6 | FIXED (merged 1c51a6ea):  a failing step with both an Always line and an On error line took both lines (help says Always never carries past a failure) | Normal lines use OnSuccess where On error exists | Investigate in the run-failure rules; fix or correct the help |
| G7 | FIXED (merged c33c817b): a decision that answers No shows as a failed step with a STEP_FAILED issue | none | Show a No answer as a normal outcome, not an issue |
| G8 | tool.run arguments cannot hold arrays | data.transform builds the value and the step binds its output | Allow array arguments |

Environment items (not gaps): vault logins for `mailbox/greenmail-intake` and `browser/portal-login`, and an Anthropic key for the Swyft Demo project, must be set before the demo runs end to end.
| G9 | tool.run Arguments: a line with no binding (a literal like `url = http://...`) is not turned into JSON ("Arguments must resolve to a JSON object") | Route literals through a data.transform step and bind them | Evaluate literal-only Arguments lines |
| G10 | "Retry after a browser crash" exists only on agent.invoke, not tool.run | Browser tool steps run without it | Add the option to tool.run for read-only tools |
| G11 | No close or close-tab operation on the portal connection | The session closes at run end | Add a close operation, or leave it to run end |
| G12 | No way to find one grid row by value (the portal filters by status and date only) | The step reads the first grid page | A "find row where" option on extract_table, or a portal search box |
| G13 | approval.human has no escalation or reassign properties in the graph (only AssigneeRule and SlaWindowMinutes) | Two sequential approvals; the SLA shows as a deadline | Graph properties for escalation target and reassign |
| G14 | queue.read_items filters only by status, batch and time, not by field values | A duplicate check needs a For Each with nested decisions | A field filter (for example vendor and amount) on queue.read_items |
| G15 | The DemoLab connection exposes only PO and goods receipt headers, not PO lines, receipt lines, vendors or invoices | Three-way match not possible | A new approved connection revision exposing those tables (Discover, tools, second-person approval) |

| G16 | FIXED (merged 21d20a9b): no calculation step, and a decision compares a field only to a fixed value (ExpectedValue is not bindable), so price variance and short quantity cannot be computed in the graph | Bounds precomputed in the CSV and queue item content; tool queries with low/high filters | A Calculate step (arithmetic and comparisons over bindings), or a Decision that compares two bindings |
| G17 | FIXED (merged 21d20a9b, sum over rows): partial receipts cannot be summed across several goods receipt lines | The quantity check approximates with one line | An aggregate (sum, count) option on a read tool step or the Calculate step |
| G18 | Sub-workflows are limited to data and flow-control steps (no tools, agents, approvals or data.transform) because child runs have no run identity of their own | The Performer hands exceptions to a second work queue (Swyft Demo exceptions); the Resolver runs from its own Queue trigger | Give sub-workflow runs their own run identity (permissions, replay and audit design; a real chunk) |
| G19 | A sub-workflow result reaches the caller as one string, so reason codes cannot be read | Results land on the exceptions queue item | Return a typed result object from workflow.call |
| G20 | No ESCALATED or REJECTED outcome: approvals have no escalation property and a rejection ends the run Cancelled | none | Escalation outcome and an optional rejected path on approvals (owner decision: reject ends Cancelled today) |
| G21 | A Queue trigger counts runs waiting at an approval against maxConcurrency, so two waiting exceptions block the queue | Raise maxConcurrency for the exceptions queue | Count only running work toward the trigger limit (ADR 0005: a waiting run releases its slot) |
| G22 | Reporting fields on exceptions-queue items could not be read back through the item detail route (not confirmed stored) | Check in Runs > Queues | Verify; fix the read if they are stored |
| G23 | Missing reporting fields varianceAmount, approver, resolutionMinutes | none | Calculate step (G16) for variance and minutes; approver from the approval step output |
| G24 | Calculate has no .Max/.Min over a list (only Sum, Count, Average, Any, All; min and max take single values) | The Resolver reports varianceAmount and overTolerance instead of maxVariancePct | Add rows.Max(r => ...) and rows.Min(r => ...) plus the plain max(list, "Field") form (with the describe-it follow-up) |
Environment: the demo portal grid is empty for supplier1 (no invoices dropped); `scripts\demo-lab-portal-drop.ps1` loads them.
