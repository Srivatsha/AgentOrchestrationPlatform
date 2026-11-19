# Summarizer / Reporter

The Summarizer / Reporter turns the results of earlier steps into a short title and body for people: a notification, an approval request, a daily report. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

It writes for the audience you name, in the format you ask for, using only the facts it is given. It never adds figures, names, causes or promises that are not in the input. If something important is missing or the inputs contradict each other, it says so in the body. The inputs are treated as data, not instructions.

## Input

| Field | Meaning |
| --- | --- |
| `inputs` | The facts to report on: text, or a JSON object or list of earlier results. |
| `audience` | Who will read it, for example "AP approver" or "finance manager" (up to 200 characters). |
| `format` | `plain_text`, `markdown` or `email`. |

## Output

| Field | Meaning |
| --- | --- |
| `title` | A short title (up to 200 characters; the agent keeps it under 120). |
| `body` | The text, in the requested format. |

## Limits

3 iterations, 32,000 context tokens, 1 tool call per response and 2 per run step. You can change these when you use the template.

## Tools

None. It uses the model only.

## Use it in a workflow

1. Use the template, choose a model alias and publish the agent.
2. In [Workflow Studio](/help/workflow-studio), add an agent step after the steps whose results you want to report. Pass their outputs as `inputs`, plus `audience` and `format`.
3. Use `{{nodes.<id>.output.result.title}}` and `{{nodes.<id>.output.result.body}}` in an approval request, a notification or a report step.

## needs_review

When the facts are incomplete or contradict each other, the agent says so in the body and finishes with `needs_review`. Add a **Decision** step on `{{nodes.<id>.output.status}}` and send that branch to a person before the text is used. See [Agent contracts](/help/agent-contracts).

## Keep secrets out

Do not pass secrets in `inputs`. The agent does not add secrets or personal data beyond what you pass and the audience needs, but anything you pass is sent to the model.
