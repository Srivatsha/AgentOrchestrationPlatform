---
name: build-calculate-step
description: Tier 10 (owner, 2026-11-29; AP milestone and Swyft Demo gap G16/G17) - a deterministic "Calculate" workflow step (named values from expressions over bindings, arithmetic, row aggregates, comparisons) and Decisions that compare two values, on one shared expression engine that agents will later get as a Calculate capability.
---
<!-- File: SKILL.md. Build brief for the Calculate step and two-value decisions. Mockup approved by the owner 2026-11-29: https://claude.ai/artifact/7q5bmu3JmhyRr22tX8cSmg -->

# Build: Calculate step and two-value decisions

## Why
Accounts payable is tolerance maths: price variance against the PO, received quantity against billed, totals across receipt lines. Workflows cannot compute today. A Decision compares one value only to a fixed constant (ExpectedValue is not bindable), and there is no arithmetic or aggregate. The Swyft Demo hero workflow, "4. Exception Resolver", has marked placeholders waiting for this step (gaps G16 and G17 in `.claude/demo-projects-brief.md`).

## Owner decisions (2026-11-29)
- The step is called **Calculate**. Its one property is **Values to calculate**: one line per value, written `name = expression`. A later line can use an earlier name.
- Functions in this chunk:
  - `+ - * /` and brackets;
  - `abs`, `round(x, digits)`, `min`, `max`;
  - `sum(list, "Field")`, `count(list)`, `avg(list, "Field")` over rows;
  - `== != < <= > >=`, plus `and`, `or`, `not`;
  - text join;
  - `days(dateA, dateB)` for the days between two dates.
- The run page shows **results only** (name and value), not the expressions. Expressions are visible in the step details and timeline that already exist.
- Agents get the same engine later as a built-in **Calculate capability** (step 17a/17b). That is out of scope here, but the engine must be a separate component the Harness can call.

## Scope
1. **Expression engine** (new component, Domain/Application only, no third-party parser; owner rule: minimise third-party libraries):
   - **Parsing:** a hand-written tokenizer and recursive-descent parser over the grammar above.
   - **Types:** decimal numbers (System.Decimal, never double, so money does not drift), text, yes/no, dates, and lists of rows from bindings.
   - **Bindings:** `{{...}}` bindings resolve through the existing binding resolver before evaluation. Names refer to earlier lines.
   - **Limits:**
     - **Never executes code.** No reflection, no dynamic compilation, no member access beyond the defined functions, no loops or recursion in the language.
     - **Size bounds:** expression length 2,000 characters, 50 lines per step, nesting depth 32, list size 10,000 rows. Results are capped at the step output cap.
     - **Clear failures:** division by zero, a missing value, a type mismatch (text in arithmetic) or an unknown name fails the step with a plain message naming the line and the reason. These failures are `Validation`, not retried, and take an On error line if the step has one.
     - **Rounding:** round half away from zero, documented. Dates are ISO 8601, UTC.
   - **Pure and deterministic:** the same inputs always give the same result, with no clock and no I/O. It is safe to run inside orchestration if needed, but it runs in the node executor like transform steps.
2. **Calculate node type** `transform.calculate` (display "Calculate", category Action):
   - It goes in `NodeTypeDescriptorCatalog`, with the Studio fixture regenerated. Studio must match the catalog exactly.
   - Output: an object of the named values, bindable as `{{nodes.<id>.output.<name>}}`.
   - Studio settings panel as in the mockup:
     - the Values to calculate editor, with "Insert value from a step";
     - a live check that parses each line and lists the outputs and their types;
     - "Try it with sample values", evaluated in the Console with a TypeScript port of the same grammar, sharing the test vectors;
     - the "What you can use" list;
     - the failure note.
   - Promotion validation parses every line and refuses unknown names and functions, with the line number.
3. **Decision compares two values:** the Decision's compare-with value can be a binding ("Another value from the run"), next to "A fixed value". Both sides go through the same comparison rules as the engine, so numbers compare numerically. Existing decisions keep working unchanged.
4. **Run page:** the Calculate step's details show a results table (name, value). Expressions are not shown there.
5. **Help:** a new section in the Workflow Studio help page with examples (price variance, received sum, short quantity, days to resolve). Update `docs/platform-status.md` and add an entry to `docs/implementation-log.md`.

## Out of scope
- The agent Calculate capability (step 17).
- User-defined functions, loops and variables across steps.
- Currency conversion.
- Statistical functions beyond sum, count and avg.

## Orchestration and replay
If evaluation happens in an activity (node executor), no orchestration change is needed. If any routing changes (the Decision binding), follow the run-input flag pattern of build-run-failure-status (default off, set by the Gateway dispatcher) so runs in flight replay unchanged. Merge-time rule: the full AgentRunner suite.

## Tests (Definition of Done)
- **Engine unit tests, one shared JSON file of test vectors** used by both the C# engine and the TypeScript Studio port, so the two agree. The vectors cover:
  - every operator and function;
  - decimal precision (0.1 + 0.2 = 0.3);
  - rounding;
  - division by zero;
  - a missing value;
  - a type mismatch;
  - an unknown name;
  - each limit at and over its bound;
  - an empty list for sum, count and avg;
  - date differences.
- **Adversarial tests:** deeply nested brackets, very long input, unusual Unicode digits and operators, and binding values that look like expressions (a binding's text is a value, never re-parsed as an expression). Each finishes fast and fails cleanly.
- **Node executor tests,** plus a real DTF test: Calculate feeds a Decision comparing two values, running both the Yes and No paths.
- **Promotion validation tests.**
- **Console:**
  - settings panel, live check and sample evaluation;
  - Decision "Another value from the run";
  - run page results table.
- **Reviews:** Security Engineer, mandatory (parser hardening, resource limits, no code execution), and QA, mandatory.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only;
  - fixed test tenants and users, never new ones;
  - header and doc comments with "Steps:";
  - NLog only;
  - never log expression values that could carry personal data, only line numbers and reason codes;
  - no AI mention in commits;
  - never push, never merge.
- Isolation recipe: a worktree `C:\wt\calc`, branch `feat/calculate-step`, ports 63xx.
- No migration expected. If one is needed, take the next free number at finish.

## Owner scope addition (2026-11-29, after the mockup)
- **C#- and Excel-style aliases** on the same safe engine. Models write these forms reliably, so this mainly serves AI-written expressions:
  - `&&`, `||`, `!` and `cond ? a : b`;
  - `Math.Abs/Round/Min/Max`;
  - `IF/ROUND/ABS/MIN/MAX/SUM`;
  - LINQ-style row aggregates `rows.Sum(r => r.Field)`, `Count()`, `Average`, `Any`, `All`. The lambda body is one simple expression over row fields and constants.
  - Allow-listed string helpers and format strings.
  - Nothing executes code. Real C# (Roslyn scripting) was rejected: no safe sandbox in .NET, tenant code beside credentials, a heavy dependency and replay risk.
- **Errors an assistant can act on:** line, column, code, message and suggestion, returned as structured objects too.
- **Follow-up (not this chunk):** a "describe it" assistant in the Calculate panel and from the Assistant tab. The person describes the value in plain words, the assistant proposes lines using real bindings by name, and the panel shows them with sample results; Apply stays the person's. A light editor (colouring and error underlines) only, no heavy autocomplete. Mockup first. Agents get the same engine as the Calculate capability in step 17.
