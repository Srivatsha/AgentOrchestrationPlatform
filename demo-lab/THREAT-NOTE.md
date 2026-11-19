<!-- File: THREAT-NOTE.md. One-page security review of the AP demo lab, phase 1 (development only). Dated 2026-11-18.
     Scope: demo-lab/, docker-compose.demo-lab.yml, scripts/demo-lab-*, the demo lab entry in .claude/test-guide.json. -->

# AP demo lab: threat note (2026-11-18)

**What it is.** A simulated ERP database with a read-only REST API, a fake supplier portal, an invoice PDF generator and a
test mail server. It holds fake data only and runs on one developer machine. **What we protect:** the shared SQL instance
`.\SRI` (it also holds `AgentPlatformDev`), the developer's machine and network, and the lab's own throwaway secrets.

## Controls checked in code
| # | Claim | Where | Result |
|---|---|---|---|
| 1 | Refuses Production and an unset environment; anything other than Development needs `DEMOLAB_ALLOW_NON_DEV=1` | `shared/HostGuard.cs:15-21`, called at `erp-api/Program.cs:17` and `supplier-portal/Program.cs:17` | Holds. `src/`, `tests/`, the main sln and `docker-compose.yml` have no reference to the lab (checked with `git grep` and `git diff`). |
| 2 | No committed secrets. Values come from env, user secrets or the git-ignored `demo-lab/.local/demolab.env`. | `demo-lab/.gitignore:2` (`git check-ignore` confirmed), `erp-db/LocalSecrets.cs`, compose `${VAR:-}` | Holds. The only literals are random-looking keys in tests. Scripts print secrets only with `-ShowSecrets` (`scripts/demo-lab-up.ps1`). The IMAP error path masks the password (`demo-lab-common.ps1:255`). |
| 3 | `demolab_reader` can only read | `erp-db/003_readonly_login.sql:15-17` (db_datareader, db_denydatawriter, DENY INSERT/UPDATE/DELETE/ALTER on `erp`) | Holds in code. The ERP API and the generator use it (`demo-lab-common.ps1:89-94`); the admin connection is passed only to `erp-db`. |
| 4 | Loopback only | apps default to `127.0.0.1` (`erp-api/Program.cs:11`, `supplier-portal/Program.cs:13`); `docker compose config` shows `host_ip: 127.0.0.1` on all four ports | Holds by default. See L2. |
| 5 | API key and web basics | constant-time compare `HostGuard.cs:24-28`; gate on `/api/v1` except health (`erp-api/Program.cs:41-43`); SQL only through `SqlParameter`, LIKE wildcards escaped (`ErpRepository.cs`); portal CSRF double-submit (`supplier-portal/Program.cs:64`), HttpOnly SameSite=Strict cookies, 256-bit session id, HTML-encoded output, CSP; per-vendor scoping and traversal checks in `PortalServices.cs:98-104` | Holds. Covered by tests for the API key, CSRF and path traversal. |
| 6 | Containers | images pinned by tag and digest, `mem_limit`, no `privileged`, no volumes or socket mounts, `restart: "no"`; credentials from env | Holds. The smtp4dev digest matches the local image. The mssql digest is unverified (image not pulled). |
| 7 | Script guards | `Assert-LabDatabase` (`demo-lab-common.ps1:71-76`) runs before create, drop and reseed; processes are stopped by PID file only, after a cmd/dotnet name check (`:171-182`); `-Count` uses ValidateRange and `-Seed` is `[int]`; the only SQL text built in scripts uses the constant `DemoLabErp` | Holds. |
| 8 | Licences | Microsoft.Data.SqlClient 5.2.2 MIT. Tests only: Microsoft.NET.Test.Sdk MIT, xunit and xunit.runner.visualstudio Apache-2.0, Xunit.SkippableFact **MS-PL**, Mvc.Testing MIT, PdfPig 0.1.16 Apache-2.0. Images: smtp4dev BSD-3-Clause, SQL Server Developer edition (Microsoft EULA). | The generator writes PDFs with its own code and no PDF library. |

## Fixed in this review
- **M1 (fixed).** The `erp-db` tool had no database-name guard of its own (the guard lived only in the scripts). Run by hand
  against `AgentPlatformDev`, `seed` would create an `erp` schema there, and `readonly-login` would give a SQL login
  db_datareader over the whole platform database. `ErpSeeder.EnsureLabDatabaseName` now allows only `DemoLabErp` or
  `DemoLabErpTest_*`. It checks the connection string and then `DB_NAME()` (`erp-db/ErpSeeder.cs:21-24, 73-76, 86-99`).
