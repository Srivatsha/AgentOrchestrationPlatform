<!-- File: OUTCOME-FORMAT.md. The run-outcome file the AP workflow (or a script reading its runs) produces, and how the lab scorer
     (scripts/demo-lab-score.ps1, demo-lab/scoring) compares it with the invoice generator's manifest.json. Development only. -->

# Run-outcome file format and scoring

## What the scorer compares

The invoice generator writes `manifest.json` next to the PDFs it generates (`demo-lab/.local/sent/<batch>/manifest.json`). It is the answer
key: per invoice the true vendor, invoice number, PO, amounts, line count, case type, expected route and expected reason codes.
The workflow reports what it actually did in an **outcome file**. `scripts/demo-lab-score.ps1` compares the two.

```powershell
scripts\demo-lab-score.ps1 -Outcomes outcomes.json                    # newest batch under demo-lab/.local/sent
scripts\demo-lab-score.ps1 -Outcomes outcomes.json -Manifest demo-lab\.local\sent\B1118120000\manifest.json
scripts\demo-lab-score.ps1 -FromPayments                              # read ap.ApprovedPayments instead of a file
scripts\demo-lab-score.ps1 -Outcomes demo-lab\scoring\sample-outcomes.json -Manifest demo-lab\scoring\sample-manifest.json   # the sample
```

It prints routing accuracy per case type, reason code accuracy, extraction field accuracy, the touchless rate and the approver override
rate, and writes the machine-readable summary (default `demo-lab/.local/score/summary.json`).

## The outcome file (JSON, UTF-8)

Either an object with an `outcomes` array (preferred) or a bare array of the same entries.

```json
{
  "batch": "S1",
  "outcomes": [
    {
      "file": "V1002_INV-S1-0001.pdf",
      "invoiceNumber": "INV-S1-0001",
      "route": "auto_approved",
      "reasonCodes": [],
      "extracted": {
        "vendorCode": "V1002", "vendorName": "Nimbus Computing GmbH", "invoiceNumber": "INV-S1-0001", "poNumber": "PO-100010",
        "currency": "EUR", "subtotal": 1000.00, "tax": 190.00, "total": 1190.00, "lineCount": 1
      },
      "decidedBy": "validator",
      "approverOverride": false,
      "runId": "run-0001"
    }
  ]
}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `file` | string | PDF file name as in the manifest (`VENDORCODE_INVOICENUMBER.pdf`). The preferred way to identify the invoice. |
| `invoiceNumber` | string | Used when `file` is absent or not in the manifest, and only when the number is unique in the manifest. |
| `route` | string, required | `auto_approved` (paid without a person), `exception` (sent to a person for approval), or `rejected` (refused). Also accepted: `auto_approve`. |
| `reasonCodes` | string[] or null | The reasons the Validator gave. `[]` means none. `null` or absent means "not reported": reasons are then not scored for this invoice. |
| `extracted` | object or null | What the Document Extractor read (all fields optional; a missing field counts as not extracted). |
| `decidedBy` | string | Who made the final decision: `validator` for auto-approval, otherwise the approver's user name. Informational. |
| `approverOverride` | boolean | `true` when the approver disagreed with the Validator (for example approved an exception, or rejected what the Validator passed). Default `false`. |
| `runId` | string | The platform run id. Informational. |

`extracted` fields: `vendorCode`, `vendorName`, `invoiceNumber`, `poNumber`, `currency`, `subtotal`, `tax`, `total` (numbers; text such as `"1190.00"` is also read), `lineCount` (integer).

## How scoring works

- **Matching.** Each outcome is matched to a manifest entry by `file`, else by `invoiceNumber`. An outcome that matches nothing is listed as *not in the key* and not scored.
  If two outcomes match the same invoice, the last one counts and the duplicate is reported.
- **Missing invoices.** A manifest invoice with no outcome is **missing**: it counts as wrong in routing, reasons and every extraction field, and is listed by name.
- **Routing.** The manifest's `expectedOutcome` is `auto_approve` or `exception`. Expected auto-approve is correct only for `auto_approved`.
  Expected exception is correct for `exception` or `rejected` (the invoice was not paid automatically). Accuracy per case type = correct / invoices in the key.
- **Reason codes.** The set of codes must equal the manifest's expected reasons (case-insensitive, order ignored). Expected none means the run must report none.
- **Extraction.** Seven fields per invoice, each right or wrong: `vendor` (vendor code **or** vendor name matches), `invoiceNumber`, `poNumber`
  (`-`, `n/a`, `none` and empty all mean "no PO"), `subtotal`, `tax`, `total` (within half a cent), `lineCount`.
  Invoices without a text layer (the scanned case type, manifest `hasTextLayer: false`) are excluded from extraction scoring, because the correct result is NEEDS_OCR, not fields.
- **Touchless rate** = invoices routed `auto_approved` / invoices with an outcome. The summary also gives the rate the answer key expects, the number of
  *false auto-approvals* (auto-approved but the key expects an exception: the dangerous error) and *missed auto-approvals*.
- **Override rate** = outcomes with `approverOverride: true` / outcomes a person reviewed (`exception` or `rejected`).

## Reading `ap.ApprovedPayments` (`-FromPayments`)

The payments sink only holds invoices that were approved. The scorer maps a row to an outcome as follows: `decision = auto_approved` gives route `auto_approved`,
`approved_after_review` gives route `exception`; the extracted fields are what the row stores (vendor code, invoice number, PO, amount as `total`, currency);
reason codes are not stored (not scored); `approverOverride` is `false`. Invoices that were rejected, or are still waiting, have no row and show as missing.
Use an outcome file when you need reasons, overrides and rejections.

## The summary JSON

`summary.json` (camelCase) has `schemaVersion`, `expected`, `found`, `missing`, `unexpected`, `duplicateOutcomes`, `routingAccuracy`, `reasonAccuracy`,
`byCaseType` (per case type: `expected`, `found`, `missing`, `routeCorrect`, `routingAccuracy`, `reasonCorrect`, `reasonAccuracy`), `extractionEligible`,
`extractionExcludedNoTextLayer`, `extractionAccuracy`, `extractionFields` (per field: `correct`, `total`, `rate`), `touchlessRate`, `expectedTouchlessRate`,
`falseAutoApprovals`, `missedAutoApprovals`, `humanReviewed`, `overrides`, `overrideRate`, `missingInvoices`, `unexpectedOutcomes`, `wrongRoutes`. Rates are fractions from 0 to 1
(rounded to four decimals); `touchlessRate` and `overrideRate` are `null` when their denominator is zero.

## The sample

`sample-manifest.json` (six invoices) with `sample-outcomes.json` (five outcomes) scores to: 6 expected, 5 found, 1 missing (the multi-page invoice);
routing 50 percent (the partial delivery was sent to review although it should pass, and the credit note was auto-approved although it should go to a person);
extraction 24 of 35 fields (the scanned invoice is excluded, the missing invoice counts as wrong); touchless rate 40 percent; 1 false auto-approval;
override rate 33.3 percent. A unit test asserts these numbers.
