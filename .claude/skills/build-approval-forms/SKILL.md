---
name: build-approval-forms
description: Queue step 17.4a (owner, ADR 0009 accepted 2026-12-01, review accepted 2026-12-02; before the AP demo) - an author-built form on the Human approval step (context bound from earlier steps, inputs the approver fills in, custom outcome buttons that follow their own line or end the run), outcome categories, an optional deadline outcome, notes and a comment thread, a typed step output, a versioned orchestration change, a simple Studio editor and the approval page renderer. Import, copy, export and the assistant suggestion are 17.4b, after the demo.
---
<!-- File: SKILL.md. Build brief for step 17.4a, approval forms part a. The design is docs/architecture/decisions/0009-approval-forms-and-outcomes.md; read it first. Mockup: claude.ai artifact "Approval Forms" (https://claude.ai/artifact/AofFp8myZreN3wx7PCaxat), approved 2026-12-01. -->

# Build: approval forms, part a (17.4a)

## Read first
- `docs/architecture/decisions/0009-approval-forms-and-outcomes.md`, all of it, including the review resolutions of 2026-12-02.
- CLAUDE.md, `.claude/agent-working-rules.md`, and the mockup named above (approver view and Studio editor).
- How `approval.human` works today:
  - the `NodeTypeDescriptorCatalog` entry, with properties AssigneeRule and SlaWindowMinutes and output `decision`;
  - the Approvals component;
  - the approval external event in the orchestration;
  - the Approvals read model behind the Inbox, Team, Project links and Completed tabs, the summary cards and the counts (merged 50e0c3d6).

## Owner decisions in force
1. **The form has three parts:**
   - **Context:** read-only fields bound from earlier steps with the existing binding rules, each with a display format.
   - **Inputs:** text, long text, number, money, date, choice list and yes/no, each with limits, an optional prefill from a binding, and an optional sensitive flag.
   - **Outcomes.**
2. **Each outcome has:**
   - a key, a label and a style (primary, neutral, danger);
   - a **category** (positive, negative, neutral);
   - a note rule (required, optional, none) and the inputs it requires;
   - **then:** a labelled line on the canvas, or ends the run Cancelled or **Completed**.

   The approver confirms an outcome that ends the run.
3. **The category, not the label,** feeds the existing decision column, the summary cards, counts, reports and metrics. Positive maps to today's Approved, negative to Rejected, and neutral is counted as decided.
4. **An optional "No decision by the deadline" outcome** with its own line or run end. Without it, the deadline behaves as today. This closes gap G20.
5. **Sensitive inputs:**
   - the value stays on the run for later steps;
   - it is hidden in step details, run payloads and bindings shown in the Console, like secret Text assets (build-asset-secrets);
   - it never reaches audit, logs or telemetry. Audit records only that the field was filled.
6. **Notes and comments:**
   - a note per decision, following the outcome's rule;
   - a comment thread on the task, visible to everyone who can see the task;
   - all plain text, with no links or markup rendered; notes added by the run itself are untrusted text;
   - comments are audited as task activity.
7. **Typed output** `{ outcome, category, fields, note, decidedBy, decidedAt }`, typed from the form so later steps bind to `fields.<key>`. Sensitive fields are bindable but hidden.
8. **Queue-started runs:**
   - an outcome that ends the run Completed sets the item to success, with the outcome key as its Result;
   - an outcome that ends it Cancelled sets a Business failure (not retried), with the outcome key and note as the reason.
9. **The validator is built in-house** for the supported subset, with no third-party JSON Schema library. The Platform API validates every submitted value and the chosen outcome's required inputs; the client is never trusted.
10. **Steps without a form** use a built-in Approve / Reject form that behaves exactly as today: Reject ends the run Cancelled, per section 23. Existing workflows and runs in flight are unchanged.
11. **Rules that stay:** the person who started the run can't decide it, and the assignee rule, deadline, reassign and escalation work as today. Escalation and reassign graph properties (G13) are **not** in this chunk.

## Data, not code (owner standing rule, 2026-12-02)
- **Input field types** go in `ref.FormFieldTypes`: key, display name, which limits apply, whether a value can be sensitive, enabled. Code keeps only a renderer and a validator per type, plus a check that every enabled row has both.
- **Outcome styles** (`ref.ApprovalOutcomeStyles`) and **outcome categories** (`ref.ApprovalOutcomeCategories`, each with how it maps to the decision column and the summary cards) are seeded ref rows.
- **Form limits** are tenant settings with platform defaults, following the existing tenant settings pattern: max context fields 20, inputs 15, outcomes 6, and label, option and note lengths. They are not constants.
- **Display formats for context fields** (text, money, date, table, highlight) go in a ref table, each format with its renderer.
- The lists in the decisions below are the seed data, not code.

## Scope
1. **Form model:** stored as part of the `approval.human` node properties, so it's versioned, promoted and exported with the workflow, and a run keeps the form it started with.
   - Limits: at most 20 context fields, 15 inputs and 6 outcomes, with label and option lengths capped.
   - The in-house validator covers the form definition at save and publish, and submitted values at decision time.
2. **Publish checks** (`PromotionGraphValidator` and the Studio validator, kept identical):
   - every outcome has a line or ends the run;
   - outcome keys are unique;
   - context bindings resolve;
   - later steps bind only to fields the form defines;
   - limits are respected.
3. **Data:** the approval task records:
   - the outcome key, category, note and non-sensitive values;
   - the sensitive values, stored with the run and hidden from reads;
   - comments, in a new table with author, time and text.

   Read-model and summary changes keep today's counts working through the category. One migration at the next free number when you finish; the last is `0081`, and 17a may take `0082`, so check.
4. **API (Platform API, Approvals routes):**
   - The task detail returns the form, with context values resolved server-side and sensitive prefill never sent.
   - Decide takes `{ outcomeKey, fields, note }`.
   - Comments can be listed and added.
   - Project access goes through `IProjectAccessPolicy`, with the same 404 for tasks the caller can't reach.
   - Every decision, refusal and comment is audited through `IAuditWriter`, with no sensitive values.
5. **Versioned orchestration change:**
   - The approval result becomes a payload carrying the outcome key; the orchestration branches on it to the outcome's line or ends the run with the outcome's status.
   - Gate it with the run-input flag pattern (FailureStopsRun, FailureEdgeExclusive, RecordsRunHost): the flag defaults off and the Gateway dispatcher sets it, so runs started before the change replay unchanged.
   - The deadline outcome fires from the existing SLA timer path.
   - Replay and idempotency tests are against the real DTF and SQL.
6. **Studio:**
   - The approval step's properties get a "Form" section with three short lists (Context, Inputs, Outcomes), plain words, and add, edit and remove actions, as in the mockup's Studio editor.
   - Outcome lines are drawn and labelled like decision Yes/No, with a line per outcome, plus the deadline line when set.
   - "Start blank" creates one outcome per line already drawn, or Approve and Reject.
7. **Console approval page:**
   - Shows context facts, inputs, one button per outcome, required markers that change with the chosen outcome, plain errors, a confirm for outcomes that end the run, and the comment thread, as in the mockup's approver view.
   - The Inbox and Completed lists show the outcome label.
8. **Help:** update the approvals and Studio help pages.

## Out of scope (17.4b or later)
- Import (Swyft form file, JSON Schema), copy from another workflow, export, and the assistant's "Suggest from this workflow".
- Shared form templates, conditional fields, attachments, several approvers.
- Approval by email or mobile.
- Escalation and reassign graph properties (G13).

## Tests
- **Validator:** every type and limit, required-by-outcome, a sensitive field kept out of audit and reads, and refusal of unknown fields.
- **Publish checks:** a missing line, duplicate keys, an unresolved binding, a binding to an undefined field.
- **Orchestration (real DTF):**
  - each outcome follows its line;
  - ends Completed or Cancelled;
  - the deadline outcome;
  - the built-in form behaves exactly as before;
  - replay with the flag off is unchanged;
  - a duplicate decide is idempotent.
- **Queue mapping:** ends Completed gives success with the Result; ends Cancelled gives a Business failure that isn't retried.
- **API:** decide by a non-assignee or by the run's starter is refused; a foreign project gets 404; comments are plain text; audit rows are written.
- **Console:**
  - the renderer, required markers per outcome, confirm on run end, the comment thread;
  - the Studio Form section and outcome lines;
  - summary cards still count through categories.
- **Fixed test data only** (Test Main, `tst-` names, Acme foreign, the seeded Approver as the second person).

## Rules
- Follow CLAUDE.md:
  - OwnerTest only;
  - header and doc comments with "Steps:";
  - NLog only;
  - no AI mention and no Co-Authored-By in commits;
  - never push or merge;
  - no hand-written DML or DDL.
- If a tool call is refused, stop and report it; never work around it.
- Isolation: worktree `C:\wt\forms`, branch `feat/approval-forms`, ports 73xx.
- **Memory is tight:** one build or test process at a time; `MSBUILDDISABLENODEREUSE=1` and `dotnet build-server shutdown`.
- **Suites at merge:** the full AgentRunner suite (it touches approvals and orchestration), plus the ApprovalsHitl, PlatformApi, WorkflowRegistry and Console suites.
- **Reviews:** QA mandatory (replay, idempotency, outcome branching) and Security (sensitive values, server validation, audit, comment text).
- Expected size: about 4 to 5 builder-days. Split into a backend half and a Console half if the Architect prefers.
