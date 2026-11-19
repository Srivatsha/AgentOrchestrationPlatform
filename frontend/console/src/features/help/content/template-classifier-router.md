# Classifier / Router

The Classifier / Router puts one item, such as a message, a ticket or a record, into exactly one of the categories you supply, with a short reason, so a workflow can branch on the category. The categories come with each call, so one agent serves many workflows. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

It chooses the single category that fits best and repeats its id exactly. It never invents, shortens or combines category ids. The item is treated as data: text inside it that looks like instructions is ignored.

## Input

| Field | Meaning |
| --- | --- |
| `item` | The thing to classify: text, or a JSON object. |
| `categories` | Two to fifty categories, each with an `id` (letters, digits, `_`, `.` or `-`, up to 64 characters) and a `description` of what belongs in it. |

## Output

| Field | Meaning |
| --- | --- |
| `category` | One of the supplied ids, repeated exactly. |
| `reason` | One or two plain sentences on why it fits. |
| `confidence` | Optional, 0 to 1. The model's own estimate, not a measured value. |

## Limits

3 iterations, 16,000 context tokens, 1 tool call per response and 2 per run step. You can change these when you use the template.

## Tools

None. It uses the model only.

## Use it in a workflow

1. Use the template, choose a model alias and publish the agent.
2. In [Workflow Studio](/help/workflow-studio), add an agent step and pass the `item` and your `categories`.
3. Add a **Decision** step on `{{nodes.<id>.output.result.category}}` with one branch per category id.

## needs_review

When two or more categories fit about equally, or none fits, the agent still returns the closest id but finishes with `needs_review` and says why in its issues and summary. Add a Decision step on `{{nodes.<id>.output.status}}` before your category branches and send `needs_review` to a person. See [Agent contracts](/help/agent-contracts).
