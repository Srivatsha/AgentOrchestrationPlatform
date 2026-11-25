# AP demo lab (phase 1 and phase 2a)

A simulated accounts-payable environment for the AgentOrchestrationPlatform: a fake ERP database with a REST API (read-only except for the
approved-payments sink), a test mail server with an AP inbox and a notifications mailbox, a fake supplier portal, a generator of invoice PDFs with
known problems, and a scorer that compares the workflow's results with the generator's answer key.
Phase 1 is the lab; phase 2a adds more case types, volume sends, the payments sink, the notifications mailbox and the scorer.
The reference workflow ("AP invoice exceptions") and the metrics view are later phases and are not built yet.

**Development only.** The lab holds fake data, uses generated throwaway secrets and weak-by-design test servers. Never run it outside a
developer machine. The ERP API and the portal refuse to start unless `ASPNETCORE_ENVIRONMENT=Development` (the scripts set it), everything
binds to `127.0.0.1`, and nothing in the lab is wired into the platform's own services or databases.

## What is in it

| Part | Folder / file | How it runs |
| --- | --- | --- |
| ERP database `DemoLabErp` (vendors, purchase orders and lines, goods receipts, invoice register, and the `ap.ApprovedPayments` sink) | `demo-lab/erp-db` | on the local SQL Server `.\SRI` (Windows auth), or the optional container |
| Mock ERP REST API (read-only; it reads the payments sink but never writes it) | `demo-lab/erp-api` | local dotnet process, published to `demo-lab/.local/publish` |
| Outcome scorer (`scripts/demo-lab-score.ps1`) | `demo-lab/scoring` | run by the script; format in `demo-lab/scoring/OUTCOME-FORMAT.md` |
| Supplier portal (login, invoice list, PDF download) | `demo-lab/supplier-portal` | local dotnet process |
| Invoice generator (PDFs plus `manifest.json`) | `demo-lab/invoice-generator` | run by the scripts |
| Test mail server (smtp4dev) | `docker-compose.demo-lab.yml` | container, profile `demo-lab` |
| Optional SQL Server container | `docker-compose.demo-lab.yml` | container, profile `demo-lab-mssql` |
| Scripts | `scripts/demo-lab-*.ps1` | PowerShell 5.1 or later |

Nothing starts by default: every container carries a compose profile, and the apps only run when `demo-lab-up.ps1` starts them.

## Ports (all on 127.0.0.1)

| Port | What |
| --- | --- |
| 6610 | ERP API |
| 6620 | Supplier portal |
| 6625 | Mail server, SMTP in (container port 25) |
| 6626 | Mail server, IMAP in plain text (container port 143); for the lab's own tools only. Email intake refuses it |
| 6628 | IMAPS (implicit TLS) for email intake: `imaps-proxy` in front of 6626, lab certificate in `.local/imaps` |
| 6627 | Mail server, web UI and REST API (container port 80) |
| 6633 | Optional SQL Server container (container port 1433) |

## Accounts and secrets

Secrets are generated on first start into **`demo-lab/.local/demolab.env`** (git-ignored, `KEY=VALUE` lines). Nothing secret is committed and the
scripts never print secrets unless you pass `demo-lab-up.ps1 -ShowSecrets` (which includes the payments writer and notifications passwords).

