# ADR 0005: Runs execute on machines, one run in one session

<!-- File: 0005-execution-machines.md. Architecture decision record for running workflows on remote VMs, OpenShift (OCP) and cloud
     containers: machines as the execution unit, machine groups assigned to projects (no capability pools), every Agent Runner carrying
     every engine, a run assigned to one machine and executed there in one session, central orchestration (option B), per-machine
     identity, machines shared only outside Prod, triggers that name a machine or the project's group, and the Console changes.
     ADR 0004 is reserved for deterministic agents (parked owner idea, 2026-11-19). -->

- **Status:** Accepted in direction (owner, 2026-11-19): **option B, central orchestration** (section 3.4). Owner answers to section 6 recorded the same day: ephemeral machines end and resume on a fresh one; machines shared across tenants outside Prod only; machine groups assigned per project; moving a run is Admin only. Not scheduled: build after the AP milestone, next to `build-deployment-target`. **The owner reviews the build design before any code is written** (section 7).
- **Diagram:** option B, central orchestration (artifact "Central Orchestration, Option B", 2026-11-19).
- **Source of truth (owner, 2026-11-19):** "Execution was built to run remote VMs, OCP, cloud serverless machines." "What is pools here. It should just be machines." "Agent runner should have access to all engines." "Workflow run request is picked by the runner. Workflow can have multiple agents, pick mail from mailbox, use browser to read the data based on mail, query db for reading and updating, create an excel or csv report. All should be taken care by the runner in that one logged in session."
- **Related:** spec section 6 (Agent Runtime, `ISessionProvider`), section 7 (Agent Runner), ADR 0001 (engines, artifact store), ADR 0003 (secrets), `docs/network-isolation-design.md`, chunks `build-deployment-target` and `build-network-boundaries`.

## 1. Decision in one paragraph

A **machine** is the only execution unit: a VM, a desktop or server, an OpenShift pod or a cloud container where one Agent Runner is installed. Machines are collected into **machine groups**, and each project is assigned a group (per environment, where an installation has several). Each runner is bound to one installation (Dev, UAT or Prod URL, ADR 0006); a Prod installation has only tenant-owned machines, while Dev and UAT machines may be shared across tenants. Every runner carries **every engine** (HTTP API, relational, documents and PDF, browser, mail, file output), so any machine can run any workflow and groups are about access and capacity, never about capabilities. A run request names a machine in the project's group or says "any machine" in that group. A runner **picks it up and the whole run is assigned to it**: every agent, tool call and step, the sub-workflows and the resumes after approvals execute on that machine, in one run session. The run session holds the mailbox connection, the browser context, the database connections and a run workspace folder, and all of the run's agents share it until the run ends. **Workflow logic and every platform database connection stay central** (option B): the orchestration runs in a central host, sends each step only to the run's machine, and machines reach the platform only through Platform API endpoints over outbound HTTPS. **No machine holds a SQL connection string.** Each machine has its own enrolled identity and can be revoked on its own.

## 2. Today (master, 2026-11-19)

- Every Agent Runner Worker connects to the central SQL Server and serves one shared DTF task hub (`AgentPlatform`, schema `dt`). Whichever worker is free takes the next step, so a run is not tied to a machine.
- `DurableTask:ServedEnvironment` (default `Dev`) is used only by `RegistrySubWorkflowVersionResolver`. Because the hub is shared, **a Prod run that calls a sub-workflow gets the sub-workflow's Dev version.** This bug is fixed independently of this ADR (decision 3.10).
- All runners share one service account (`agent-runner`) and one private key.
- No machine registry, heartbeat or capacity exists. `SessionCapacity:DefaultMaxConcurrentSessions` is host configuration.
- `ISessionProvider` exists as a contract, with no implementation.
- Triggers (`registry.Triggers`) have a workflow, type, config and enabled flag, with no target. The scheduler runs only in the Platform API.
- Run history records no machine.
- The local artifact store works only on one machine.

## 3. Decisions

**3.1 Machines and machine groups (owner, 2026-11-19).**
- A **machine** is registered by name, with its environment, kind, maximum concurrent runs and status.
- A **machine group** holds one or more machines and serves one environment. An Admin creates groups and assigns them to projects: **each project has one group per environment** (for example "Finance Dev" and "Finance Prod"). One group may serve several projects. A machine may sit in several groups of the same environment.
- A run executes only on a machine in its project's group for the run's environment. "Any machine" means any machine in that group with a free slot.
- A project with no group for an environment cannot start runs there; Start run and trigger save say so plainly.
- Groups are for **access and capacity only**. There are no capability labels and no routing by capability, because every machine has every engine (3.2). This is what the owner rejected as "pools". (Amendment A1, section 9, proposes placement by *machine-reported* engines, never by labels people assign.)

