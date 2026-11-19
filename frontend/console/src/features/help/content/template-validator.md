# Validator

The Validator checks data, for example an extracted invoice, against reference data and rules, and answers `pass`, `fail` or `needs_review` with reason codes. The built-in rule set is accounts-payable invoice matching. It gives a workflow a clear, explainable verdict to branch on. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

It compares a **subject** with the **reference** data and the **rules** you give it. It uses only its input: it has no tools, never invents reference data, and never approves or pays anything. A person or a later step decides what happens next.

## Input

| Field | Meaning |
| --- | --- |
| `subject` | The data to check, for example the output of the [Document Extractor](/help/template-document-extractor). Required. |
| `reference` | Reference data to compare with, for example the purchase order, its receipts and the vendor record. |
| `rules` | Extra rules, as plain sentences, that the subject must satisfy. |

Give `subject`, plus `reference`, `rules` or both.

## Output

`verdict` is `pass`, `fail` or `needs_review`. `findings` is a list with one entry per problem: a `code`, a plain `message`, the `field` concerned, and the `expected` and `actual` values when they apply. A `pass` has no findings.

## The nine reason codes

| Code | Meaning |
| --- | --- |
| `PRICE_MISMATCH` | A line's unit price differs from the purchase order's price for that item by more than 0.01. |
| `QTY_EXCEEDS_RECEIVED` | A line bills more than has been received so far. Partial deliveries are normal: billing what has been received is correct even if it is less than ordered; billing more than received is the error. |
| `PO_NOT_FOUND` | The invoice has no purchase order number, or the reference says that purchase order does not exist. |
| `DUPLICATE_INVOICE` | The reference shows the same vendor and invoice number is already registered. |
| `VENDOR_NOT_FOUND` | The vendor is not in the reference vendor data. |
| `TAX_MISMATCH` | The stated tax differs from the tax implied by the lines by more than 0.05, or the total is not subtotal plus tax within 0.05. |
| `CURRENCY_MISMATCH` | The invoice currency differs from the purchase order currency. It does not convert currencies. |
| `CREDIT_NOTE` | The document is a credit note. A credit note is never passed: it is reported and the verdict is `fail`. |
| `NEEDS_OCR` | The document was a scan that was not read. The verdict is `needs_review` and nothing else is checked. |

Rounding is not an error: a line amount that is one cent off, or a total within 0.05 of the exact sum, still passes.

## Limits

4 iterations, 32,000 context tokens, 1 tool call per response and 2 per run step. You can change these when you use the template.

## Tools

None. The Validator uses the model only and sees only the data you pass it. Fetch the reference data in earlier steps and pass it in `reference`.

## Use it in a workflow

1. Use the template, choose a model alias and publish the agent.
2. In [Workflow Studio](/help/workflow-studio), add steps that read the purchase order and vendor data, then an agent step for the Validator with the extracted invoice as `subject` and the data you read as `reference`.
3. Add a **Decision** step on `{{nodes.<id>.output.result.verdict}}`: `pass` continues, `fail` goes to the exceptions path, and `needs_review` goes to a person.

## needs_review

The Validator chooses `needs_review` when it cannot make a safe decision: the reference data it needs is missing or contradicts itself, the document status is `NEEDS_OCR` or `INCOMPLETE`, or a rule you supplied fits none of the reason codes. When in doubt between `pass` and `needs_review`, it chooses `needs_review`. Its envelope `status` is `needs_review` too, so a Decision on either the verdict or the status works. See [Agent contracts](/help/agent-contracts).
