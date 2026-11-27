# Run a tool as a step

A **Run tool** step calls one [tool](/help/agent-hub) directly, with no model. Use it for mechanical work where you already know the call: fetch the open orders, look up a record, call an API with fixed inputs.

## Run tool or Agent step

| You want | Use |
| --- | --- |
| The same call every time, with inputs you can write down | **Run tool** |
| A model to decide which tool to call, with what, and how many times | **Agent** step |
| To read, judge or summarise what a tool returned | An **Agent** step after the Run tool step |

A Run tool step costs no model calls and gives the same result for the same inputs. An Agent step is more flexible, but it is slower and its choices vary. A common pattern is Run tool to fetch the records, then an Agent step to reason about them.

## Add and set up the step

1. In Workflow Studio, add **Run tool** from the palette (under **Actions**).
2. Under **Config**, choose the **Tool**, then a **Tool version**. Only **Published** versions can be chosen. There is no "latest": the step always runs the exact version you pinned.
3. Under **Input**, fill in the tool's inputs. The fields come from the tool's input schema. A required input has a star. For a tool made from a database **query**, each input is shown as **@name** with its type in words (**whole number**, **number**, **text**, **true or false**, **date**, **date and time**, **ID**) and **required**. Each field has **Insert binding**, so a value can come from the workflow input, an earlier step or an asset. A value that is a single binding keeps its type (a number stays a number).
4. Optionally set **Max records** (1 to 1,000). It can only lower the cap the tool and its connection already have, never raise it.

The fields write one `name = value` line each into **Arguments as lines**. You can edit the lines directly, for example for an input the form cannot draw (an object or a list). At most 50 lines.

## Inputs from bindings, and text that looks like a number

An input of a query tool usually comes from a binding, for example `vendorId = {{item.VendorId}}` inside a **For Each** over rows read earlier, or `{{input.invoiceId}}`. The value is passed to the database as a typed parameter, never pasted into the query text. Values that arrive from files and e-mails are text, so the step accepts text for a **whole number**, **number** or **true or false** input when it is exactly that:

- whole number: digits only with an optional leading minus, up to 18 digits (`1042`, `-7`);
- number: digits with an optional decimal point and fraction (`12.5`), no thousands separator, no exponent;
- true or false: `true` or `false` in any case.

Anything else (spaces, `1,042`, `1e3`, `+5`, `0x10`, `yes`, `1` for true) fails the step with *Input vendorId must be a whole number.* and is not retried; the message names the input and the type, never the value. When you type a literal that does not fit, the field shows a warning straight away; a binding is never warned about, because its value is only known when the run happens.

## What the tool fixes

A tool can fix some of its parameters when it is published. Those are not offered in the step, and a line that sets one is refused: the person who published the tool decided them, and a step cannot change them.

## A newer version

When the tool has a newer Published version, the editor says so and offers **Switch to vN**. The step stays on its pinned version until you choose to switch. Check the new version's inputs after switching, because they may have changed.

## The result

The step's output holds:

- `summary`: `rowCount`, and for a large result the `columns`. A **Documents** tool also puts its `document` facts here (see [Read a PDF document](/help/read-a-document)).
- `sample`: the records. All of them for a small result, the first 50 for a large one. For a query tool the editor shows **sample (the declared columns)** under **Output**, read from the version the tool is pinned to (when it cannot be read it just says **sample**).
- `artifactRef`: the id of the stored full result when it was too large to return inline, otherwise empty.
- `truncated`: true when the tool had more records than the cap allowed (at most 1,000 per call).

Later steps read these with **Insert binding**, for example `{{nodes.fetch.output.sample}}`. To hand a large result to an Agent step, bind its input to the artifact reference; the agent receives a summary and a sample, never the whole file. In a run's step details, a large result shows **Download full result** (you need permission to download artifacts). See [Results and artifacts](/help/connector-results).

## When it fails

A step that cannot run fails with a code at the start of its message, and is not retried (nothing was sent):

| Code | Meaning |
| --- | --- |
| `TOOL_VERSION_NOT_PUBLISHED` | The pinned version is a draft. Publish it, or pin a Published version. |
| `TOOL_ARCHIVED` | The tool was archived. Pin a version of a current tool. |
| `TOOL_VERSION_NOT_FOUND` | The version does not exist, or is a project tool from another project. |
| `OPERATION_NOT_AVAILABLE` | The tool's operation cannot run (planned, internal or without a runtime). |
| `CONNECTION_CHANGED` | The tool's connection changed since the tool was published, or is not active. Publish a new tool version. |
| `MAX_RECORDS_INVALID` | Max records is not a whole number from 1 to 1,000. |
| `TOOL_PIN_INVALID` | The tool or version is not an exact id (a binding or "latest" is not allowed). |

A timeout, a refused connection or a rate limit can be retried: set **Max attempts** on the step. A failed step follows its failure edge when it has one; otherwise the run ends **Failed**.

## Governance

A Run tool step is held to the same rules as an agent's tool call: the tool must be Published, its connection is the one approved when the tool was published, fixed parameters apply, and the outbound rules and the 1,000-record cap are the same. Promoting a workflow checks every Run tool step again.