**3.2 Every runner carries every engine.**
- One installable runner per platform build, containing every engine that has a runtime: HttpApi, Relational, Documents (PDF worker), Browser (Playwright and its browsers), Mail (when built) and File output (CSV and Excel).
- A machine reports the health of each engine with its heartbeat, for example "browser installed, version N". A machine with an unhealthy engine stays online, and runs that reach that engine fail with a clear error. It is never silently routed elsewhere.
- Alternative: capability labels and routing by capability. Rejected: splitting engines across machines would break the single session (3.3).
- **Proposed amendment A1 (2026-11-30, awaiting owner):** the software is the same everywhere, but the host decides what can run. A Linux pod can never drive a Windows desktop application. See section 9.

**3.3 One run, one machine, one session.**
- The runner that picks up a run executes all of it: every agent and step, fork and join branches, for-each iterations and sub-workflows (in the same session), and every resume after a wait or an approval.
- The **run session** is created when the run starts on the machine and closed when it ends, on every path:
  - **Workspace:** a run folder for intermediate files, such as a downloaded PDF or a CSV being built.
  - **Engine sessions** opened on first use and reused by later steps and agents: the mailbox connection, one browser context, and database connections.
  - **Credential leases**, from the Credential Broker per use (unchanged), revoked at step end.
- Runs on the same machine are isolated from each other: their own workspace, browser context and connections, and no shared cookies or files.
- **Parallel branches inside one run (F2):** fork/join branches and for-each iterations share the run's browser context, so two branches must never drive the same page. Each branch gets its own tab in the shared context, or browser steps of one run execute one at a time. The build design picks one and tests it.
- **Today's gap this closes (F7):** on current master a run that keeps one browser session across steps breaks as soon as there are two runners, because the next step can land on another worker and the browser engine reports the session lost. Assigning the run to one machine fixes this.
- Files a step produces (reports, downloads) are copied to the artifact store at step end, so the run's record does not depend on the machine's disk.
- Alternative: dispatch each step to whichever machine is free (the previous recommendation). Rejected by the owner: the mailbox, browser and report steps share state that must stay together.

**3.4 Central orchestration; the run's steps execute on its machine (option B, owner 2026-11-19).**
- **Machines never connect to the platform's SQL Server** (owner: "we cannot have sql connection strings lying in machines. it is not scalable. any change in db, requires deploying the runners in all machine"). Only central hosts hold platform connection strings.
- **The orchestration host** runs the Durable Task workers centrally. Whether it runs inside the Platform API process or as a separate central host is a **configuration setting** (owner). It runs the workflow logic, timers, approvals, cancel and sub-workflows, and is the only orchestration code; machines carry none.
- **Assignment:** a request for a named machine (which must be in the project's group for the run's environment) is assigned to it; a request for "any machine" is written to a run-request table and the first machine of that group with a free slot claims it (conditional update, the queues claim pattern). Run history records `MachineId`.
- **Step execution:** every activity that touches the outside world (engines, tool calls, agent tool loops, browser, mail, files) becomes a work item for the run's machine only. The runner long-polls a Platform API machine route (for example `/internal/v1/machines/me/work`), executes the step inside the run session it already holds, and posts the result. The orchestration waits on that result. This is a versioned orchestration change.
- **The session is not reopened per step.** The run session lives on the machine from the run's start to its end; central sequencing only says "next step". Logins happen once per session, and again only after a wait (3.8).
- **Everything else machines need goes through the Platform API**, authorised per machine and tenant: definitions and connection details, artifact upload and download, audit records, heartbeats and engine health.
- **Writes too, not only reads (F10):** step records, run status, the cost ledger, audit rows and artifacts are written by the central host or through Platform API routes, never from the machine to SQL Server.
- **Credential Broker:** unchanged, a direct HTTPS call authenticated by the machine's own signed assertion (owner: fine). Machines outside the central network then need an HTTPS route to the Broker; that ingress (per-machine assertion, rate limits, no other routes) is designed in the build review and recorded in `docs/network-isolation-design.md` (F11).
- **LLM calls go through a central route (F9).** Today the LLM Gateway runs in process inside the Runner: it holds the project's provider key and writes `observability.CostLedger` to SQL Server. Neither may live on a machine. The agent's loop runs on the machine (its tool calls need the run session), and each model call goes to a Platform API route that runs the LLM Gateway centrally, where provider keys, budgets, redaction and cost recording stay.
- **Customer systems** (their databases, mail servers, portals, APIs) are reached from the machine by its engines; that is the point of running there.
- **Why not hand the orchestration itself to the machine (option A, rejected):** it would put orchestration code and DTF versions on every machine, so every workflow-engine change would need every runner redeployed, a run moved to another machine would have to replay on the same runner version, and DTF would need a custom storage backend over HTTPS. Option B needs one central deploy for those changes; machines change only when an engine changes.
- This replaces the per-machine task hubs of the earlier draft and removes the multi-hub spike.

