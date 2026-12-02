# ADR 0009: Approval forms and custom outcomes

<!-- File: 0009-approval-forms-and-outcomes.md. Architecture decision record for giving the Human approval step an author-built form
     (read-only context bound from earlier steps, inputs the approver fills in) and custom outcomes (buttons that each follow their
     own line or end the run), with notes and a comment thread, a typed step output, and the ways a form is built or imported. -->

- **Status:** Accepted in direction, mockup approved (owner, 2026-12-01). Scheduled as queue step 17.4, before the AP demo (owner, 2026-12-01), because the invoice exception flow is its showcase. Mockup: claude.ai artifact "Approval Forms" (approver view, Studio editor, example 2 in Swyft Desktop, build or import). Reviewed 2026-12-02; the owner accepted the review: outcome categories, the deadline outcome, hiding sensitive values in the Console, mapping to queue items, the in-house validator, plain-text comments, open questions resolved, and 17.4 split into 17.4a (before the demo) and 17.4b (after).
- **Source of truth (owner, 2026-12-01):** "When sending a workflow for approval, a custom form can be built in the approval for each step with a schema, and fill additional metadata for the user to decide. The end result can also be custom. It should not just be approve or reject; there can be custom buttons, with notes and comments." Then: "how can this form be built or imported inside the workflow".
- **Related:** ADR 0002 (typed contracts), ADR 0006 (export and import packages), ADR 0008 (Swyft Desktop shows the same page), spec section 23 defaults, `NodeTypeDescriptorCatalog` (`approval.human`), the Approvals component, the audit trail.

## 1. Today (master, 2026-12-01)

The `approval.human` step has two properties, `AssigneeRule` and `SlaWindowMinutes`, and one output, `decision`. The approver can only approve or reject; a rejection always ends the run Cancelled (section 23). The approver sees a generic run summary.

## 2. Decisions

**2.1 A form on the approval step, in three parts.**
- **Context:** read-only fields the approver sees first, each bound from an earlier step's output with the existing binding rules (for example "Invoice total ← Read invoice PDF › total"), with a display format (text, money, date, table, highlight rule).
- **Inputs:** fields the approver fills in. Phase 1 types: text, long text, number, money, date, choice list, yes/no. Each has limits (length, range, options, prefill from a binding) and may be marked **sensitive**. A sensitive value:
  - stays on the run for later steps to bind to;
  - is hidden in step details, run payloads and bindings shown in the Console, the same way secret Text assets are (build-asset-secrets; review, owner 2026-12-02);
  - never reaches audit, logs or telemetry. The audit trail records only that it was filled.
- **Outcomes:** the buttons. Each has:
  - a key, a label and a style (primary, neutral, danger);
  - a **category** (positive, negative, neutral; review, owner 2026-12-02);
  - a note rule (required, optional, none) and the inputs it requires;
  - **then**: either a labelled line on the canvas, or **ends the run** with a status the author picks (Cancelled or Completed).

  The approver confirms any outcome that ends the run. The category, not the label, feeds the existing decision column, the Approvals summary cards and counts, reports and metrics, so dashboards keep working whatever the buttons are called.
- **Deadline outcome (review, owner 2026-12-02):** an optional "No decision by the deadline" outcome with its own line (for example "escalate to the controller") or run end. Without it, the deadline behaves as today. This closes Swyft Demo gap G20 (no ESCALATED outcome).
- **Escalation and reassign properties (G13):** out of scope here. They stay with build-approval-routing, so this step doesn't grow.

**2.2 Outcomes are lines on the canvas.** An approval step with a form draws one labelled line per outcome, like a decision's Yes and No. A danger style does not imply ending: "Suspected fraud" can route to "block the vendor, notify security".

**2.3 Section 23 default becomes a per-outcome choice.** "A rejected approval ends the run Cancelled" stays the default for an outcome named Reject, and the built-in form (below) keeps it exactly, but authors may route or end any outcome explicitly.

**2.4 Notes and comments.**
- A note per decision, required or optional per outcome, saved on the run and in the audit trail.
- A comment thread on the task for discussion before deciding (people, and notes the run itself adds), shown on the run timeline. Comments are audited as task activity.

