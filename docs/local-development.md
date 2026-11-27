# Local development setup

This is the "documented, small number of steps" build-devops-infrastructure's
Definition of Done calls for: what a new engineer runs, right after cloning,
to get the walking skeleton's dependencies up and running.

## Prerequisites

- .NET 8 SDK (`dotnet --version` should print an `8.0.x` version)
- Docker Desktop (or an equivalent Docker Engine) - only needed if this
  machine doesn't already have a native SQL Server instance; always needed
  for Vault, since no machine here has a native Vault install
- `sqlcmd` on `PATH` if you want `scripts/dev-up.ps1`/`.sh` to detect a
  native SQL Server instance instead of using the container one

## One command

```powershell
# Windows
.\scripts\dev-up.ps1
```

```bash
# macOS/Linux
./scripts/dev-up.sh
```

This does four things, in order (see either script's own header comment for
the full detail):

1. Detects whether a native SQL Server instance is already reachable (this
   authoring machine's own `.\SRI`) and skips the container SQL Server if so
   - otherwise brings up `docker compose`'s `sqlserver` service.
2. Always brings up `docker compose`'s `vault` service (dev-mode Vault - no
   machine here has a native one).
3. Waits for Vault's health endpoint to actually respond, not a fixed sleep.
4. Runs `build-data-model-migrations`'s real migration+seed tool
   (`src/DataModel/AgentPlatform.DataModel.Migrations`, `--seed` flag) against whichever
   SQL Server step 1 chose - applying all nine schemas and the dev tenant/
   user/`ConnectorRegistry` fixture rows.

Re-running either script is safe: SQL detection, `docker compose up`, and the
migration tool are all idempotent - nothing here duplicates work or fails on
a second run.

## What's actually verified vs. what needs Docker running

This chunk was built on a machine with no Docker daemon reachable (`docker
info` fails with `dockerDesktopLinuxEngine: the system cannot find the file
specified`). What was verified for real, without Docker:

- `docker compose config` parses this repo's `docker-compose.yml` cleanly
  (both the pre-existing `sqlserver` service and the `vault` service added by
  this chunk).
- The native-SQL-Server detection path in both `dev-up.ps1` and `dev-up.sh`
  runs for real against this machine's `.\SRI` instance and correctly skips
  the container `sqlserver` service.
