# ADR 0005: Runs execute on machines, one run in one session

<!-- File: 0005-execution-machines.md. Architecture decision record for running workflows on remote VMs, OpenShift (OCP) and cloud
     containers: machines as the only execution unit (no pools), every Agent Runner carrying every engine, a run pinned to the machine
     that picks it up and executed there in one session, per-machine identity, triggers that name a machine, and the Console changes.
     ADR 0004 is reserved for deterministic agents (parked owner idea, 2026-11-19). -->

- **Status:** Accepted in direction (owner, 2026-11-19): **option B, central orchestration** (section 3.4). Open questions in section 6. Not scheduled: build after the AP milestone, next to `build-deployment-target`. **The owner reviews the build design before any code is written** (section 7).
- **Diagram:** option B, central orchestration (artifact "Central Orchestration, Option B", 2026-11-19).
- **Source of truth (owner, 2026-11-19):** "Execution was built to run remote VMs, OCP, cloud serverless machines." "What is pools here. It should just be machines." "Agent runner should have access to all engines." "Workflow run request is picked by the runner. Workflow can have multiple agents, pick mail from mailbox, use browser to read the data based on mail, query db for reading and updating, create an excel or csv report. All should be taken care by the runner in that one logged in session."
- **Related:** spec section 6 (Agent Runtime, `ISessionProvider`), section 7 (Agent Runner), ADR 0001 (engines, artifact store), ADR 0003 (secrets), `docs/network-isolation-design.md`, chunks `build-deployment-target` and `build-network-boundaries`.

## 1. Decision in one paragraph

A **machine** is the only execution unit: a VM, a desktop or server, an OpenShift pod or a cloud container where one Agent Runner is installed. There are no pools. Every runner carries **every engine** (HTTP API, relational, documents and PDF, browser, mail, file output), so any machine can run any workflow. A run request names a machine or says "any machine". A runner **picks it up and the whole run is assigned to it**: every agent, tool call and step, the sub-workflows and the resumes after approvals execute on that machine, in one run session. The run session holds the mailbox connection, the browser context, the database connections and a run workspace folder, and all of the run's agents share it until the run ends. **Workflow logic and every platform database connection stay central** (option B): the orchestration runs in a central host, sends each step only to the run's machine, and machines reach the platform only through Platform API endpoints over outbound HTTPS. **No machine holds a SQL connection string.** Each machine has its own enrolled identity and can be revoked on its own.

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

**3.1 Machines, not pools.**
- A machine is registered by name in a tenant, with its environment, maximum concurrent runs and status.
- A trigger or run request names one machine or "any machine". There is no named group of machines.
- Alternative: pools (named groups with capability labels). Rejected by the owner, and unnecessary because every machine has every engine (3.2).

**3.2 Every runner carries every engine.**
- One installable runner per platform build, containing every engine that has a runtime: HttpApi, Relational, Documents (PDF worker), Browser (Playwright and its browsers), Mail (when built) and File output (CSV and Excel).
- A machine reports the health of each engine with its heartbeat, for example "browser installed, version N". A machine with an unhealthy engine stays online, and runs that reach that engine fail with a clear error. It is never silently routed elsewhere.
- Alternative: capability labels and routing by capability. Rejected: it reintroduces pools, and splitting engines across machines would break the single session (3.3).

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
- **Assignment:** a request for a named machine is assigned to it; a request for "any machine" is written to a run-request table and the first machine with a free slot claims it (conditional update, the queues claim pattern). Run history records `MachineId`.
- **Step execution:** every activity that touches the outside world (engines, tool calls, agent tool loops, browser, mail, files) becomes a work item for the run's machine only. The runner long-polls a Platform API machine route (for example `/internal/v1/machines/me/work`), executes the step inside the run session it already holds, and posts the result. The orchestration waits on that result. This is a versioned orchestration change.
- **The session is not reopened per step.** The run session lives on the machine from the run's start to its end; central sequencing only says "next step". Logins happen once per session, and again only after a wait (3.8).
- **Everything else machines need goes through the Platform API**, authorised per machine and tenant: definitions and connection details, artifact upload and download, audit records, heartbeats and engine health.
- **Credential Broker:** unchanged, a direct HTTPS call authenticated by the machine's own signed assertion (owner: fine). LLM calls stay on the LLM Gateway.
- **Customer systems** (their databases, mail servers, portals, APIs) are reached from the machine by its engines; that is the point of running there.
- **Why not hand the orchestration itself to the machine (option A, rejected):** it would put orchestration code and DTF versions on every machine, so every workflow-engine change would need every runner redeployed, a run moved to another machine would have to replay on the same runner version, and DTF would need a custom storage backend over HTTPS. Option B needs one central deploy for those changes; machines change only when an engine changes.
- This replaces the per-machine task hubs of the earlier draft and removes the multi-hub spike.

**3.5 Machine identity and enrolment.**
- An Admin creates a machine in the Console and gets a **one-time enrolment token**, valid for a short time and for one use.
- The runner generates its key pair on the machine and registers only the public key using that token. The private key never leaves the machine and is never shown.
- Each machine is its own service account with the runner's `svc.*` set, bound to one tenant. The Credential Broker and the Platform API accept a token only from an enrolled, enabled machine, and only for work of runs assigned to that machine.
- **Token validation changes (F5):** the Platform API trusts one service public key today and rotating it needs a coordinated restart. Per-machine keys need lookup by key id on every request, and revoke must take effect without a restart. This is a real authentication change, built and reviewed as one.
- **Revoke** disables the account at once; with no SQL login on machines (3.4), revoking the token contains the machine completely. Enrol, revoke, disable and every refused machine token are written to the audit trail through `IAuditWriter`.
- Today's shared `agent-runner` key remains only for a single-machine development setup.