**3.5 Machine identity and enrolment.**
- **A runner is installed against exactly one installation URL** (owner, 2026-11-19; ADR 0006, 3.7). Every other platform address it needs is discovered from that installation at enrolment, and it refuses work, tokens or discovery from any other installation. Moving it to another installation means re-enrolling there.
- An Admin creates a machine in the Console and gets a **one-time enrolment token**, valid for a short time and for one use, naming the installation that issued it.
- The runner generates its key pair on the machine and registers only the public key using that token. The private key never leaves the machine and is never shown.
- Each machine is its own service account with the runner's `svc.*` set. A **machine in a Prod installation is bound to one tenant** and registered by that tenant's Admin. A **shared machine** (Dev and UAT installations only, 3.12) is registered by a platform operator and is bound to no tenant. Either way, the Credential Broker and the Platform API accept a machine's token only for work of runs assigned to that machine, and take the acting tenant from that run, never from the machine or the request.
- **Token validation changes (F5):** the Platform API trusts one service public key today and rotating it needs a coordinated restart. Per-machine keys need lookup by key id on every request, and revoke must take effect without a restart. This is a real authentication change, built and reviewed as one.
- **Revoke** disables the account at once; with no SQL login on machines (3.4), revoking the token contains the machine completely. Enrol, revoke, disable and every refused machine token are written to the audit trail through `IAuditWriter`.
- Today's shared `agent-runner` key remains only for a single-machine development setup.

**3.6 Machine kinds.**
- **Standing:** a VM, desktop or server that stays up. The runner runs as a service, or in a logged-in OS user session when a visible browser or the desktop is needed. Runs pause and resume on it for as long as it lives.
- **Ephemeral:** an OpenShift pod or a cloud container started for runs and stopped afterwards (Azure Container Apps jobs, AWS Fargate, Cloud Run jobs). It enrols with a launch token from the platform and is removed when it stops. **A run that waits ends its container and resumes on a fresh one from the same group (owner, 2026-11-19).** The move is automatic for ephemeral machines, needs no Admin, and is recorded on the run like any other move (3.8).
- **Not supported:** short-lived functions such as AWS Lambda or Azure Functions on the consumption plan. Their 10–15 minute limit and cold starts do not fit one session per run.

**3.7 Capacity.**
- Each machine has `MaxConcurrentRuns`: default 1 for a logged-in desktop session, and higher for headless servers and containers.
- A machine with no free slot does not claim "any machine" requests. A run sent to a named, busy machine waits.
- A waiting run uses one of the eight existing statuses (Pending) with a reason such as "Waiting for machine FIN-VM-01". No ninth status.
- **A run waiting for an approval or a timer releases its slot (F3)**: its sessions are already closed (3.8). When it resumes it takes the next free slot on its own machine ahead of new runs.
- **Claims survive a crash (F4):** each run request has a fixed orchestration instance id, so starting it again after a crash between claim and start is harmless, and a claim nobody started is released after a timeout.

**3.8 Waits, restarts and offline machines.**
- During an approval wait the run stays pinned to its machine, and its engine sessions are closed so nothing stays logged in.
- **Resume:** the runner reopens what the next steps need (logging in again through Broker leases), so steps must not assume a page or connection survived a wait.
- **Runner restart:** the orchestration is central and unaffected; the step that was in flight is handed to the same machine again when it is back, and the run session is rebuilt the same way. The workspace is rebuilt from the artifact store.
- **Offline machine:** its runs wait and show "Machine offline". An Admin (only; owner, 2026-11-19) can **move** a run that is waiting (Paused or Pending) to another machine **in the same group**. This needs a confirmation and is audited, and the run continues from its last completed step with a new session. A run that is mid-step is not moved. Ephemeral machines move automatically (3.6).