- **L1 (fixed).** In Development, ASP.NET shows the developer exception page with a stack trace for unhandled
  errors, and the portal had no error handler (for example, `POST /login` with a JSON body). It now returns a plain 500 page
  (`supplier-portal/Program.cs:36-41`). Tests: `UnhandledError_ShowsNoStackTrace`, `Seeder_RefusesOtherDatabases`.
- **L3 (fixed).** The admin connection string, including the `sa` password with `-UseContainerSql`, was passed on the
  `erp-db` command line, where any local process can read it. It now goes through the environment variable
  `DEMOLAB_ERP_ADMIN_CONNECTION` (`scripts/demo-lab-up.ps1:76-85`, `scripts/demo-lab-reset.ps1:43-46`).

## Open findings (none blocking for a development-only lab)
- **L2. A URL override can widen binding.** An inherited `ASPNETCORE_URLS`/`urls` value, or `DEMOLAB_*_URL`, is used as is,
  so `http://+:...` would expose the apps on the LAN. Follow-up: refuse non-loopback addresses at start-up.
- **L4. smtp4dev is open by design.** The web UI and REST API (6627) have no authentication, SMTP takes mail without auth,
  and `DisableMessageSanitisation=true` renders HTML mail unsanitised in that UI. This is reachable only from the local
  machine. Keep it.
- **L5. Login throttling.** The portal adds only a 250 ms delay to failed logins, and all four accounts share one password.
  Sessions live in memory and are pruned only when used. Acceptable for fake data.
- **L6. Containers.** No `cap_drop`, `read_only`, `pids_limit` or `cpus` settings. Hardening only.
- **I1. Logging.** The lab hosts use default ASP.NET console logging, not NLog. The lab is outside the platform rules, but
  note it if code moves into `src/`.

## Phase 2a additions (2026-11-18)
| # | Claim | Where | Result |
|---|---|---|---|
| 9 | The payments writer login is least-privilege: INSERT and SELECT on `ap.ApprovedPayments` only; denied every `erp` table; denied UPDATE and DELETE; in no database role | `erp-db/004_payments_writer_login.sql` (GRANT INSERT, SELECT and DENY UPDATE, DELETE on schema `ap`; DENY on schema `erp`), tests in `PaymentsSinkTests` | Holds in code; the Backend tests log in as a test-suffixed writer and check it. The ERP API and generator still use `demolab_reader`, never the writer. |
| 10 | The writer password is a generated secret in the git-ignored `demo-lab/.local/demolab.env` (`DEMOLAB_PAYMENTS_WRITER_PASSWORD`), handed to the tool through the environment, and printed only by `-ShowSecrets` | `erp-db/LocalSecrets.cs`, `scripts/demo-lab-up.ps1`, `scripts/demo-lab-reset.ps1` | Holds. Never on a command line; the tool refuses passwords under 12 characters or with quote characters. |
| 11 | A side-port or test lab cannot alter the real logins or databases | `DEMOLAB_DATABASE` still passes `Assert-LabDatabase` (only `DemoLabErp` or `DemoLabErpTest_*`) and the tool's own `EnsureLabDatabaseName`; test databases get test-suffixed logins (`demolab_reader_test_*`, `demolab_payments_writer_test_*`), validated by name pattern in the tool | Holds. Found and fixed while verifying: SQL logins are server-wide, so a test lab using the fixed names would have reset the running lab's reader password and dropped the login on cleanup. |
| 12 | The scanned (image-only) PDF case adds no new parsing risk to the lab | the generator writes the page image itself (`invoice-generator/ScannedTemplate.cs`, no PDF or imaging library); the platform reads it only through the isolated PDF worker, where it returns NEEDS_OCR | Holds. It is test content with a fake vendor; nothing in it is executed. |
| 13 | The notifications mailbox is local only | smtp4dev ports are published on `127.0.0.1` only (default 6625 to 6627, compose `host_ip` unchanged by the port overrides); the mailbox password is a generated secret (`DEMOLAB_NOTIFICATIONS_PASSWORD`) in the git-ignored env file | Holds. Same open-by-design posture as L4: SMTP takes mail without authentication and the UI and API have none, reachable from this machine only. |
| 14 | Volume sends cannot be used to flood anything outside the machine | the send scripts connect to `127.0.0.1` only; `-Count` is capped at 1000 and `-PerMinute` must be positive; the mail container keeps 2000 messages with a 512 MB memory limit | Holds. |

## Not verified
- The real SQL permissions of `demolab_reader`. No test logs in as it, and running one would touch the shared instance.
- The mssql image digest.
- Phase 1: an end-to-end run of the edited `up`/`reset` scripts. Phase 2a ran `up`, `smoke`, sends (30, 500 paced, 500 unpaced), a portal drop and a score run and `reset` end to end on side ports
  against `DemoLabErpTest_P2`. The real SQL permissions of the writer login were checked by the Backend tests only, not again through the scripts.