- `dotnet run --project src/DataModel/AgentPlatform.DataModel.Migrations -- --seed` was
  run for real against `.\SRI`/`AgentPlatformDev` and completed successfully
  (and idempotently - a second run reported "No new scripts need to be
  executed" for both the schema and dev-seed script sets).
- Both onboarding scripts were run end to end and fail at exactly the
  expected point - the `docker compose up -d vault` call - with a clear,
  actionable error ("Is Docker Desktop running?" / "Is the Docker daemon
  running?"), not a crash or a silent hang.

What's deferred, honestly, because it needs a running Docker daemon this
environment doesn't have: actually starting the `vault` container, its
health-check polling loop succeeding, and the full script running through to
its final summary. The logic for all of that is written and was reviewed, not
guessed at - it just hasn't executed end to end here. The next contributor
who runs this with Docker Desktop actually running should see it complete
without further changes; if it doesn't, that's a real gap in this chunk to
report back, not an expected outcome.

## Starting the application services (Platform API, Runner, Credential Broker, Console UI)

`dev-up` only brings up infra (SQL Server/Vault) plus schema migrations - it
deliberately stops short of starting any application process. For day-to-day
validation of Web API Gateway / Workflow Registry / Console (Studio UI)
changes, use its sibling script instead, and re-run it after every change
you want to see live - it stops any stale instance first, so you're never
validating against old code:

```powershell
# Windows
.\scripts\dev-services-up.ps1
```

```bash
# macOS/Linux
./scripts/dev-services-up.sh
```

Before starting anything, the script prints the branch and commit it runs (and warns when the
main checkout is not on `master`). After the build it applies pending migrations and the
idempotent dev seed to the services' database (`AgentPlatformDev`, or `-ConnectionString`), and
lists the scripts it applied, or says "Up to date". Skip that with `-SkipMigrations`
(Bash: `SKIP_MIGRATIONS=true`). With `-Vault` it refuses to start against a dev vault that
restarted empty, and names the seed and import scripts to run first.

**Not yet merged (feat/destination-simplification), 2026-11-20: no host lists, no allow-hosts step.**
The script no longer pre-approves hosts: `scripts\dev-allow-hosts.ps1`, its `-SkipDevHosts`
switch and the `RelationalEngine` keys in both `appsettings.Development.json` files are gone,
and no `AllowedServers`, `AllowedPorts` or `AllowedHosts` setting is read (a host that still
carries one logs once that it is no longer used). A credential goes only to the destination of
the connection a second person approved. In Development (and only there, decided by the host
environment, never a setting) loopback names and addresses and named instances are accepted, so
a SQL Server connection to your local instance (server `localhost\SRI`, port 1433) works on a
fresh checkout with no config edit, no list entry and no script:

1. Store the login in the vault as a `Relational` credential scope (`{ "username", "password" }`,
   a read-only SQL login; see `docs/secrets.md`).
2. Agent Hub, Connections, **Add connection**, **SQL Server**: server `localhost\SRI`, port 1433,
   the database, pick the login, **Save and continue**.
3. **Submit for approval** (a Draft's login is leased only after submission, only for its own
   server and port), then run **Test** and **Discover**, tick the tables or views, and submit again
   (choosing tables supersedes the first submission). The server accepts a SQL Server Draft's
   submission before any table is chosen and refuses only its approval; the Console's wizard
   offers that early submission once the UI part of this change lands.
4. A second person with `connectors.publish` approves it; a run then reads through it.

The platform's own databases stay refused at login by their identity (the S1 fingerprint), so a
lab database on the same instance works while `AgentPlatformDev` itself does not. Cloud metadata
and link-local addresses are refused in every environment.

To run a worktree beside the owner's services, use the optional side-port parameters
(defaults stay 5000, 8443 and 5173-5180 on `AgentPlatformDev` when omitted):
`-ApiPort`, `-CredentialBrokerPort`, `-ConsolePort <n>` (starts Vite with
`--port <n> --strictPort` and probes only that port) and `-ConnectionString "<sql
connection string>"` (set as `ConnectionStrings__<Name>` for the Platform API, Runner and
Credential Broker). The Bash twin reads `API_PORT`, `CREDENTIAL_BROKER_PORT`,
`CONSOLE_PORT` and `CONNECTION_STRING`.

```powershell
.\scripts\dev-services-up.ps1 -ApiPort 8800 -CredentialBrokerPort 8844 -ConsolePort 5190 `
    -ConnectionString "Server=.\SRI;Database=AgentPlatformRestructure;Trusted_Connection=True;TrustServerCertificate=True;"
```

This builds the solution once, then starts three .NET processes plus the
Console, each in its own window (PowerShell, titled `AgentPlatform - <service>`)
or log file under `scripts/.logs/` (Bash):

| Service | Where | Why it must run |
| --- | --- | --- |
| **Platform API** | `http://localhost:5000` | The one API the Console calls: Gateway, Workflow Registry and Approvals routes in one host. It also runs the trigger scheduler (cron triggers, about every 15 s) and the SLA escalations as lease-guarded background services |
| **Agent Runner Worker** | no port | Executes dispatched runs. Without it a run sits `Queued` forever. It reaches the approval-task routes at `PlatformApi:BaseAddress` |
| **Credential Broker** | `http://localhost:8443` | Issues the lease every `toolkit.http` and `notify.webhook` node needs, and the credential of a credentialed connector call. It authenticates every caller (the Runner's signed token): the script gives it the Runner's PUBLIC key (`ServiceAuth__PublicKeyPath`). No Vault or Docker here: its default secret backend is in memory (synthetic values) unless you seed a real dev credential, see below |
| Console (Studio UI) | Vite, `5173` or the next free port | The UI; proxies `/api` to the Platform API |

**Connector credentials in dev (one command).** The Broker rejects every call that does not carry a Runner token (401), so start it through this script: it passes `public.pem` (a file path only; the Runner generates it on first start into `scripts/.logs/service-keys`) and loads the dev logins. The script does not pass the Broker address to the Runner: with a side port, set `$env:CredentialBrokerBaseAddress = 'http://localhost:8844'` in the same session first (the windows inherit it). The run must also declare the scope (promotion does this), and `tenancy.TenantQuotas` needs a row for the tenant. See `docs/secrets.md`, "Connector credentials (Broker)", and the owner test guide for the full walk-through with the demo lab.

**The dev-logins file** (`scripts/.logs/dev-logins.json`, git-ignored, never overwritten once it exists). On the first run `dev-services-up` creates it: seeded with the demo lab reader (`demolab_reader`, tenant `11111111-1111-1111-1111-111111111111`, scope `db-read`, password read from `demo-lab/.local/demolab.env`) when that file exists, otherwise an empty list. Add rows by hand:

```json
{ "logins": [
  { "tenantId": "<tenant guid>", "kind": "relational", "scope": "db-read", "username": "...", "password": "..." },
  { "tenantId": "<tenant guid>", "kind": "httpapi", "scope": "invoke", "apiKey": "..." }
] }
```

Each valid row becomes `Secrets__Development__credentials/<tenant>/<kind>/<scope>` in the Broker's own window environment only (with `Secrets__Provider=Development`); nothing is left in your shell and no password is on a command line. A row with a bad tenant GUID, kind, scope or fields is skipped with a warning naming its index. The script prints only "N dev login(s) loaded for the Broker". Re-run `dev-services-up` after editing the file. The retired `dev-broker-with-lab-login.ps1` and `dev-seed-connector-secret.ps1` are replaced by this file.

**Logins come only from the vault (project connections revision 3, not yet merged: branch feat/project-connections, 2026-11-26).** The Console and the Platform API no longer take or write a username or password, and `CredentialLogins__Store` is gone (obsolete, ignored). When you add a login in the Console ("New login": a name and a kind, nothing else) the platform creates a pointer and shows the vault entry name and the field names; in Development **you play the vault team** with `scripts/dev-add-vault-login.ps1 -EntryName credentials/<tenant id>/<target>/<scope>` (or `scripts/dev-add-vault-login.sh <entry name>`): it prompts for the username and, with no echo, the password, and writes or replaces the row `{ tenantId, kind, scope, username, password }` in this same file (atomic swap, a `.lock` file next to it). The Broker window gets the file as `Secrets__Development__CredentialsFile` and always runs on the Development secret store, and it re-reads the file when it changes, so **the next check, Test or run uses the login with no restart of the Broker**; the Console's "Check the vault now" then shows "In the vault". The script refuses unless the environment is Development, only writes inside `scripts/.logs` (no links), never prints a value and never overwrites a file that is not valid JSON; no parameter carries a value. The file holds plain text and is git-ignored (never commit it). A run whose link login is not in the file fails the step with "The login <name> is not in the vault yet. Ask your vault team to store it at <entry name>." (an email intake pauses with `LOGIN_NOT_IN_VAULT`). With `-Vault` the Platform API and the Runner also get `CredentialLogins__VaultEntryForm=DynamicRole` (the entry is the HashiCorp role name); the setting must match the Broker's backend.

**`-Vault` mode** (`VAULT=true` in Bash) injects no dev logins: the Runner key pair comes from the vault and SQL logins come from HashiCorp database roles named `t<tenant>_relational_<scope>`.

The Runner has no HTTP port, so the script stops it by its recorded
window's process tree (PowerShell) or recorded PID (Bash) - never by process
name - and the script reports that it cannot probe it; look for
"Application started" in its own window/log. Pass `-SkipBuild`
(PowerShell) / `SKIP_BUILD=true` (Bash) to restart without rebuilding.

### Secrets: no vault (the default) or the optional dev vault

Every key and secret reaches the hosts through one seam (`docs/secrets.md`). On a dev machine you choose one of two ways, and the services script does the rest.

**1. No vault (the default).** Run `dev-services-up` exactly as above. `Secrets:Provider` is unset, which is allowed in `Development`: the seam is off and every setting
comes from user secrets, `appsettings` and the generated Runner key, as before this chunk. Nothing to install, no Docker.

**2. The optional HashiCorp Vault dev container (off by default, needs Docker).** Use it to exercise the seam: key rings read from a vault, rotation without a restart.

```powershell
docker compose --profile vault up -d vault-seam      # host port AGENTPLATFORM_VAULT_PORT, default 6200 (127.0.0.1 only)
.\scripts\dev-vault-seed.ps1                         # writes the dev values; Bash: ./scripts/dev-vault-seed.sh
.\scripts\dev-vault-import-user-secrets.ps1        # only if LLM provider keys are already saved under user secrets: moves that key into the vault
.\scripts\dev-services-up.ps1 -Vault                 # Bash: VAULT=true ./scripts/dev-services-up.sh
```

- **Moving an existing setup to the vault:** provider keys already saved in the database are encrypted with `LlmGateway:ProviderKeys:KeyEncryptionKey` from user secrets (key id `kek-1`). The seed writes a new random LLM ring, which cannot decrypt them. Run `dev-vault-import-user-secrets.ps1` after the seed: it writes `llm/provider-kek-ring` as a one-key ring holding the same key under `kek-1` (it checks that the Platform API, Runner and Gateway copies agree and prints only a fingerprint). Secret health then shows "Rotation needed" (single key) until you rotate per `docs/secrets.md`. Re-run the seed and the import after the vault container restarts, because it keeps everything in memory.
- **Practising a rotation:** `scriptsdev-vault-rotate.ps1 -Secret llm/provider-kek-ring -Step Show|Add|Activate|Rewrap|Retire` performs one step of the procedure in `docs/secrets.md` on the dev vault (generation +1 each time, add before activate, retire before drop), printing ids only. `Rewrap` runs the Platform API with `--rotate-provider-keys` against the vault; `Retire` on the LLM ring refuses while any provider-key row is still under the key it would drop. Wait for the hosts to pick up each version (`Secrets:RefreshInterval`, default 5 minutes) or restart them before the next step.
- `vault-seam` is separate from the `vault` service (the Credential Broker's dev Vault on 8200, which starts by default). It is a Vault dev server: in memory, auto-unsealed,
  KV v2 already mounted at `secret/` (the adapter's default), fixed throwaway root token `devonly-seam-root-token`. It loses everything when stopped, so re-run the seed script after a restart.
- The seed script writes, with random values generated at run time (nothing goes to disk or git): `artifacts/kek-ring` and `llm/provider-kek-ring` (key rings in the wire format of
  `docs/secrets.md`) and a fresh RSA 2048 pair as `service-auth/runner-private-key` and `runner-public-key`. An existing secret is kept, so data encrypted earlier still decrypts; `-Force`
  (Bash: `FORCE=true`) replaces it. It needs `openssl` (Git for Windows' copy is found automatically) and, for Bash, `curl`.
- `-Vault` (Bash: `VAULT=true`) sets `Secrets__Provider=HashiCorp`, `Secrets__HashiCorp__Address`, `__AuthMethod=Token` and `__Token` in the three .NET hosts' windows only (nothing leaks into
  your shell). It first checks the vault answers and stops with the exact start command if not. With the vault the Runner key pair comes from the vault, so the script does not wait for
  `scripts/.logs/service-keys/public.pem` and the Platform API gets its public key from the vault instead. Other overrides: `-VaultAddress` / `VAULT_ADDRESS`, `-VaultToken` / `VAULT_DEV_TOKEN`.
- The static token is allowed only because the windows set `ASPNETCORE_ENVIRONMENT=Development`; outside Development the host refuses it and any secret in configuration (see `docs/secrets.md`, "What production refuses").
- Every ring is seeded with TWO keys (`dev-a` primary and `dev-b` secondary) and `generation` 0, `rotatedAt` and `createdAt`. Rotate with the three-step procedure in `docs/secrets.md` (each step is a new version with `generation` one higher, the replaced key listed in `retired`); the hosts pick it up within `Secrets:RefreshInterval` (set `Secrets__RefreshInterval=00:00:10` in your shell BEFORE the start script for a quick check). A change that drops a key without that is refused: the host keeps the last good set.
- Check the state: `GET /api/v1/admin/secret-health` (Admin only; get a dev token with `POST /api/v1/dev-auth/token` for Alice Admin `22222222-2222-2222-2222-222222222301` in the Dev Tenant `11111111-1111-1111-1111-111111111111`, field `accessToken`). It lists each secret this host has read with `Ok`, `RotationNeeded` (`SingleKeyOnly`, `KeyTooOld`) or `RefusedRefresh`; the list is empty with no vault. In the Console, Configure > Models shows a "Rotation needed" badge in the page header for an Admin when any secret needs rotation. To see it: write `llm/provider-kek-ring` with only one key before the hosts start (or with one key's `createdAt` more than 90 days old), wait for the refresh, and open Models as an Admin. The Platform API lists only the secrets it reads (for example `llm/provider-kek-ring`, `auth/user-token-signing-key`, `service-auth/runner-public-key`).
- Stop it with `docker compose --profile vault rm -sf vault-seam`.

**Side-port runs.** A worktree beside the owner's services combines the options above, for example (own database, ports 8800, 8844 and 5190, dev vault on 6200):

```powershell
$env:AGENTPLATFORM_VAULT_PORT = '6200'
.\scripts\dev-services-up.ps1 -Vault -ApiPort 8800 -CredentialBrokerPort 8844 -ConsolePort 5190 `
    -ConnectionString "Server=.\SRI;Database=AgentPlatformVault;Trusted_Connection=True;TrustServerCertificate=True;"
```

A fresh worktree has no `frontend/console/node_modules`: run `npm ci` in `frontend/console` once, or the Console window starts and exits (the script then reports the Console did not respond).

### The development service key (nothing is committed)

The Runner signs its service tokens (RS256) with a private key that only it
holds; the Platform API holds only the matching public key, so it can validate a
service token but never mint one. **No key is committed to the repository, not
even a development one.**

- On its first start in `Development`, the Runner generates an RSA 2048 key pair
  into `scripts/.logs/service-keys/` (`private.pem`, then `public.pem`). That
  folder is git-ignored (`scripts/.logs/`). Later starts reuse the pair; delete
  the folder to rotate it (restart both processes).
- `dev-services-up` starts the Runner first, waits for `public.pem`, and starts
  the Platform API with `ServiceAuth__PublicKeyPath` pointing at it. The private
  key is never placed in the Platform API's environment, and the Platform API
  refuses to start if its `ServiceAuth` settings carry private or symmetric key
  material.
- Starting the Platform API by hand in `Development`? Start the Runner once first
  (so the pair exists), then set `ServiceAuth__PublicKeyPath` to the full path of
  `scripts/.logs/service-keys/public.pem`.
- Outside `Development` the Runner **never generates a key** and refuses to start
  unless `ServiceAuth:PrivateKeyPem` or `ServiceAuth:PrivateKeyPath` (a mounted
  secret file) is set; the Platform API needs `ServiceAuth:PublicKeyPem` or
  `ServiceAuth:PublicKeyPath`. Tests generate a fresh pair per run.

### What a Studio run needs, and what still cannot run

- The Gateway and the Runner must agree on the environment: the Gateway's
  `Gateway:Environment` and the Runner's `DurableTask:ServedEnvironment`
  both default to `Dev`. **Run** in Studio executes the version promoted to
  `Dev` (Promote a saved version first); it never runs the canvas draft.
- Anyone can promote to `Dev`. `Staging` and `Prod` must be approved by someone
  other than the version's author. This is data, not code: change
  `ref.EnvironmentCodes.RequiresSeparateApprover` to change it, no deployment needed.
- Scheduled and webhook triggers start the same promoted `Dev` version, inside
  the Platform API process. The trigger scheduler (and the webhook route) act as
  the `trigger-scheduler` service account, whose database permission set
  (`svc.runs.start-for-trigger`) is checked before every start; it can start only
  the trigger's own workflow in the trigger's own tenant. No token is minted and
  no HTTP call is made. With several Platform API instances, a SQL lease makes
  exactly one run the scheduler and the SLA sweep at a time.
- Promoting a version declares the credential scopes its `toolkit.http` and
  `notify.webhook` nodes use; the Credential Broker refuses anything undeclared.
  A version promoted before this existed has no declarations, so promote it
  again (or roll back to it) before its HTTP nodes can run.
- An HTTP node can only call hosts on the Runner's outbound allowlist
  (`AllowedHosts` in `AgentRunner.Worker`'s `appsettings.Development.json`).
- A sub-workflow (`workflow.call`) must be in the caller's project and may only
  hold decision, terminal, transform, wait, fork/join and for-each nodes, because
  sub-workflows have no run identity of their own yet.
- Since `3dd613c` (2026-11-06), an `approval.human` node creates a real task
  through the Platform API's `/internal/v1` routes with a service token, and a person resolves it through
  the Gateway (`POST /api/v1/approvals/{taskId}/resolve`). A rejection ends the
  run `Cancelled`. The Console inbox page still shows dev-only text until
  `build-approval-inbox-ui` lands.
- Creating an approval task takes 5–10 seconds when no mail server is
  reachable, close to the Runner's 15-second timeout. A cold-started Platform
  API can push it over and fail the run.
- Runs can be cancelled (`POST /api/v1/runs/{runId}/cancel`) and run again
  (`POST /api/v1/runs/{runId}/rerun`). Both need migration `0030`.

## Applying migrations after pulling `master`

New migrations land with merges. After pulling, apply them before restarting
the services, or new features fail at their first query:

```powershell
dotnet run --project src/DataModel/AgentPlatform.DataModel.Migrations -- --seed
```

The command is safe to re-run. It reports "No new scripts need to be executed" when the database is up to date.
The latest migration is listed in `docs/platform-status.md`.

## Building while the services are running

The running services lock their DLLs. So `dotnet build` in the main folder
fails with many `MSB3027 ... The file is locked by: "AgentPlatform.<Service>"`
errors. These are not compile errors. Either re-run
`scripts\dev-services-up.ps1`, which stops the services, builds and restarts them, or build a
separate worktree to check compilation.

Builds leave idle MSBuild worker processes behind by default, about 1.5 GB in total, and on a
16 GB machine that starved SQL Server of memory. `dev-services-up` builds with
`-nodeReuse:false`. For your own builds, set `$env:MSBUILDDISABLENODEREUSE = '1'` or pass
`-nodeReuse:false`. If workers are already running, `dotnet build-server shutdown` stops them.

## SQL Server settings for this dev machine

These were set once on `.\SRI` on 2026-11-11. They are instance and database settings, not part
of any migration, because Staging and Prod need FULL recovery with log backups.

- **Memory floor and ceiling:** `min server memory` is 1024 MB and `max server memory` is
  4096 MB, so Windows cannot squeeze SQL Server below 1 GB when the machine is busy. To undo:
  `EXEC sp_configure 'min server memory (MB)', 0; EXEC sp_configure 'max server memory (MB)', 2147483647; RECONFIGURE;`
- **SIMPLE recovery:** `AgentPlatformDev` uses SIMPLE recovery, so its log does not grow without
  log backups. The instance's `model` database is SIMPLE too, so each chunk test database the
  agents create starts as SIMPLE.

## Repairing stale run statuses

Runs that finished before `4e160c6` may still show `Running` until someone opens them.
The repair tool fixes them. It previews by default:

```powershell
dotnet run --project src/WebApiGateway/AgentPlatform.WebApiGateway.RunStatusRepair -- --connection-string "Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;"
# to write, after checking the preview:
#   ... --apply --confirm-database AgentPlatformDev --allow-shared-database
```

## Running the tests yourself

Integration tests need a database of their own. They refuse to run unless `AGENTPLATFORM_TEST_DATABASE`
names one, and they always refuse `AgentPlatformDev`, the database your running services use. (Test runs that
used to fall back to it had filled it with about 4,000 test tenants, cleaned up on 2026-11-11.)

Create the test database once:

```powershell
$env:AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING='Server=.\SRI;Database=AgentPlatformTest;Trusted_Connection=True;TrustServerCertificate=True;'
dotnet run --project src/DataModel/AgentPlatform.DataModel.Migrations -- --seed
```

Then, in each terminal where you run tests:

```powershell
$env:AGENTPLATFORM_TEST_DATABASE='AgentPlatformTest'
dotnet test tests/AgentPlatform.<Component>.Tests
```

Re-run the migration command after pulling new migrations, the same as for `AgentPlatformDev`.

To make sure no live test is silently skipped, set `AGENTPLATFORM_REQUIRE_LIVE=1`. The Relational engine live tests and the demo-lab proof normally skip, with a reason, when SQL Server `.\SRI` or sysadmin rights are missing; with the switch a missing server fails them instead.

### Email intake test server (build-email-intake)

**For the tests.** The `[IMAP]` tests in `tests/AgentPlatform.EmailIntake.Tests` start their own GreenMail container:
- Container `email-intake-greenmail-test`, IMAPS on `127.0.0.1:6894` and SMTP on `127.0.0.1:6826`.
- They need Docker Desktop to be running. If Docker is not available, those tests report **Skipped** with the reason.

**For a local Runner.** Run `scripts\email-test-server.ps1`. It starts container `email-intake-greenmail` with IMAPS on `127.0.0.1:6893` and SMTP on `127.0.0.1:6825`.
- The certificate and passwords are generated into the git-ignored `scripts/.email-test-server/`.
- The script prints the certificate pin. Put it in `EmailIntake:Development:PinnedSpkiSha256`.
- Stop the server with `-Action stop`.

The Runner polls only when `EmailIntake:Enabled` is true. The Runner's `appsettings.Development.json` sets it, and also allows the loopback server on port 6893.

**For the demo lab (IMAPS).** The lab's smtp4dev serves only plaintext IMAP (port 6626), which intake refuses by design (EI-C09). `scripts\demo-lab-up.ps1` therefore also starts a small TLS front, `demo-lab/imaps-proxy`, on **127.0.0.1:6628** (implicit TLS), relaying to the plaintext port on loopback. It makes its own certificate on first start (RSA 2048, CN=localhost, SAN localhost and 127.0.0.1, one year) in the git-ignored `demo-lab/.local/imaps/` and writes the pin to `demo-lab/.local/imaps/pin.txt`; the up script prints it. Lab TLS trust is a Development-only setting of the Runner (`EmailIntake:Development`): nothing else changes, and the proxy itself refuses to run outside Development.
- Connection values (Console: Agent Hub > Connectors > Connections > Mailbox): server `127.0.0.1`, port `6628`, security **implicit TLS**, login = a vault Mailbox login with user `ap-invoices@demo.local` and the password `DEMOLAB_MAIL_PASSWORD` from `demo-lab/.local/demolab.env`, folder `INBOX`. Add `127.0.0.1:6628` to that login's allowed hosts (approved by a second Admin).
- Runner: `EmailIntake:Development:PinnedSpkiSha256` = the pin from `pin.txt` (put it in user secrets for the Runner, or in your local `appsettings.Development.json`; never commit it). `AllowedPorts` in the Runner's `appsettings.Development.json` already lists 6628. Restart the Runner after setting the pin.
- Side labs use `DEMOLAB_IMAPS_PORT` (default 6628) next to the other `DEMOLAB_*_PORT` overrides. The plaintext 6626 stays for the lab's own tools (the smoke test, the scoring script).
- Manual check without the Runner: open a TLS connection to 127.0.0.1:6628 (accept the certificate), read `* OK smtp4dev`, then `a1 LOGIN ap-invoices@demo.local <password>` answers `a1 OK LOGIN completed.`

## The Browser engine: installing Chromium, enabling it, testing it

The Browser engine (`src/BrowserEngine`) drives a real Chromium. The browser is installed once, by a script, at install time. The Runner and the tests never download it
(threat model BE-C46), and the version is locked to the exact `Microsoft.Playwright` package (`[1.65.1]`, only in `AgentPlatform.BrowserEngine.Playwright`), so the browser
revision cannot drift from the library.

**Install.** `scripts/dev-up.ps1` (and `.sh`) installs it as its last step, into the git-ignored `.browsers` folder at the repository root. It skips when Chromium is already
there, and a failure only warns (`-SkipBrowsers` / `SKIP_BROWSERS=true` skip the step). To run only that step:

```powershell
scripts\install-browsers.ps1            # Windows;  -BrowsersPath <folder> to choose the folder, -Force to reinstall
```

```bash
scripts/install-browsers.sh             # Linux/macOS; --path <folder>, --force, --with-deps (OS libraries, root only; the container build uses it)
```

On Linux a developer machine also needs Chromium's OS libraries once: `sudo` the driver's `install-deps chromium` (CI does exactly that), or use the container.

**Enable it for the dev Runner.** `scripts/dev-services-up.ps1` (and `.sh`) turns the engine on for the Agent Runner Worker only, and only in Development, when `.browsers` holds Chromium:
it sets `BrowserEngine__Enabled=true` and `BrowserEngine__BrowsersPath=<repo>\.browsers` in the Runner's own environment. If Chromium is missing the script says so and leaves the engine off.
The setting `BrowserEngine:Enabled` is `false` by default everywhere else (Production configuration never turns it on; a deployment does). A Runner started with the flag on but no browsers
logs a warning (`The Browser engine is not registered (BROWSERS_MISSING) ...`) and does not register the engine, so the browser operations stay unavailable instead of failing at run time.
Other keys (`BrowserEngine:WorkRoot`, default a folder under the OS temp path, `AllowedPorts`, limits) are described in the engine's options class `BrowserEngineOptions`.

**Offline or enterprise network.** Two options, neither needs internet at run time:

1. Point the install step at an internal mirror: set `PLAYWRIGHT_DOWNLOAD_HOST=https://your-internal-mirror` in the shell that runs the install script (this step only).
2. Copy a folder installed elsewhere: `scripts\install-browsers.ps1 -From <folder>` or `scripts/install-browsers.sh --from <folder>`, where the folder holds `chromium-*` (take it from
   another machine's `.browsers` folder produced by the same script at the same Playwright version). Or skip the copy and set `BrowserEngine:BrowsersPath` (or `PLAYWRIGHT_BROWSERS_PATH`) to that folder.

**Running the browser tests.** The unit tests need nothing. The live tests need Chromium and skip, with a reason, when it is missing. `AGENTPLATFORM_REQUIRE_LIVE=1` turns a missing Chromium into a failure (CI sets it).
The live tests start a local test website and an egress proxy on ports in the 78xx range (the test site uses 7801 and neighbours), so keep those free. The end-to-end path test also needs a migrated test database:

```powershell
$env:AGENTPLATFORM_TEST_DATABASE='AgentPlatformTest'    # never AgentPlatformDev
$env:AGENTPLATFORM_REQUIRE_LIVE='1'
dotnet test tests/AgentPlatform.BrowserEngine.Tests
```

**Container.** The Runner image (`src/AgentRunner/AgentPlatform.AgentRunner.Worker/Dockerfile`) contains Chromium and its OS libraries, installed at build time, runs as a non-root user and keeps
Chromium's sandbox on. That needs unprivileged user namespaces, so run it with the allow-list seccomp profile `infra/k8s/seccomp/agent-runner-browser.json` (the containerd/moby default plus unconditional
`clone`, `clone3`, `unshare`, `setns`; `io_uring_*`, `userfaultfd`, `bpf`, `perf_event_open`, `keyctl` and the mount family stay denied) and, when you drop all capabilities, add back `SYS_CHROOT`:
`docker run --security-opt seccomp=infra/k8s/seccomp/agent-runner-browser.json --cap-drop ALL --cap-add SYS_CHROOT --security-opt no-new-privileges ...`. Never use `--no-sandbox` or an unconfined profile.
The engine is off in the image and off in the Kubernetes base (`infra/k8s/base/execution`, `RuntimeDefault` seccomp). The Kustomize component `infra/k8s/components/browser-engine` turns it on
(`BrowserEngine__Enabled=true`, the `Localhost` profile, `SYS_CHROOT`, the `/dev/shm` and `browser-work` volumes, larger memory); the dev and staging overlays include it, prod does not (open owner decision).
Node prerequisites (profile installed under the kubelet seccomp folder, unprivileged user namespaces, Ubuntu 24.04 AppArmor setting, OpenShift SCC) are in `infra/k8s/seccomp/README.md`.


## Cleaning test data out of AgentPlatformOwnerTest

Integration tests on the shared `AgentPlatformOwnerTest` database add a tenant (with users, projects, workflows, runs, queues, connections and so on) for almost every test and never remove it, and some tests leave private schemas (`cf<10 hex>`, `rs<10 hex>`, `dtt<12 hex>`) behind. `scripts\dev-cleanup-test-data.ps1` removes both.

```powershell
scripts\dev-cleanup-test-data.ps1            # dry run: prints how many rows per table and how many schemas would go
scripts\dev-cleanup-test-data.ps1 -Apply     # deletes, in batches (-BatchSize, default 2000), children before parents
```

- **Refuses** any database other than `AgentPlatformOwnerTest` (so never `AgentPlatformDev`) and any non-local server. It never creates or drops a database and never changes a constraint.
- **Keeps** the dev seed tenants (`11111111-1111-1111-1111-...`) and their data, and any tenant or schema younger than `-MinAgeMinutes` (default 60), so a test run in progress is not cut under. Do not run `-Apply` while a suite runs against OwnerTest.
- **Deletes**, per doomed tenant, every row of every table with a `TenantId` and of every table that reaches one through foreign keys, then the tenants, then users who belonged only to those tenants and are no longer referenced. The order is read from the live foreign-key graph; cyclic keys (connections, revisions, definitions, run rerun link, comment parent) are broken by setting their nullable column to NULL first.
- **Leaves audit alone.** `audit.AuditEvents` is append-only and hash-chained, the application roles are denied UPDATE and DELETE on it, and removing rows would break the chain. Its `TenantId` has no foreign key, so rows of deleted tenants simply stay. Reference tables, service accounts, `registry.AllowedCredentialScopes` (no tenant column) and the fixed-name test schemas (`dtapprapitests`, `dtgwtests`, `dtpapitests`, `dt`) are also left.
- Always run the dry run first and read the counts.

## Isolated databases for build chunks and agents

Build agents never use `AgentPlatformDev` or the default ports. Each chunk creates its own
database, such as `AgentPlatformSync`, by running the migration tool with its connection string pointed there, and
points the tests at it with `AGENTPLATFORM_TEST_DATABASE`. Use ports in the 61xx
range for any services it starts. The full recipe is in the repo root `CLAUDE.md`.

### Test isolation from the dev worker

The Durable Task SQL provider does not isolate by task hub name: every
instance on schema `dt` shares one queue. The Agent Runner and Gateway test
suites therefore use private schemas (`dtt<hash>` per replay test,
`dtgwtests` for Gateway tests, a `cf...` schema per control-flow host) so a
running dev worker never consumes test instances and tests never consume your
runs. The production default schema (`dt`) is unchanged.

## Running the walking skeleton after `dev-up`

```bash
dotnet run --project src/Skeleton/AgentPlatform.Skeleton.Runner
# in a second terminal:
dotnet run --project src/Skeleton/AgentPlatform.Skeleton.WebApi
```

See `.claude/skills/build-walking-skeleton/SKILL.md` for what this exercises
end to end (a real DTF orchestration, a real HTTP connector call, restart/
resume).

## LLM provider keys: the key-encryption key and setting a key safely

Provider API keys (Anthropic, OpenAI) are no longer read from user-secrets or appsettings. They are set per tenant or per project through the Web API Gateway (the Console's Models and AI keys pages, or `PUT /api/v1/llm/provider-keys/{providerId}` and `PUT /api/v1/projects/{projectId}/llm/provider-keys/{providerId}`), are write-only (the API only ever shows "set", the last 4 characters and when it changed), and are resolved per call: the project's key, then the tenant default (unless the tenant turned on "require project keys"). The old `LlmProviderKeys:anthropic` user-secret is not read any more; set the key through the API instead.

Without Vault, keys are stored encrypted (AES-256-GCM) under a key-encryption key (KEK) that comes from configuration. With neither a KEK nor Vault, setting a key is refused (category `KeyStorageNotConfigured`); the platform never stores a key in plaintext.

1. Generate a KEK once per machine. It is 32 random bytes, base64 encoded, and it must never be committed:

   ```powershell
   # Works in Windows PowerShell 5.1 and PowerShell 7:
   $b = New-Object byte[] 32; [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
   ```

   Use this cryptographic generator only; do not build the key from `Get-Random`, which is not a cryptographic source.

2. Give it to every host that stores or uses keys (the Web API Gateway stores keys and serves Studio chat; the Agent Runner uses them for runs). Both must hold the SAME KEK, or one host cannot decrypt what the other stored. Use user-secrets per project, or an environment variable:

   ```powershell
   dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKey" "<base64 from step 1>" --project src/WebApiGateway/AgentPlatform.WebApiGateway.Api
   dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKey" "<base64 from step 1>" --project src/AgentRunner/AgentPlatform.AgentRunner.Worker
   # or: $env:LlmGateway__ProviderKeys__KeyEncryptionKey = "<base64 from step 1>"
   ```

   `LlmGateway:ProviderKeys:KeyEncryptionKeyId` (default `kek-1`) names the KEK and is stored with each ciphertext. A wrong-length or non-base64 KEK stops the host at startup with a message that names the setting and never prints the value. A row written under a key id the host does not hold is refused with a decryption error, never guessed at and never replaced by another key; see "Rotating the key-encryption key" below.

3. Set a key through the API or the Console as an Admin (or as a Project Owner for their own project), never through a file. For example, with an Admin bearer token in `$token`:

   ```powershell
   Invoke-RestMethod -Method Put -Uri http://localhost:5000/api/v1/llm/provider-keys/anthropic `
     -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/json' `
     -Body (@{ apiKey = (Read-Host -AsSecureString "Key" | ConvertFrom-SecureString -AsPlainText) } | ConvertTo-Json)
   ```

   `ConvertFrom-SecureString -AsPlainText` needs PowerShell 7. On Windows PowerShell 5.1 read the key like this instead:

   ```powershell
   $secure = Read-Host -AsSecureString "Key"
   $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
   try { $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
   # then use -Body (@{ apiKey = $plain } | ConvertTo-Json) and remove the variable: Remove-Variable plain
   ```

   The key is held in memory only for that request. Do not paste a real key into a script, a test, `appsettings*.json` or a commit. Tests use obvious fakes such as `sk-test-...` and generate their own KEK in memory.

Settings that apply (all optional, none committed): `LlmGateway:ProviderKeys:KeyEncryptionKey`, `LlmGateway:ProviderKeys:KeyEncryptionKeyId`, `LlmGateway:ProviderKeys:CacheSeconds` (resolved-key cache, at most 30), and for Vault `LlmGateway:Vault:Address`, `LlmGateway:Vault:SecretPathPrefix` (a KV v2 data path that contains `/data/`, for example `secret/data/llm-gateway`; any other value stops the host at startup) and `LlmGateway:Vault:Token` (Vault wins over the KEK when its address is set; the token comes from user-secrets or an environment variable, never appsettings). If you change `SecretPathPrefix`, list the old value in `LlmGateway:Vault:PreviousSecretPathPrefixes` (an array, each validated like the current prefix) so a later replace can delete the secret left at the old path; a stored old path under any other prefix or mount is never deleted and a Warning is logged. A key change made through one host reaches the other host within the cache lifetime (30 seconds at most); the host that handled the change applies it at once.

### Rotating the key-encryption key (rolling, no re-entering of keys)

Configure a key ring instead of the single key. Every host that reads provider keys (Platform API and the Runner worker) needs the same ring:

```powershell
# index 0 = the key rows are written under today, index 1 = the new key; the active id is the one used to ENCRYPT
dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Id" "kek-1" --project src/PlatformApi/AgentPlatform.PlatformApi
dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Key" "<existing base64>" --project src/PlatformApi/AgentPlatform.PlatformApi
dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Id" "kek-2" --project src/PlatformApi/AgentPlatform.PlatformApi
dotnet user-secrets set "LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Key" "<new base64 of 32 random bytes>" --project src/PlatformApi/AgentPlatform.PlatformApi
dotnet user-secrets set "LlmGateway:ProviderKeys:ActiveKeyEncryptionKeyId" "kek-2" --project src/PlatformApi/AgentPlatform.PlatformApi
```

(The single `KeyEncryptionKey` / `KeyEncryptionKeyId` pair still works and is a one-key ring; do not set it together with `KeyEncryptionKeys`. Startup refuses a key that is not 32 bytes, duplicate ids, two ids with the same key material, an active id that is not in the ring, an id over 50 characters, and a ring of several keys with no active id; the messages never print a key.)

1. **Add the new key as active, keep the old one**, and restart every host. New and replaced keys are now encrypted under `kek-2`; existing rows still decrypt under `kek-1`.
2. **Count rows per key id** (operator command, no HTTP endpoint exists because the platform has no platform-admin role): `dotnet run --project src/PlatformApi/AgentPlatform.PlatformApi -- --provider-key-kek-counts`. The output (NLog) lists each key id, its row count and whether this host holds the key. At every host start an Error line is also logged for any key id with rows that the host does not hold.
3. **Rotate**: `dotnet run --project src/PlatformApi/AgentPlatform.PlatformApi -- --rotate-provider-keys` (optional `--max-rows=N` to do it in slices). It re-encrypts row by row (tenant and project keys, not Vault rows) with a compare-and-swap, so a key replaced or deleted while it runs is left alone. It is safe to stop and rerun, and the platform keeps serving calls throughout. Exit code 0 means every row is on the active key; 1 means some remain or could not be decrypted (see the log); 2 means a configuration or database failure. The run and its counts are in the log with timestamps.
4. **Confirm zero rows on the old id** by running the counts command again (or `SELECT KekId, COUNT(*) FROM llm.TenantProviderKeys GROUP BY KekId`, and the same on `llm.ProjectProviderKeys`).
5. **Remove the old key** from the ring and restart the hosts. Do not remove it earlier: any row still under it would fail to decrypt, and calls that need it would fail (they do not fall back to another key).

Rollback: set `ActiveKeyEncryptionKeyId` back to the old id while keeping both keys in the ring, restart, and rotate again; rows move back to the old key.

A Vault-held key is replaced only on a host that has Vault configured; replacing it on a host without Vault is refused (`KeyStorageNotConfigured`, HTTP 409) so the secret is never orphaned.

The dev tenant's model routing is seeded into the database (`llm.Routes`), so `classification` and `deep-reasoning` calls go to Anthropic and need a key for the project (or a tenant default) before an agent or Studio chat call can succeed. An Admin can point those routes at `fake-provider` (no key needed) from the Models page, or with `PUT /api/v1/llm/routes/ComplexityHint/{hint}`.

## Viewing traces and metrics locally (OpenTelemetry)

Every host (Platform API, Agent Runner Worker, Credential Broker) emits OpenTelemetry traces and metrics, but exports **nothing** until you
switch an exporter on. With no setting a host starts normally, creates the spans in memory for log correlation, and sends them nowhere.
The wiring is one call per host (`AddPlatformTelemetry`) into one adapter project, `AgentPlatform.Observability.OpenTelemetry`; the
components themselves only use `System.Diagnostics` and the Observability interfaces, so the backend can be replaced without touching them.

### Configuration keys

All keys live under `Observability` and can be set in configuration or as environment variables (`Observability__Otlp__Endpoint`, and so on).
Dev `appsettings` never set an endpoint or headers; keep it that way, and put credentials only in environment variables or a secret store.

| Key | Meaning |
| --- | --- |
| `Observability:Exporter` | `Otlp`, `File` or `Null`. Unset keeps the older per-group keys (`GeneralTraceExporter`, `LlmSpanExporter`, each `File` or `Null`). `File` writes the library's own span records (every LLM call span, and the run-start enrichment record) as JSON lines to `observability-logs/*.jsonl`; run, node and tool call spans are only available through `Otlp`. `Otlp` sends traces and metrics over OTLP (the file-style groups are then discarded so nothing is exported twice). |
| `Observability:Otlp:Endpoint` | Collector or backend base URL. Empty means no OTLP exporter is registered and nothing fails. |
| `Observability:Otlp:Protocol` | `grpc` (default) or `http/protobuf`. For `http/protobuf` the host appends `/v1/traces` and `/v1/metrics` to the endpoint. |
| `Observability:Otlp:Headers` | `key=value,key2=value2` request headers (for example an API key). Secret: environment variable or secret store only. Never logged, never put on a span. |
| `Observability:Otlp:SamplingRatio` | Fraction of new traces to sample, 0 to 1 (default: `Observability:SampleRate`, default 1). |
| `Observability:Otlp:ExportMetrics` | `false` for a traces-only backend such as a local Phoenix (default `true`). |
| `Observability:Otlp:ServiceName` | The `service.name` resource attribute (default: the host's assembly name). |
| `Observability:CaptureContent` | `true` attaches prompt and response text to LLM spans, after the same redaction as run payloads. **Off by default**; with it off no span, record or metric carries prompt or response content. |

### What is emitted

- **Traces, one run is one trace.** The Platform API request span (ASP.NET Core), then `run.start` (the hand-off into the task hub), then `run`, then one `node`
  per node execution, then `chat <model>` (the LLM call, emitted only by the LLM Gateway) and `tool.call` (at the Toolkit boundary, with the connector's HTTP
  request as its child). HttpClient propagation also carries the context from the Runner to the Platform API (`/internal/v1`) and to the Credential Broker, and
  SQL calls appear as spans (the Durable Task Framework's own polling procedures are filtered out). A trigger fire is its own root (`trigger.fire`); the run it
  starts is a new trace whose `run.start` carries a link to the fire. An SLA sweep that escalated something is its own root trace (`approval.sla_sweep`).
- **LLM spans** keep the OpenInference attributes (`openinference.span.kind`, `llm.model_name`, `llm.provider`, `llm.token_count.*`) and also carry the
  OpenTelemetry GenAI attributes (`gen_ai.system`, `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.usage.input_tokens`,
  `gen_ai.usage.output_tokens`, `gen_ai.operation.name`), plus `tenant.id`, `project.id`, `user.id`, `run.id`, `node.id` and `platform.cost.usd`.
  All names are defined once in `TelemetryAttributeNames`.
- **Metrics** (meter `AgentPlatform`): `agentplatform.llm.tokens` and `agentplatform.llm.cost` by tenant, project, user and model; `agentplatform.llm.duration`;
  `agentplatform.run.count` and `agentplatform.run.duration` by outcome; `agentplatform.approval.wait` by decision. Metric labels are always bounded: never a
  run, node or trigger id.
- **Never in telemetry (spans, metrics, exported records):** tokens, API keys and key ids, Vault paths, service-account secrets, claim sets, raw payloads, SQL text, and (by default) prompts and
  responses. A service account's `client_id` is allowed. Server logs may carry `ProviderKeyId`, and an orphaned old Vault path is logged at Warning.
- **Logs.** NLog is unchanged. Each host's console and file lines now read `...|logger|trace=<TraceId>|span=<SpanId>|message`, so a log line can be matched to its
  trace (the `${activity}` renderer comes from the `NLog.DiagnosticSource` package). Lines written outside any span show empty ids.

### Sampling and errors

Head sampling uses the ratio above, and a span that ends in **error is always exported**, whatever the ratio. That guarantee is per span. Keeping the healthy
siblings of a failed span (the whole trace) needs tail sampling, which belongs in the collector (for example the OpenTelemetry Collector's `tail_sampling`
processor with an error status policy), not in the host.

### Telemetry security rules

- **Propagation is W3C `traceparent` only.** No `baggage` or `tracestate` is sent or read, and run, tenant, user and project ids never travel in baggage. By
  default a `traceparent` is sent on every outbound call. Set `Observability:Propagation:TraceContextHosts` to the platform's own host names to restrict it;
  loopback is always allowed. The orchestration input stores the traceparent only; an inbound `tracestate` is discarded.
- **Public routes start a new trace.** A request from a user principal does not adopt the caller's trace id or sampled flag: it starts a new root and records a
  link to the supplied context. Only `/internal/v1` requests authenticated with a valid platform service token continue an incoming parent; all others start a new root and link the caller's context. The Credential Broker does not yet apply this edge (follow-up).
- **OTLP endpoint.** A plain `http://` endpoint to a non-loopback host registers no exporter and logs a value-free error (the host still starts), unless
  `Observability:Otlp:AllowInsecureEndpoint` is `true`. Headers are never attached to a non-loopback `http://` endpoint, even with that flag.
- **Shared collector.** Spans and metrics carry tenant ids, project ids and user GUIDs (and `client_id` of service accounts). A collector shared by several
  tenants therefore holds all of them: isolating who can query it is the operator's responsibility. There is deliberately no tenant self-service OTLP target.
  Trigger-fire links carry ids only, never payloads. Server spans do not carry `client.address` or `user_agent.original`.
- **Content and secrets.** `Observability:CaptureContent` is host configuration only (no API or Console setting changes it) and logs one value-free startup
  warning when on. Exception events are off, URLs keep only the origin, provider key shapes (`sk-`, `sk-ant-`, `sk-proj-`, `Bearer`) are redacted, and the
  exporters' own HttpClient loggers are removed entirely (`RemoveAllLoggers`) and every other client's logged header values are redacted, so the OTLP headers never reach a log. Each host's `nlog.config` also drops `System.Net.Http.HttpClient.*` lines below Warning, because the Information lines (`Start processing HTTP request <url>`, `Sending HTTP request <url>`) carry full outbound URLs that may hold secrets in tool or webhook URLs. The `model` metric label is bounded to catalog ids or `unknown`.
- 4xx responses on server spans are not errors; only 5xx and exceptions are.

### Looking at traces on your machine (needs Docker)

**Quickest way (Aspire dashboard):** one command starts the dashboard and points all three hosts at it. Docker Desktop must be running:

```powershell
.\scripts\dev-services-up.ps1 -Telemetry      # then open http://localhost:18888
```

Without `-Telemetry` the hosts export nothing, as before. To use Jaeger or Arize instead, set up manually:

Start one of the optional, off-by-default compose profiles. Both listen on `127.0.0.1` for OTLP gRPC (4317) and OTLP HTTP (4318); run only one at a time.

```powershell
docker compose --profile telemetry up -d otel-dashboard          # .NET Aspire dashboard (traces, metrics, logs) at http://localhost:18888
# or
docker compose --profile telemetry-jaeger up -d jaeger           # Jaeger (traces only) at http://localhost:16686
```

Then start the services with the exporter switched on (the start scripts pass the environment through):

```powershell
$env:Observability__Exporter = 'Otlp'
$env:Observability__Otlp__Endpoint = 'http://localhost:4317'
$env:Observability__Otlp__Protocol = 'grpc'
.\scripts\dev-services-up.ps1
```

Start a run from the Console or the API, then open the dashboard: the run is one trace across the Platform API and the Runner, and the LLM and tool calls
sit under their node. Stop with `docker compose --profile telemetry down`. Without Docker, set `Observability__Exporter=File` and read the LLM span lines under
`observability-logs/` in each host's folder (run, node and tool call spans need an OTLP backend).

### Example: Arize Phoenix and Arize AX over OTLP with OpenInference

The LLM spans already use OpenInference attribute names, so an Arize backend reads them as LLM spans with no code change. Only configuration differs.
The values below are placeholders; put real keys in environment variables or a secret store, never in a committed file. Check Arize's current
documentation for the exact header names of your account type.

Phoenix, self-hosted on your machine (traces only, so metrics are switched off):

```powershell
docker run -d --name phoenix -p 6006:6006 arizephoenix/phoenix:latest
$env:Observability__Exporter = 'Otlp'
$env:Observability__Otlp__Endpoint = 'http://localhost:6006'
$env:Observability__Otlp__Protocol = 'http/protobuf'      # the host appends /v1/traces
$env:Observability__Otlp__ExportMetrics = 'false'
```

Arize AX (hosted):

```powershell
$env:Observability__Exporter = 'Otlp'
$env:Observability__Otlp__Endpoint = 'https://otlp.arize.com'
$env:Observability__Otlp__Protocol = 'grpc'
$env:Observability__Otlp__ExportMetrics = 'false'
$env:Observability__Otlp__Headers = 'space_id=<your-space-id>,api_key=<your-api-key>'   # placeholders; secret
```

To send general traces to one backend (Tempo, Jaeger) and LLM spans to Arize, run an OpenTelemetry Collector between the hosts and the backends and route by
span attribute (`openinference.span.kind`); the hosts then only ever know the collector's endpoint. Prompt and response text stays off unless
`Observability__CaptureContent=true`; check your data-residency decision before switching it on for a hosted backend.

## Talking to the local Vault dev server

```bash
export VAULT_ADDR=http://localhost:8200
export VAULT_TOKEN=devonly-root-token   # dev-mode only - see docker-compose.yml
vault status
```

This is a throwaway, unseal-free dev server - see
`infra/terraform/vault.tf`'s header comment for why Staging/Prod run a
structurally different (HA, real-unseal) Vault, and
`docs/network-isolation-design.md` for how the Credential Broker's own network
access to Vault is scoped once that service exists.