**3.9 Triggers name a machine.**
- A trigger gets a **Run on** setting: "Any machine in the project's group" (the default) or a named machine from that group. Different triggers of one workflow can name different machines.
- Trigger save refuses a machine outside the group. If a machine later leaves the group, its triggers show a warning and fall back to nothing: the fire is recorded as refused, never silently sent elsewhere.
- The scheduler stays central (Platform API, SQL lease) and writes the run request with that target.
- Later: machine-local trigger types fired by the runner itself with its machine identity, such as a folder watch or a local mailbox, so a machine can start work from something only it can see.

**3.10 The environment comes from the run.**
- A run carries its environment, and sub-workflows resolve their promoted version from the run's environment, not from the worker's configuration. This is a versioned orchestration change.
- **Stages are installations (ADR 0006).** Dev, UAT and Prod are separate installations at separate URLs, each with its own tenants. A machine belongs to one installation (3.5), so it serves that installation's stage and a Dev machine can never take a Prod run.
- In a staged installation there is one environment, so groups are simply per project. In an all-in-one installation with several environments, each group serves one environment and a project has one group per environment.

**3.12 Shared machines outside Prod (owner, 2026-11-19).**
- Machines in **Dev and UAT installations** may be **shared across tenants** of that installation: a platform operator registers them and adds them to groups that several tenants' projects use.
- **A Prod installation never has shared machines** (`Deployment:Stage` = Prod, ADR 0006): every machine is bound to one tenant, and enrolment refuses a machine without one. In an all-in-one installation, groups serving its Prod environment follow the same rule.
- **Isolation on shared machines:** each run gets a fresh workspace folder and a fresh browser profile, both deleted when the run ends; no engine caches persist between runs; credential leases stay per step. Ephemeral machines are preferred for sharing, because each container starts clean.
- A shared machine runs one tenant's run at a time by default (`MaxConcurrentRuns` 1), so two tenants never share the machine at the same moment unless an operator raises it.
- Tenant Admins see a shared machine by its display name and status only, not its host details (CC-F08 treats it as a platform host).
- Resolved (owner, 2026-11-19): "non prod" means the Dev and UAT installations, not environments inside a tenant (ADR 0006).

**3.11 Where a run ran is recorded.**
- Run history and each step record the machine name.
- Audit rows for runner actions name the machine. **A tenant's own machines** (registered by its Admin) are shown to its Admins by name; CC-F08 keeps the platform's own hosts (Platform API, orchestration host, Broker) and the host details of shared machines (3.12) hidden from tenant Admins (F6).
- Telemetry carries the machine name as a resource attribute, never in metric labels with run ids.

## 4. Console changes

1. **Configure › Machines**, with two tabs:
   - **Machines:** name, environment, kind, shared or own, status (online, busy, offline, disabled), runs in progress against capacity, runner version, engine health and last heartbeat. Actions are **Add machine** (shows the enrolment token and install command once), **Disable**, **Enable** and **Revoke**. Disable and Revoke ask for confirmation.
   - **Machine groups:** name, environment, machines, and the projects using it. Create, rename, add and remove machines, delete (only when no project uses it, with a confirmation).
   - Permissions are `machines.view` and `machines.manage`. Shared machines are managed by platform operators; tenant Admins can add them to their non-Prod groups but not change them.
2. **Project page, Machines tab:** the project's group for each environment, assigned or changed by an Admin (with `machines.manage`), with each group's machines and their live status.
3. **Trigger editor** (Release): "Run on: Any machine in <group> / a machine from <group>".
4. **Start run dialog:** the same choice, default Any machine.
5. **Run detail:**
   - "Machine" in the summary and in each step's details, including each move.
   - The waiting reasons "Waiting for machine X", "Waiting for a machine in <group>" and "Machine offline".
   - **Move to another machine** (same group) for Admins on a waiting run.
6. **Runs list:** a Machine column and filter.
7. **Dashboard:** machines online and busy, and runs waiting for a machine, per group.
8. **Help pages:** Machines and machine groups, plus updates to Projects, Triggers and Runs.

## 5. Consequences

- **Good:**
  - The mailbox, browser, database and report steps share one session, as a person doing the work would.
  - One simple routing rule: a run goes to its project's group for its environment, or to a named machine in it.
  - A run's whole story sits on one machine and in its record.
  - Revoking one machine does not affect the others.
  - No machine holds a database login, so a database change or a workflow-engine change is a central deploy only.
  - Machines need only outbound HTTPS, so VMs in customer networks and cloud containers work without opening the database.