**3.6 Machine kinds.**
- **Standing:** a VM, desktop or server that stays up. The runner runs as a service, or in a logged-in OS user session when a visible browser or the desktop is needed. Runs pause and resume on it for as long as it lives.
- **Ephemeral:** an OpenShift pod or a cloud container started for runs and stopped afterwards (Azure Container Apps jobs, AWS Fargate, Cloud Run jobs). It enrols with a launch token from the platform and is removed when it stops. Open question 6.2 covers a run that waits longer than the container lives.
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
- **Offline machine:** its runs wait and show "Machine offline". An Admin can **move** a run that is waiting (Paused or Pending) to another machine. This needs a confirmation and is audited, and the run continues from its last completed step with a new session. A run that is mid-step is not moved.

**3.9 Triggers name a machine.**
- A trigger gets a **Run on** setting: a named machine or "Any machine".
- The scheduler stays central (Platform API, SQL lease) and writes the run request with that target.
- Later: machine-local trigger types fired by the runner itself with its machine identity, such as a folder watch or a local mailbox, so a machine can start work from something only it can see.

**3.10 The environment comes from the run.**
- A run carries its environment (Dev, Staging or Prod), and sub-workflows resolve their promoted version from the run's environment, not from the worker's configuration. This is a versioned orchestration change.
- Each machine serves one environment, and a Prod run is never claimed by a Dev machine.

**3.11 Where a run ran is recorded.**
- Run history and each step record the machine name.
- Audit rows for runner actions name the machine. **Machines are the tenant's own** (an Admin registers them), so tenant Admins see their names; CC-F08 keeps only the platform's own hosts (Platform API, orchestration host, Broker) hidden from tenant Admins (F6).
- Telemetry carries the machine name as a resource attribute, never in metric labels with run ids.

## 4. Console changes

1. **Machines page:** placement to confirm (open question 6.4).
   - The list shows name, environment, kind, status (online, busy, offline, disabled), runs in progress against capacity, runner version, engine health and last heartbeat.
   - Actions are **Add machine** (shows the enrolment token and install command once), **Disable**, **Enable** and **Revoke**. Disable and Revoke ask for confirmation.
   - Permissions are `machines.view` and `machines.manage`.
2. **Trigger editor** (Release): "Run on: Any machine / a machine".
3. **Start run dialog:** "Run on: Any machine / a machine", default Any.
4. **Run detail:**
   - "Machine" in the summary and in each step's details.
   - The waiting reasons "Waiting for machine X" and "Machine offline".
   - **Move to another machine** for Admins on a waiting run.
5. **Runs list:** a Machine column and filter.
6. **Dashboard:** machines online and busy, and runs waiting for a machine.
7. **Help pages:** Machines, plus updates to Triggers and Runs.

## 5. Consequences

- **Good:**
  - The mailbox, browser, database and report steps share one session, as a person doing the work would.
  - There are no routing rules to learn.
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
2. **Ephemeral machines and long waits:** keep the container alive while its run waits, or end it and resume on a fresh container? *Recommendation (awaiting the owner):* end it and resume on a fresh container. Waits close sessions anyway (3.8), and keeping containers alive through approvals that take days costs money. This needs move-on-resume to be automatic for ephemeral machines.
3. **Shared machines across tenants:** *Recommendation (awaiting the owner):* one tenant only, as proposed. Shared machines would bring back cross-tenant residue (disk, browser cache) that the isolation work exists to prevent.
4. **Navigation:** *Recommendation (awaiting the owner):* Configure, beside Users and Models. Machines are set up once like other tenant resources; Runs shows each run's machine and the dashboard shows live machine status.
5. **Moving a run:** *Recommendation (awaiting the owner):* Admin only, as proposed. A move reruns from the last completed step on another machine, so its effects stay with one role.

## 7. Build order (proposed)

1. **Now, small, independent:** fix decision 3.10 (environment from the run) on its own branch (F8: confirmed on master, `RegistrySubWorkflowVersionResolver` reads `ServedEnvironment`, default `Dev`). Versioned orchestration change; full AgentRunner suite.
2. **After the AP milestone, with `build-deployment-target`: `build-execution-machines`.**
   - **Design review with the owner first (owner, 2026-11-19).** Before any code, the Architect presents the build design for the owner's review: the machine work protocol and its routes, the orchestration host configuration (in-process or separate), the per-machine token validation (F5), the parallel-branch browser rule (F2), capacity and claim rules (F3, F4), which Runner table reads move behind which routes, and the migration path from today's shared-hub Runner. Building starts only after the owner approves that design.
   - Then: registry, enrolment, per-machine identity, run requests and claims, central orchestration with machine work items, run session, triggers and run requests with Run on, and the Console changes.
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

The AP chunks being built now (browser engine, email intake, connection wizard) follow one rule from today. Engine sessions are opened through a run-session object rather than held globally, and files go through the artifact store, so moving to section 3.3 is a wiring change, not a rewrite.