**2.5 Typed output.** The step's output is `{ outcome, fields: { … }, note, decidedBy, decidedAt }`, typed from the form, so later steps bind to it (for example "Post adjusted invoice" reads `fields.amountToPay`).

**2.6 Building or importing a form** (one editor whatever the start):
- **Suggest from this workflow:** the Studio assistant drafts context, inputs and outcomes from earlier steps' typed outputs (agent contracts, tool schemas) and the lines already drawn; nothing is saved until the author applies it.
- **Import a file:** a Swyft form file, or a JSON Schema (2020-12) for the inputs. Imports are checked like any form: supported types only, sizes within limits, no scripts or links. Unsupported types are skipped and listed; context fields are connected to this workflow's steps.
- **Copy from another workflow:** a snapshot of another approval step's form, not a live link.
- **Start blank:** one outcome per line already drawn, or Approve and Reject.
- **Export** a form as a file from the editor.
- **Phase 2:** shared, versioned form templates in Agent Hub.

**2.7 Versioning and runs.** The form is part of the workflow version: reviewed, promoted and exported with it (ADR 0006). A run keeps the form it started with. Steps without a form use a built-in "Approve / Reject" form, so existing workflows and runs in flight behave as today.

**2.8 Rules that stay or are added.**
- Separate approver: the person who started the run cannot decide it.
- The Platform API validates every submitted value against the form's schema and the chosen outcome's required inputs; the client is never trusted. The validator is built in-house for the supported subset, with no third-party JSON Schema library (owner rule: minimise libraries). Imported schemas are mapped onto that subset.
- **Queue-started runs (review, owner 2026-12-02):** an outcome that ends the run Completed sets the queue item to success, with the outcome key as its Result. An outcome that ends the run Cancelled sets a Business failure (not retried), with the outcome key and note as the reason.
- Comments and notes are plain text: no links or markup are rendered, and run-added notes are treated as untrusted text.
- Every decision writes an audit record (outcome, note, non-sensitive values, who, when, from where); sensitive values never reach the audit trail or telemetry.
- Assignee rule, deadline and escalation work as today.
- **Orchestration:** the approval result changes from a fixed decision to a payload carrying the outcome key; the orchestration branches on the outcome key. This is a versioned orchestration change; runs started before it replay unchanged.
- **Publish checks:** every outcome has a line or ends the run; context bindings resolve; later steps only bind to fields the form defines; the schema is valid and within limits.

**2.9 Where it shows.** The Console approval page (and so Swyft Desktop, ADR 0008) renders the form: context facts, inputs, one button per outcome, required markers that change with the chosen outcome, plain errors, and the comment thread.

## 3. Consequences

- **Good:** real decisions instead of yes or no; the approver decides from the facts the author chose; decisions carry data later steps use; a richer audit record; reuses typed schemas, labelled lines and the Console.
- **Cost:** a form editor and renderer; a schema validator on the server; a versioned orchestration change; migration of the approval read model to outcomes; the assistant's suggestion path.
- **Not in phase 1:** shared form templates, conditional fields, attachments, several approvers (any or all), approval by email or mobile.

## 4. Open questions (resolved, owner 2026-12-02)

1. "Ends the run as Completed" **is in phase 1** (for example "No action needed").
2. Comments are visible to **everyone who can see the task**.
3. The assistant's suggestion is available to **business builders too** (it arrives in 17.4b).

## 5. Build order (split in review, owner 2026-12-02)

**17.4a, before the AP demo:**
1. Form model and the in-house validator (schema subset, outcome rules, categories, the deadline outcome); the approval read model with outcomes, categories and comments; audit records; sensitive-value hiding.
2. The versioned orchestration change: outcome payload and branching, with a built-in Approve / Reject form for existing steps.
3. Studio: a simple Context, Inputs and Outcomes editor, labelled outcome lines and publish checks.
4. Console approval page: the form renderer, notes and comment thread (Swyft Desktop gets it for free).

**17.4b, after the AP demo:** import (Swyft form file, JSON Schema), copy from another workflow, export, and the assistant's "Suggest from this workflow".