- **Cost:**
  - A run's speed is limited to one machine, and a busy machine makes runs wait.
  - Every runner image is large, because it carries the browsers and the PDF worker; ephemeral machines start slowly (minutes) for the same reason.
  - Every step makes a round trip to the Platform API, which must scale out (it is stateless). The latency per step is small next to a step's own work.
  - The Runner's direct reads of platform tables (about 8 files plus the stores it pulls in: definitions, connections, artifacts, audit, queues) move behind Platform API routes or into the central host.
- **Transport:** machines talk only to the Platform API and the Credential Broker over outbound HTTPS. The orchestration host and SQL Server stay in the central trusted zone.

## 6. Open questions for the owner

1. **Machines outside the trusted network:** **decided (owner, 2026-11-19): machines never connect to SQL Server; they use Platform API endpoints only** (3.4).
2. **Ephemeral machines and long waits:** **decided (owner, 2026-11-19): end the container and resume on a fresh one** from the same group, automatically (3.6).
3. **Shared machines across tenants:** **decided (owner, 2026-11-19): shared outside Prod; Prod gets its own machines** (3.12); "non prod" means the Dev and UAT installations (ADR 0006).
4. **Navigation and assignment:** **decided (owner, 2026-11-19): configurable per project through machine groups** (3.1). Machines and groups live in Configure › Machines; each project's Machines tab assigns its group per environment (section 4).
5. **Moving a run:** **decided (owner, 2026-11-19): Admin only**, within the same group (3.8).
6. **Still open, for the design review:** can a project have more than one group per environment (proposed: no, one)? Who may assign groups to a project: tenant Admin only (proposed) or project Owners too?

## 7. Build order (proposed)

1. **Now, small, independent:** fix decision 3.10 (environment from the run) on its own branch (F8: confirmed on master, `RegistrySubWorkflowVersionResolver` reads `ServedEnvironment`, default `Dev`). Versioned orchestration change; full AgentRunner suite.
2. **After the AP milestone, with `build-deployment-target`: `build-execution-machines`.**
   - **Design review with the owner first (owner, 2026-11-19).** Before any code, the Architect presents the build design for the owner's review: the machine work protocol and its routes, the orchestration host configuration (in-process or separate), the per-machine token validation (F5), the parallel-branch browser rule (F2), capacity and claim rules (F3, F4), which Runner table reads move behind which routes, and the migration path from today's shared-hub Runner. Building starts only after the owner approves that design.
   - The design also covers the central LLM route (F9), the Broker ingress for machines (F11) and shared-machine isolation (3.12).
   - Then: registry, machine groups and project assignment, enrolment, per-machine identity, run requests and claims, central orchestration with machine work items, run session, triggers and run requests with Run on, and the Console changes.
3. **Then `build-network-boundaries`** (already last), with per-machine egress rules.

## 8. Review findings (coordinator, 2026-11-19)

- **F1** Machines with SQL access undermine per-machine identity: **resolved by 3.4** (no SQL on machines).
- **F2** Parallel branches in one shared browser context: rule in 3.3.
- **F3** Waiting runs and capacity slots: rule in 3.7.
- **F4** Crash between claim and start: rule in 3.7.
- **F5** Per-machine key validation in the Platform API: noted in 3.5.
- **F6** CC-F08 applies to platform hosts, not tenant machines: corrected in 3.11.
- **F7** Today's multi-runner browser-session gap: noted in 3.3.
- **F8** Sub-workflow environment bug: confirmed, scheduled in section 7 step 1.

Validation of the option B revision (coordinator, 2026-11-19, second pass):
- **F9** The LLM Gateway runs in process in the Runner today (`AgentRunner.Infrastructure` references `LlmGateway.Infrastructure`), holding provider keys and writing the cost ledger to SQL Server. "LLM calls stay on the LLM Gateway" did not say where it runs: decided in 3.4, model calls go through a central route.
- **F10** Section 5 listed only the Runner's table reads; its writes (status, steps, cost, audit) move too: added to 3.4.
- **F11** Machines outside the central network need an HTTPS route to the Credential Broker, which `docs/network-isolation-design.md` does not have today: added to 3.4 for the design review.
- **F13** Stages are installations, not tenant environments (owner, ADR 0006): 3.5 (runner bound to one installation URL), 3.10 and 3.12 updated.
- **F12** "There are no pools" (sections 1 and 3.1) and "bound to one tenant" (3.5) contradicted the owner's later answers on machine groups and shared machines: rewritten in 3.1, 3.5 and 3.12.

