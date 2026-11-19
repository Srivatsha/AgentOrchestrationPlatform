# ADR 0005: Runs execute on machines, one run in one session

<!-- File: 0005-execution-machines.md. Architecture decision record for running workflows on remote VMs, OpenShift (OCP) and cloud
     containers: machines as the only execution unit (no pools), every Agent Runner carrying every engine, a run pinned to the machine
     that picks it up and executed there in one session, per-machine identity, triggers that name a machine, and the Console changes.
     ADR 0004 is reserved for deterministic agents (parked owner idea, 2026-11-19). -->

- **Status:** Proposed. Owner decisions recorded 2026-11-19; open questions in section 6. Not scheduled: build after the AP milestone, next to `build-deployment-target`.
- **Source of truth (owner, 2026-11-19):** "Execution was built to run remote VMs, OCP, cloud serverless machines." "What is pools here. It should just be machines." "Agent runner should have access to all engines." "Workflow run request is picked by the runner. Workflow can have multiple agents, pick mail from mailbox, use browser to read the data based on mail, query db for reading and updating, create an excel or csv report. All should be taken care by the runner in that one logged in session."
- **Related:** spec section 6 (Agent Runtime, `ISessionProvider`), section 7 (Agent Runner), ADR 0001 (engines, artifact store), ADR 0003 (secrets), `docs/network-isolation-design.md`, chunks `build-deployment-target` and `build-network-boundaries`.

## 1. Decision in one paragraph

A **machine** is the only execution unit: a VM, a desktop or server, an OpenShift pod or a cloud container where one Agent Runner is installed. There are no pools. Every runner carries **every engine** (HTTP API, relational, documents and PDF, browser, mail, file output), so any machine can run any workflow. A run request names a machine or says "any machine". A runner **picks it up and runs the whole run there**: every agent, tool call and step, the sub-workflows and the resumes after approvals, in one run session on that machine. The run session holds the mailbox connection, the browser context, the database connections and a run workspace folder, and all of the run's agents share it until the run ends. Each machine has its own enrolled identity and can be revoked on its own.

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
- Files a step produces (reports, downloads) are copied to the artifact store at step end, so the run's record does not depend on the machine's disk.
- Alternative: dispatch each step to whichever machine is free (the previous recommendation). Rejected by the owner: the mailbox, browser and report steps share state that must stay together.

**3.4 How a run reaches its machine.**
- Each machine's runner serves **its own task hub**, named after the machine's key, in the same database schema.
- A request for a named machine starts the orchestration directly in that machine's hub.
- A request for "any machine" is written to a run-request table, and the first runner with free capacity claims it with a conditional update (the queues claim pattern), then starts the orchestration in its own hub.
- Run history records `MachineId` and the task hub. Cancel, approval resolution and every other event go to that hub.
- DTF replay then always runs on the pinned machine, and a sub-workflow runs in the same hub.
- **To verify in the first spike:** that DurableTask.SqlServer serves several task hubs side by side in one schema with acceptable polling cost per hub. If it cannot, the fallback is one schema per machine.

**3.5 Machine identity and enrolment.**
- An Admin creates a machine in the Console and gets a **one-time enrolment token**, valid for a short time and for one use.
- The runner generates its key pair on the machine and registers only the public key using that token. The private key never leaves the machine and is never shown.
- Each machine is its own service account with the runner's `svc.*` set, bound to one tenant. The Credential Broker and the Platform API accept a token only from an enrolled, enabled machine, and only for runs pinned to that machine.
- **Revoke** disables the account at once. Enrol, revoke, disable and every refused machine token are written to the audit trail through `IAuditWriter`.
- Today's shared `agent-runner` key remains only for a single-machine development setup.

**3.6 Machine kinds.**
- **Standing:** a VM, desktop or server that stays up. The runner runs as a service, or in a logged-in OS user session when a visible browser or the desktop is needed. Runs pause and resume on it for as long as it lives.
- **Ephemeral:** an OpenShift pod or a cloud container started for runs and stopped afterwards (Azure Container Apps jobs, AWS Fargate, Cloud Run jobs). It enrols with a launch token from the platform and is removed when it stops. Open question 6.2 covers a run that waits longer than the container lives.
- **Not supported:** short-lived functions such as AWS Lambda or Azure Functions on the consumption plan. Their 10–15 minute limit and cold starts do not fit one session per run.

**3.7 Capacity.**
- Each machine has `MaxConcurrentRuns`: default 1 for a logged-in desktop session, and higher for headless servers and containers.
- A machine with no free slot does not claim "any machine" requests. A run sent to a named, busy machine waits.
- A waiting run uses one of the eight existing statuses (Pending) with a reason such as "Waiting for machine FIN-VM-01". No ninth status.

**3.8 Waits, restarts and offline machines.**
- During an approval wait the run stays pinned to its machine, and its engine sessions are closed so nothing stays logged in.
- **Resume:** the runner reopens what the next steps need (logging in again through Broker leases), so steps must not assume a page or connection survived a wait.
- **Runner restart:** DTF replays from the last completed step on the same machine, and the run session is rebuilt the same way. The workspace is rebuilt from the artifact store.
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
- Audit rows for runner actions name the machine, and its own name stays visible only to platform operators, never to tenant Admins (CC-F08).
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
- **Cost:**
  - A run's speed is limited to one machine, and a busy machine makes runs wait.
  - Every runner image is large, because it carries the browsers and the PDF worker.
  - Many task hubs add polling load on SQL Server, to measure in the spike.
- **Transport:** runners still connect directly to SQL Server, so a machine must be on a network that can reach it, with its own least-privilege SQL login. Machines outside that network need the relay in open question 6.1.

## 6. Open questions for the owner

1. **Machines outside the trusted network** (a VM in a customer network, a public cloud container): allow direct SQL with a per-machine login and TLS, or add an outbound-only HTTPS relay so the runner never touches SQL Server? The relay is a larger build, and the recommendation is direct SQL first with the relay later.
2. **Ephemeral machines and long waits:** keep the container alive while its run waits (simple, costs money), or end it and resume the run on a fresh container (needs move-on-resume, 3.8)?
3. **Shared machines across tenants:** are machines always owned by one tenant, as proposed, or can the platform offer shared machines?
4. **Navigation:** where does Machines live? Execution (beside Runs and Approvals) or Configure (beside Users and Models)? The recommendation is Execution.
5. **Moving a run:** Admin only, as proposed, or also project Owners?

## 7. Build order (proposed)

1. **Now, small, independent:** fix decision 3.10 (environment from the run) on its own branch.
2. **After the AP milestone, with `build-deployment-target`:** a spike for 3.4 (several task hubs in one schema), then `build-execution-machines`: registry, enrolment, per-machine identity, run requests and claims, run session, triggers and run requests with Run on, and the Console changes.
3. **Then `build-network-boundaries`** (already last), with per-machine egress rules.

The AP chunks being built now (browser engine, email intake, connection wizard) follow one rule from today. Engine sessions are opened through a run-session object rather than held globally, and files go through the artifact store, so moving to section 3.3 is a wiring change, not a rewrite.
