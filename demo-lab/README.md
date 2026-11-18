# AP demo lab (phase 1)

A simulated accounts-payable environment for the AgentOrchestrationPlatform: a fake ERP database with a read-only REST API,
a test mail server with an AP inbox, a fake supplier portal, and a generator of invoice PDFs with known problems.
Phase 1 is the lab only. The reference workflow ("AP invoice exceptions") and the metrics view are phase 2 and are not built yet.

**Development only.** The lab holds fake data, uses generated throwaway secrets and weak-by-design test servers. Never run it outside a
developer machine. The ERP API and the portal refuse to start unless `ASPNETCORE_ENVIRONMENT=Development` (the scripts set it), everything
binds to `127.0.0.1`, and nothing in the lab is wired into the platform's own services or databases.

## What is in it

| Part | Folder / file | How it runs |
| --- | --- | --- |
| ERP database `DemoLabErp` (vendors, purchase orders and lines, goods receipts, invoice register) | `demo-lab/erp-db` | on the local SQL Server `.\SRI` (Windows auth), or the optional container |
| Mock ERP REST API (read-only) | `demo-lab/erp-api` | local dotnet process, published to `demo-lab/.local/publish` |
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
| 6626 | Mail server, IMAP (container port 143) |
| 6627 | Mail server, web UI and REST API (container port 80) |
| 6633 | Optional SQL Server container (container port 1433) |

## Accounts and secrets

Secrets are generated on first start into **`demo-lab/.local/demolab.env`** (git-ignored, `KEY=VALUE` lines). Nothing secret is committed and the
scripts never print secrets unless you pass `demo-lab-up.ps1 -ShowSecrets`.

| What | User name | Secret (key in `demolab.env`) |
| --- | --- | --- |
| ERP API | none; header `X-Api-Key` | `DEMOLAB_ERP_API_KEY` |
| Read-only SQL login (used by the API and the generator) | `demolab_reader` | `DEMOLAB_READER_PASSWORD` |
| Supplier portal | `ap-clerk` (buyer side: every vendor's invoices, as an AP team sees them on a supplier network); `supplier1` to `supplier4` (vendors `V1001` to `V1004` only) | `DEMOLAB_PORTAL_PASSWORD` (same for all four) |
| AP mailbox (IMAP) | `ap-invoices@demo.local` | `DEMOLAB_MAIL_PASSWORD` |
| Optional SQL container `sa` | `sa` | `MSSQL_SA_PASSWORD` (generated when `-UseContainerSql` is used) |

The mail server accepts mail on SMTP without authentication (anyone local can send). The IMAP user above is how a reader logs in to the AP inbox.

## Start and stop

```powershell
scripts\demo-lab-up.ps1                    # mail container, DemoLabErp on .\SRI, ERP API, portal; safe to run again
scripts\demo-lab-up.ps1 -UseContainerSql   # same, but the SQL Server container on 6633 instead of .\SRI
scripts\demo-lab-down.ps1                  # stop apps and containers, keep the database
scripts\demo-lab-down.ps1 -RemoveData      # also remove container volumes
scripts\demo-lab-down.ps1 -DropDatabase    # also drop DemoLabErp and the demolab_reader login
```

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
scripts\demo-lab-smoke.ps1                       # check everything above end to end (expects the lab up)
scripts\demo-lab-reset.ps1                       # empty inbox and portal, reseed ERP data, leave the lab running
```

Every send uses a new batch token (so invoice numbers never collide with earlier sends) and writes the PDFs and `manifest.json` to
`demo-lab/.local/sent/<batch>/`. Both scripts print counts per case type and the manifest path. `-Seed N` makes a run repeatable.
Vendors are picked from the whole ERP, so a portal drop spreads invoices across many vendor folders; a supplier account only sees the vendor behind it
(supplier1 to supplier4 are `V1001` to `V1004`), so sign in as `ap-clerk` to see every dropped invoice. Drops accumulate until `demo-lab-reset.ps1` (or a delete of `demo-lab/.local/portal/invoices`).

### Where to see them

- **Mail UI** http://127.0.0.1:6627: choose the **ap-invoices** mailbox (the Default mailbox stays empty). Each message carries the PDF as an attachment.
  The REST API is on the same port (`/api/messages?mailboxName=ap-invoices`).
- **IMAP** 127.0.0.1:6626, plain text (no TLS), user `ap-invoices@demo.local`, password from `demolab.env`, folder `INBOX`.
  `scripts/demo-lab-smoke.ps1` logs in this way and counts `EXISTS`.
- **Portal** http://127.0.0.1:6620: sign in as `ap-clerk` (all vendors, with a Vendor column) or `supplier1` to `supplier4`; the list is paged and filterable, each row has a download link.

## Case types and expected outcomes (the answer key)

The generator's default mix is clean 50, price_mismatch 12, quantity_mismatch 10, missing_po 10, duplicate 10, unknown_vendor 8 (percent, rounded). `manifest.json`
records, per invoice, the vendor, PO, lines, case type, expected outcome and expected reasons. This is the answer key phase 2 will test the workflow against.

| Case type | What is wrong | Expected outcome | Expected reason |
| --- | --- | --- | --- |
| clean | nothing; matches the PO and the goods receipt | auto_approve | none |
| price_mismatch | a unit price differs from the PO | exception | PRICE_MISMATCH |
| quantity_mismatch | billed quantity exceeds the quantity received | exception | QTY_EXCEEDS_RECEIPT |
| missing_po | the PO number is not in the ERP | exception | PO_NOT_FOUND |
| duplicate | the vendor and invoice number are already in the ERP invoice register | exception | DUPLICATE_INVOICE |
| unknown_vendor | the vendor is not in the ERP | exception | VENDOR_NOT_FOUND |

## ERP API

Base URL `http://127.0.0.1:6610`. OpenAPI 3 document: http://127.0.0.1:6610/openapi.json (no key needed). All `/api/v1` routes except health need the header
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

The API is read-only. It connects as the SQL login `demolab_reader` (read access, writes denied), so even a bug in the API cannot change ERP data.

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