The AP chunks being built now (browser engine, email intake, connection wizard) follow one rule from today. Engine sessions are opened through a run-session object rather than held globally, and files go through the artifact store, so moving to section 3.3 is a wiring change, not a rewrite.

## 9. Amendment A1: what a machine can run (proposed 2026-11-30, awaiting owner)

**Question (owner, 2026-11-30):** "How will the agent runner deployed in OCP, VM or Server have access to all engines (Web Playwright, Desktop, Database, Mainframe, API, etc.)?"

**Finding.** Every engine is a library inside the one Runner process, not a separate service, so 3.2 holds for the *software*. But some engines need something only certain hosts can give:

| Engine | Runs as | Needs from the host | OCP pod | Linux VM or server | Windows VM or server | Status |
|---|---|---|---|---|---|---|
| API (HTTP) | HttpClient | Network route | Yes | Yes | Yes | Built |
| Database | `IRelationalProvider`, managed driver | Network route; no client install | Yes | Yes | Yes | SQL Server built; PostgreSQL and Oracle reserved |
| Web | Playwright and a headless Chromium the Runner launches | Chromium and its OS libraries installed at setup, never downloaded at run time | Yes (in the Runner image) | Yes (`install-browsers.sh`) | Yes | Built |
| Email | MailKit (IMAP, SMTP), Microsoft Graph over HTTPS | Network route | Yes | Yes | Yes | Built |
| PDF | Separate worker process per file | Worker shipped beside the Runner | Yes | Yes | Yes | Built |
| Spreadsheets | Base-library parser | Nothing | Yes | Yes | Yes | Built |
| Mainframe | Proposed: TN3270 protocol inside the Runner | Network route | Yes | Yes | Yes | Not built |
| Desktop (thick client) | Windows UI Automation on a real window | Windows and a logged-in interactive desktop session | **No** | **No** | Only with a user session | Not built |

Credentials (Broker over HTTPS, one lease per step), the absence of any SQL connection on machines (3.4) and reaching customer systems over the enterprise network are the same on every host.

**Proposed decisions.**
1. **Same Runner build everywhere; engines are reported, not assumed.** At enrolment and with each heartbeat a machine reports which engines it can run: `desktop` only on Windows with an interactive session, `browser` only when Chromium is present and starts. This replaces "assumed present" in 3.2; health reporting stays as written.
2. **A workflow version declares the engines it needs**, derived from its steps and pinned agents' tools at publish. Nobody types it.
3. **Placement:** a run goes only to a machine in its project's group that reports every engine the run needs. The whole run still goes to that one machine, so 3.3 (one run, one machine, one session) is unchanged. This is not "pools": groups stay access and capacity only, and no person assigns capability labels.
4. **Warnings, not surprises:** Studio and promotion warn when no machine in the target group can run the version (for example a desktop step and only OCP machines). Start run and trigger save say so plainly.
5. **Mainframe** is built on the TN3270 protocol inside the Runner rather than a vendor terminal emulator, so it runs in containers too.
6. **Desktop on Windows:** headless engines can run in a Windows service; the desktop engine runs inside an interactive user session (the Runner started at sign-in with auto-logon, or a small in-session helper the Runner service drives). A run with a desktop step runs entirely on such a machine.
7. **Mixed groups are the normal shape:** OCP pods for headless volume, plus Windows VMs in the same group for desktop work.

**Packaging notes.**
- **OCP:** the Runner image (`src/AgentRunner/AgentPlatform.AgentRunner.Worker/Dockerfile`) already carries .NET, Chromium with its dependencies, the PDF worker and a non-root user. For OCP's restricted policy it also needs group-0 write access to `/app` and `/var/browser-work` (`chgrp -R 0`, `chmod -R g=u`), because OCP runs the container under an arbitrary user id in group 0; and a memory-backed `emptyDir` mounted at `/dev/shm` for Chromium.
- **Linux VM or server:** the same published files as a systemd service, or the same image under Podman; `install-browsers.sh` at setup.
- **Windows VM or server:** a Windows service for headless work, plus the in-session arrangement above for desktop.

**Open for the owner.** (a) Accept placement by machine-reported engines (decisions 1 to 4)? (b) Desktop engine priority, given no desktop target is in the AP milestone? (c) TN3270 as the mainframe approach when that engine is scheduled?
