# Agent contracts

A **contract** says what an agent takes in and what it hands back, in named, typed fields instead of free text. With a contract, one agent's answer can feed the next agent's input, Studio can check the wiring before a run, and a wrong shape is caught early instead of failing in the middle of a run.

A contract is optional. An agent without one works exactly as before: it takes text and answers text.

## Input schema and output schema

Each agent version can declare two [JSON Schemas](/help/agent-hub#edit-an-agent), both set in the Agent Hub on the agent editor, under **Input and output**:

- **Input schema**: the fields a workflow step supplies to the agent. Its top level must be an object.
- **Output schema**: the shape of the agent's **result**.

Each one is a **field list**: one row per field with its name, type, required and description. **More options** on a row holds allowed values, a pattern, shortest and longest length, smallest and largest value, "may be empty", and "refuse fields that are not listed". An object, or a list of objects, can hold fields of its own, to any depth. Keywords the list does not edit (for example a format, a minimum item count, a reference to a shared definition, or a rule that one of several fields is needed) are kept exactly as written and named under the field, so opening a schema and saving it again changes nothing. The same schema is also available as JSON text under **Advanced**; editing either one updates the other. Only a schema whose top level is not an object schema opens as JSON, with a plain explanation. **Load example** fills in a starting point: a Document Extractor (invoice fields: vendor, invoiceNumber, poNumber, currency, lines, subtotal, tax, total) or a Validator (a verdict with findings). They are templates to edit, not built-in agents.

Schemas are checked for JSON syntax as you type. When you save, the server checks them as JSON Schema and refuses one it cannot enforce. The problem is shown under that schema with its path, for example `$.properties.total.type`. A schema must not contain secrets; one that looks like it does is refused.

**Schemas are frozen once a version is published.** To change a contract, save a new draft and publish it as the next version. The agent editor shows any version's schemas read-only under **Version contract**, and **Compare versions** shows both schemas line by line.

## The result envelope

An agent with an output schema answers in one envelope, whatever its own fields are:

| Field | Meaning |
| --- | --- |
| `status` | `succeeded`, `needs_review` or `failed` |
| `result` | The agent's answer, matching its output schema |
| `summary` | One or two sentences about the outcome |
| `artifacts` | References to files or data the agent produced (a name and a reference, never the contents) |
| `evidence` | What the agent looked at or did |
| `issues` | Problems the agent reports |
| `confidence` | The model's own confidence from 0 to 1. It is reported by the model and is not calibrated, so do not treat it as a probability |

An agent without an output schema answers `{ text }`.

## submit_result and the one repair attempt

The agent gives its answer by calling a built-in tool named **submit_result**. The platform checks the answer against the envelope and your output schema.

- If it does not match, the agent is sent the problems and gets **one repair attempt**.
- If the second answer still does not match, the step fails with a **Validation** error and is not retried: retrying would not change the outcome.
- **submit_result counts toward the agent's tool-call limits** (per response and per run step), so leave room for it when you set them.
- The result is redacted in step details like any other tool output.

Before the model is called at all, the input the step supplies is checked against the input schema. A mismatch fails the step with **Validation** and the model is never called.

## needs_review is wired by you

An agent can finish with `status` set to `needs_review` when it is unsure or found something a person should look at. The step still succeeds. **Nothing is routed automatically.** To act on it, add a **Decision** step after the agent and test `{{nodes.<id>.output.status}}`, then send the `needs_review` branch wherever you want it (for example to an approval).

Studio warns when an agent step with an output schema has no Decision after it that tests its status: "needs_review is not handled", naming the step. It is a warning and never blocks saving.

## Typed bindings in Studio

When an agent step pins a version with an output schema, **Insert binding** on a later step offers that agent's real fields instead of a flat list:

- `status`, `summary`, `confidence`
- `result.<field>`, including nested fields (`result.vendor`) and list items (`result.lines[0].amount`)
- `artifacts[0].ref`

An agent without an output schema offers `text` and the envelope fields only. Bindings to workflow input, assets and loop items are not typed, and Studio never warns about something it cannot know.

An agent step whose pinned version has an input schema shows **one row per input field**, with the type and a star on required fields. Each row takes a value or **Insert binding**, and **Optional** leaves the field out when the path is missing. **Edit as JSON** shows the same thing as the `InputBindings` object. A value that is exactly one binding keeps its type: a number stays a number. An agent without an input schema keeps the **Task input** text box.

If a binding's type is known and cannot fit the field it feeds (a text field into a number input, for example), the validation panel shows a **type mismatch** warning. An integer fits a number field and the other way round.

## The Map Data node

**Map Data** (under **Flow control**) reshapes earlier outputs into one new JSON object with no model and no code. Use it when one agent's result must become the next agent's input and the field names differ. It never retries because it is a pure computation.

- **Mapping** is a JSON object. A string that is exactly one binding keeps its type; any other string is text; numbers, true, false and null are literals; objects and lists can nest up to 8 levels. At most 64 KB and 300 values.
- A path that does not exist fails the step with a Validation error. Write `{"$optional": "{{nodes.x.output.result.poNumber}}"}` to leave the field out instead.
- **Output schema** (optional) is a JSON Schema for the mapped object. When set, later steps that bind to the Map Data step are checked against it, and the picker offers its fields.

The Mapping box checks the JSON as you type and has its own **Insert binding**.

## AGENT_INPUT_MISMATCH

When you promote a workflow version, the platform checks every agent step whose pinned version has an input schema against that schema as it is now. **AGENT_INPUT_MISMATCH** means one of these, and the problem names the step and the input field:

- a required field is not supplied,
- a field is supplied that a closed schema (`additionalProperties: false`) forbids, or
- a field is bound to a value of a type that cannot fit.

To fix it, open the step, set the named field (or remove the extra one), save a new version and promote that. It can also appear after you switch a step to a newer agent version whose input schema changed: check the step's input rows after switching. Where a type cannot be known (workflow input, assets, loop items, a step with no declared schema) the check accepts the binding, and the run-time check before the model call is the final guard.

See also [Agent Hub](/help/agent-hub) and [Workflow Studio](/help/workflow-studio).
