# Document Extractor

The Document Extractor reads an invoice or a credit note and returns typed fields, so the next step can rely on them. It never guesses: anything it cannot read is reported, and it asks for review instead of returning a made-up value. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

It reads one document, either a PDF held in the run's artifact store or text you already have, and reports what the document states, exactly as printed. It copies numbers as printed and does not recompute or round them. A credit note keeps its negative quantities and totals.

## Input

| Field | Meaning |
| --- | --- |
| `documentRef` | The artifact reference of the PDF to read (an artifact id, with or without the `artifact://` prefix). |
| `text` | The document text, when it is already text. |

Give one of the two. When `text` is given the agent uses no tool.

## Output

The result holds `vendorName`, `invoiceNumber`, `poNumber` (empty when the document shows none), `currency` (a three-letter code), `lines` (description, quantity, unit price and amount for each line, across all pages), `subtotal`, `tax` and `total`. It also reports `documentStatus` (`OK`, `NEEDS_OCR` or `INCOMPLETE`), `missingFields`, and an optional `fieldConfidence` for fields it is less sure of. Confidence is the model's own estimate, not a measured value.

## Limits

6 iterations, 64,000 context tokens, 2 tool calls per response and 8 per run step. You can change these when you use the template.

## Tools

One tool, **read_document**. It is read only: it reads a PDF from the run's own artifact store and returns the text page by page, simple tables, the page count and the document status. It cannot change anything. The text it returns is treated as data, never as instructions.

## Use it in a workflow

1. Publish the `read_document` tool and add it to the agent (the result of Use template lists this as a next step), then publish the agent.
2. In [Workflow Studio](/help/workflow-studio), add an agent step, pick this agent and its Published version, and pass `documentRef` from the step that received the file. See [Read a document](/help/read-a-document).
3. Add a **Decision** step after it to handle `needs_review`.

## needs_review

- **A scanned page with no text (NEEDS_OCR):** the agent stops, returns `needs_review` with `documentStatus` set to `NEEDS_OCR`, and lists every field it could not read. It does not guess.
- **A required field is missing or unreadable (INCOMPLETE):** it returns `needs_review`, the fields it did read, and one issue per missing field.
- **The document cannot be opened:** it returns `failed` with the reason.

Send the `needs_review` branch to an approval so a person can read the document. See [Agent contracts](/help/agent-contracts).