| What | User name | Secret (key in `demolab.env`) |
| --- | --- | --- |
| ERP API | none; header `X-Api-Key` | `DEMOLAB_ERP_API_KEY` |
| Read-only SQL login (used by the API and the generator) | `demolab_reader` | `DEMOLAB_READER_PASSWORD` |
| Payments writer SQL login (the workflow's payments sink; INSERT and SELECT on `ap.ApprovedPayments` only) | `demolab_payments_writer` | `DEMOLAB_PAYMENTS_WRITER_PASSWORD` |
| Supplier portal | `ap-clerk` (buyer side: every vendor's invoices, as an AP team sees them on a supplier network); `supplier1` to `supplier4` (vendors `V1001` to `V1004` only) | `DEMOLAB_PORTAL_PASSWORD` (same for all four) |
| AP mailbox (IMAP) | `ap-invoices@demo.local` | `DEMOLAB_MAIL_PASSWORD` |
| Notifications mailbox (IMAP) | `ap-notifications@demo.local` | `DEMOLAB_NOTIFICATIONS_PASSWORD` |
| Optional SQL container `sa` | `sa` | `MSSQL_SA_PASSWORD` (generated when `-UseContainerSql` is used) |

The mail server accepts mail on SMTP without authentication (anyone local can send). The IMAP users above are how a reader logs in to the AP inbox and to the
notifications mailbox.

**Notifications mailbox.** `ap-notifications@demo.local` is a second mailbox for the messages the AP workflow sends out (approver requests, rejection notices).
Mail addressed to it lands in the **ap-notifications** mailbox in the mail UI and is read over IMAP (`127.0.0.1:6626`, user `ap-notifications@demo.local`, password
`DEMOLAB_NOTIFICATIONS_PASSWORD`) or through the REST API (`/api/messages?mailboxName=ap-notifications`). It is local only, like the rest of the mail server.
`demo-lab-smoke.ps1` delivers one message to it and reads it back. `demo-lab-reset.ps1` empties both mailboxes.

## Start and stop

```powershell
scripts\demo-lab-up.ps1                    # mail container, DemoLabErp on .\SRI, ERP API, portal; safe to run again
scripts\demo-lab-up.ps1 -UseContainerSql   # same, but the SQL Server container on 6633 instead of .\SRI
scripts\demo-lab-down.ps1                  # stop apps and containers, keep the database
scripts\demo-lab-down.ps1 -RemoveData      # also remove container volumes
scripts\demo-lab-down.ps1 -DropDatabase    # also drop DemoLabErp and the demolab_reader and demolab_payments_writer logins
```

**A second lab next to yours (side ports).** Every port, the compose project and the database can be overridden with environment variables, so a worktree or a test run
does not touch a running lab: `DEMOLAB_ERP_PORT` (6610), `DEMOLAB_PORTAL_PORT` (6620), `DEMOLAB_SMTP_PORT` (6625), `DEMOLAB_IMAP_PORT` (6626), `DEMOLAB_MAIL_UI_PORT` (6627),
`DEMOLAB_SQL_PORT` (6633), `DEMOLAB_COMPOSE_PROJECT` (demolab) and `DEMOLAB_DATABASE` (DemoLabErp). The database guard still applies: only `DemoLabErp` and
`DemoLabErpTest_<letters, digits, underscores>` are accepted. A test database gets its own test-suffixed SQL logins (`demolab_reader_test_<suffix>`,
`demolab_payments_writer_test_<suffix>`), because SQL logins are server-wide and the real ones must never be altered. Each folder has its own `demo-lab/.local`, so its secrets
and PID files are separate.

Git Bash: `scripts/demo-lab-up.sh` and `scripts/demo-lab-down.sh` are thin wrappers that pass their arguments to the PowerShell scripts. The other
scripts have no bash twin (they are PowerShell only).

What `demo-lab-up.ps1` does: checks Docker; publishes the four projects (Release) to `demo-lab/.local/publish/<name>` when stale; generates the
secrets; starts the mail container and waits (bounded) for its ports; creates `DemoLabErp` if missing (it refuses any other database name); seeds it and
creates the read-only login; starts the ERP API and portal with their PIDs and logs in `demo-lab/.local/run/`; checks `/api/v1/health` and the portal login page.
The scripts locate the repo from their own folder, so they work from a worktree or the main folder. They stop only the processes recorded in the PID files, never by name.

Without the scripts (mail server only): `docker compose -f docker-compose.demo-lab.yml --profile demo-lab up -d`. With the SQL container:
`--profile demo-lab --profile demo-lab-mssql` and `MSSQL_SA_PASSWORD` set (a plain `config` check needs no variables; an empty sa password makes SQL Server refuse to start).

### Memory

This machine's SQL Server is capped at 4 GB and has crashed under memory pressure, so the default is one extra small database (`DemoLabErp`) on the instance that is
already running, not another server. The optional container is limited to 2 GB (`MSSQL_MEMORY_LIMIT_MB=1536`) and the mail container to 256 MB; use the
container only when you cannot use the local instance, and not while the platform's own database is under heavy load.

## Send invoices and drop them on the portal

```powershell
scripts\demo-lab-send-invoices.ps1 -Count 20     # generate 20 PDFs and email them to ap-invoices@demo.local
scripts\demo-lab-portal-drop.ps1 -Count 12       # generate 12 PDFs and put them in the supplier portal
scripts\demo-lab-send-invoices.ps1 -Count 500 -PerMinute 60   # volume: 500 emails, evenly paced at 60 a minute
scripts\demo-lab-portal-drop.ps1 -Count 100 -PerMinute 30     # paced portal drop
scripts\demo-lab-score.ps1 -Outcomes outcomes.json            # score the workflow's results against the newest manifest
scripts\demo-lab-smoke.ps1                       # check everything above end to end (expects the lab up)
scripts\demo-lab-reset.ps1                       # empty both mailboxes and the portal, reseed ERP data, leave the lab running
```

`-Count` accepts 1 to 1000 (default 20). `-PerMinute` is optional and must be a positive number: without it the send is unpaced (500 emails take about 6 seconds here);
with it the sends are scheduled evenly (email n leaves no earlier than n times 60 / PerMinute seconds after the start, so the average rate holds even when a send is slow).
The mail container keeps up to 2000 messages. A batch holds at most 25 `duplicate` invoices (the ERP register has 25 invoices to duplicate, and a duplicate needs a distinct
one); any further planned duplicates in a large batch are generated as `clean`, which the manifest and the printed counts show.

Every send uses a new batch token (so invoice numbers never collide with earlier sends) and writes the PDFs and `manifest.json` to
`demo-lab/.local/sent/<batch>/`. Both scripts print counts per case type and the manifest path. `-Seed N` makes a run repeatable.
Vendors are picked from the whole ERP, so a portal drop spreads invoices across many vendor folders; a supplier account only sees the vendor behind it
(supplier1 to supplier4 are `V1001` to `V1004`), so sign in as `ap-clerk` to see every dropped invoice. Drops accumulate until `demo-lab-reset.ps1` (or a delete of `demo-lab/.local/portal/invoices`).

### Where to see them

- **Mail UI** http://127.0.0.1:6627: choose the **ap-invoices** mailbox (the Default mailbox stays empty). Each message carries the PDF as an attachment.
  The REST API is on the same port (`/api/messages?mailboxName=ap-invoices`).
- **IMAP** 127.0.0.1:6626, plain text (no TLS), user `ap-invoices@demo.local`, password from `demolab.env`, folder `INBOX`.
  `scripts/demo-lab-smoke.ps1` logs in this way and counts `EXISTS`.
- **IMAPS** 127.0.0.1:6628, implicit TLS, same users and passwords. This is the port for the platform's email intake, which refuses plaintext IMAP.
  smtp4dev has no IMAPS, so `demo-lab/imaps-proxy` (a small BCL-only process started by `demo-lab-up.ps1`, stopped by `demo-lab-down.ps1`, Development only) terminates TLS and relays to 6626 on loopback.
  It makes its own self-signed certificate on first start in `demo-lab/.local/imaps/` (git-ignored) and writes the SHA-256 of its public key info to `pin.txt`; `demo-lab-up.ps1` prints it.
  Intake connection: server `127.0.0.1`, port `6628`, implicit TLS, vault login with `ap-invoices@demo.local` and `DEMOLAB_MAIL_PASSWORD`; Runner `EmailIntake:Development:PinnedSpkiSha256` = the pin
  (Development only; see `docs/local-development.md`, Email intake test server).
- **Portal** http://127.0.0.1:6620: sign in as `ap-clerk` (all vendors, with a Vendor column) or `supplier1` to `supplier4`; the list is paged and filterable, each row has a download link.

## Case types and expected outcomes (the answer key)

The generator's default mix (percent) is clean 36, price_mismatch 8, quantity_mismatch 7, missing_po 6, duplicate 6, unknown_vendor 5, partial_delivery 8,
tax_error 5, rounding 5, credit_note 4, foreign_currency 4, multi_page 4, scanned 2. The phase 1 mix (clean 50, price_mismatch 12, quantity_mismatch 10, missing_po 10,
duplicate 10, unknown_vendor 8) is kept as a legacy mix. `manifest.json` records, per invoice, the vendor, PO, lines, case type, expected outcome and expected reasons, and
the phase 2a fields `variant` (the template or sub-case used), `hasTextLayer` (false for scanned PDFs), `creditsInvoice` (the invoice number a credit note credits) and
`pageCount`. This is the answer key the workflow is tested against (see Scoring below).

| Case type | What is wrong | Expected outcome | Expected reason |
| --- | --- | --- | --- |
| clean | nothing; matches the PO and the goods receipt | auto_approve | none |
| price_mismatch | a unit price differs from the PO | exception | PRICE_MISMATCH |
| quantity_mismatch | billed quantity exceeds the quantity received | exception | QTY_EXCEEDS_RECEIVED |
| missing_po | the PO number is not in the ERP | exception | PO_NOT_FOUND |
| duplicate | the vendor and invoice number are already in the ERP invoice register | exception | DUPLICATE_INVOICE |
| unknown_vendor | the vendor is not in the ERP | exception | VENDOR_NOT_FOUND |
| partial_delivery | the PO was delivered in three receipts; the invoice bills what has been received so far (variant `billed_received`), or more than has been received (variant `over_received`) | auto_approve for `billed_received`; exception for `over_received` | none; QTY_EXCEEDS_RECEIVED |
| tax_error | the tax amount is over- or under-charged by at least 1.00 (variants `tax_over`, `tax_under`) | exception | TAX_MISMATCH |
| rounding | one line total is off by one cent (the vendor rounded differently); within tolerance, so it must still pass | auto_approve | none |
| credit_note | a credit note (negative quantities) against an earlier invoice in the ERP register (`creditsInvoice`) | exception | CREDIT_NOTE |
| foreign_currency | the PO is in USD and the vendor invoices in its own currency (same figures) | exception | CURRENCY_MISMATCH |
| multi_page | a clean invoice with 18 lines over two pages | auto_approve | none |
| scanned | image-only PDF, no text layer (`hasTextLayer: false`) | exception | NEEDS_OCR |

Both `quantity_mismatch` and the over-received `partial_delivery` variant use one reason code, `QTY_EXCEEDS_RECEIVED` (owner, 2026-11-18; phase 1 spelled it `QTY_EXCEEDS_RECEIPT`, so manifests generated before this change carry the old spelling).
A scored workflow must map both. The scanned case has no text to extract: the right result is NEEDS_OCR (the Documents connector's `read_document` returns that status),
and the scorer leaves such invoices out of extraction scoring.

**Existing labs need a re-seed.** The new case types need the extra purchase orders, receipts and the `ap` schema that `seed` now adds. A lab database created in phase 1 does not
have them until `scripts\demo-lab-reset.ps1` (reseeds with `--reset`; it also recreates `ap.ApprovedPayments` and applies the payments writer login). Without that, sending the
new case types fails with a message saying the ERP has no purchase orders for them. The reset keeps the lab running and loses nothing of value (all data is simulated).

## Approved payments and the writer login

`ap.ApprovedPayments` is the result sink the workflow's governed payment tool will write to (the tool itself is built later). Columns: `PaymentId`, `InvoiceNumber`, `VendorCode`, `PoNumber`,
`Amount`, `Currency`, `Decision` (`auto_approved` or `approved_after_review`), `DecidedBy`, `DecidedAtUtc`, `RunId`, `IdempotencyKey` (unique, so a retried write cannot pay twice), `RecordedAtUtc`.
The login `demolab_payments_writer` (password `DEMOLAB_PAYMENTS_WRITER_PASSWORD`, created by `demo-lab-up.ps1` and `demo-lab-reset.ps1` through `erp-db payments-login`) may only INSERT and SELECT
on `ap.ApprovedPayments`: it is denied the `erp` tables, UPDATE and DELETE. The ERP API stays on the read-only login and exposes the sink for reading
(`GET /api/v1/payments`, `GET /api/v1/payments/{idempotencyKey}`).

## Scoring

`scripts\demo-lab-score.ps1 -Outcomes outcomes.json` compares what the workflow did with the manifest of the newest batch (or `-Manifest path`) and prints routing accuracy per case type,
reason code accuracy, extraction field accuracy, the touchless rate and the approver override rate; it writes `demo-lab/.local/score/summary.json`. `-FromPayments` scores from the rows of
`ap.ApprovedPayments` instead of a file (approved invoices only; the rest show as missing). The outcome file format, with a sample, is in `demo-lab/scoring/OUTCOME-FORMAT.md`.

## ERP API

Base URL `http://127.0.0.1:6610` (or your `DEMOLAB_ERP_PORT`). OpenAPI 3 document: http://127.0.0.1:6610/openapi.json (no key needed). All `/api/v1` routes except health need the header
`X-Api-Key: <DEMOLAB_ERP_API_KEY>`. Paging uses `page` and `pageSize` (1 to 100). Errors are `application/problem+json`.

| Method and path | Purpose |
| --- | --- |
| `GET /api/v1/health` | liveness and database reachability (no key) |
| `GET /api/v1/vendors?q=` | vendors, searchable |
| `GET /api/v1/vendors/{code}` | one vendor |
| `GET /api/v1/purchase-orders?vendor=&status=` | purchase orders |
| `GET /api/v1/purchase-orders/{poNumber}` | one PO with its lines |
| `GET /api/v1/purchase-orders/{poNumber}/receipts` | goods receipts of a PO |
| `GET /api/v1/receipts/{receiptNo}` | one goods receipt |
| `GET /api/v1/invoices/lookup?vendor=&number=` | is this vendor and invoice number already registered |
| `GET /api/v1/payments?vendor=` | rows of the approved-payments sink (`ap.ApprovedPayments`), paged |
| `GET /api/v1/payments/{idempotencyKey}` | one approved payment (404 when none) |

The API is read-only. It connects as the SQL login `demolab_reader` (read access, writes denied), so even a bug in the API cannot change ERP data. Payments are written only by
the payments writer login, never through the API.

```powershell
$key = (Get-Content demo-lab\.local\demolab.env | Where-Object { $_ -like 'DEMOLAB_ERP_API_KEY=*' }).Split('=', 2)[1]
Invoke-RestMethod http://127.0.0.1:6610/api/v1/vendors?pageSize=1 -Headers @{ 'X-Api-Key' = $key }
```

## The lab part of the demo script

1. Start the lab: `scripts\demo-lab-up.ps1`. Note the URLs it prints (a first run takes a few minutes for the build and image pull, later runs seconds).
2. Check the API: open http://127.0.0.1:6610/api/v1/health (status `ok`, database `reachable`), then the OpenAPI document, then a vendors call with the key.
3. Send 20 invoices: `scripts\demo-lab-send-invoices.ps1 -Count 20`. Note the counts per case type and the manifest path.
4. See them: open http://127.0.0.1:6627, choose the ap-invoices mailbox, open a message and its PDF. Optionally read the same inbox over IMAP (127.0.0.1:6626).
5. Portal: `scripts\demo-lab-portal-drop.ps1 -Count 12`, open http://127.0.0.1:6620, sign in as `supplier1`, download one invoice.
6. Reset: `scripts\demo-lab-reset.ps1` (empty inbox and portal, fresh ERP data). Stop with `scripts\demo-lab-down.ps1`.

## Tests

`dotnet test demo-lab/tests/AgentPlatform.DemoLab.Tests` (needs a SQL Server; see the test project for the database it uses). The lab is a separate solution,
`demo-lab/AgentPlatform.DemoLab.sln`, and is not part of the platform solution.

## Images

| Image | Tag | Licence |
| --- | --- | --- |
| `rnwood/smtp4dev` | `3.16.1` (pinned by digest in the compose file) | BSD-3-Clause |
| `mcr.microsoft.com/mssql/server` | `2022-CU20-ubuntu-22.04` (pinned by digest; optional) | Microsoft SQL Server licence terms (Developer edition, `ACCEPT_EULA=Y`) |
