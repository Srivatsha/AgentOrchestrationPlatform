#!/usr/bin/env node
// Regenerates the data behind the technical reference page (.claude/skills/build-agent-dashboard/tech-spec.html).
// Everything comes from the repo at the time it runs, so the page never drifts from the code: the three hosts and
// the components each one composes (from the .csproj references), every component with its layers and test project,
// the migrations, the architecture decisions, the threat models with their residual risks, the security rules from
// CLAUDE.md, and the full text of the design and operations documents.
//
// Usage:
//   node .claude/tools/regenerate-tech-dashboard.js
// Writes .claude/skills/build-agent-dashboard/tech-data.json. Serve with: node .claude/tools/serve-dashboard.js
'use strict';

const fs = require('fs');
const path = require('path');
const { execSync } = require('child_process');

const ROOT = path.resolve(__dirname, '..', '..');
const OUT = path.join(ROOT, '.claude', 'skills', 'build-agent-dashboard', 'tech-data.json');
const MIGRATIONS = path.join(ROOT, 'src', 'DataModel', 'AgentPlatform.DataModel.Migrations', 'Scripts', 'Schema');

/** The three executables, one per trust zone, with what the docs say about each. */
const HOSTS = [
  { key: 'PlatformApi', title: 'Platform API', zone: 'Control plane', csproj: 'src/PlatformApi/AgentPlatform.PlatformApi/AgentPlatform.PlatformApi.csproj', address: 'HTTP :5000 (dev)', role: 'The one API the Console calls. Gateway, Workflow Registry and Approvals routes under /api/v1; service routes under /internal/v1 (service principals only). Runs the trigger scheduler and SLA escalations under SQL leases.' },
  { key: 'AgentRunner', title: 'Agent Runner Worker', zone: 'Execution plane', csproj: 'src/AgentRunner/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj', address: 'no inbound port', role: 'The Durable Task Framework worker that executes runs: the orchestration, agent turns, tools and the connector engines. Signs its own RS256 service tokens; calls out to the Platform API, the Credential Broker, LLM providers and target systems.' },
  { key: 'CredentialBroker', title: 'Credential Broker', zone: 'Credential zone', csproj: 'src/CredentialBroker/AgentPlatform.CredentialBroker.Api/AgentPlatform.CredentialBroker.Api.csproj', address: 'HTTPS :8443 (dev)', role: 'Issues short-lived, run-scoped credential leases from the vault. Authenticates every caller with a signed Runner assertion and a svc.credentials.* permission. The only reader of credentials/* vault entries.' },
];

/** Document groups shown in the library, in order. Paths are relative to the repo root. */
const DOC_GROUPS = [
  { group: 'Status', files: ['docs/platform-status.md'] },
  { group: 'Security', files: ['docs/secrets.md', 'docs/audit.md', 'docs/network-isolation-design.md', 'docs/architecture/threat-model-connector-credentials.md', 'docs/architecture/threat-model-vault-secrets.md'], dirs: ['docs/architecture/threat-models'] },
  { group: 'Decisions', dirs: ['docs/architecture/decisions'] },
  { group: 'Architecture', files: ['docs/architecture/relational-engine-scope.md', 'docs/architecture/relational-engine-shared-edits.md', 'docs/extending-node-types-and-connectors.md'], dirs: ['docs/connectors'] },
  { group: 'Operations', files: ['docs/local-development.md'] },
  { group: 'Target design', files: ['planning/component-technical-specification.md', 'planning/data-model-specification.md'] },
];

/**
 * Reads a UTF-8 text file, dropping a byte-order mark.
 * @param {string} p Absolute path.
 * @returns {string} The text.
 */
function read(p) { return fs.readFileSync(p, 'utf8').replace(/^﻿/, ''); }

/**
 * Runs a git command in the repo and returns its trimmed output, or '' on failure.
 * @param {string} args The git arguments.
 * @returns {string} The output.
 */
function git(args) { try { return execSync(`git ${args}`, { cwd: ROOT, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim(); } catch { return ''; } }

/**
 * Lists the component folder names a project depends on, directly and transitively.
 * Steps:
 * 1. Read each project's ProjectReference includes and resolve them against the project's folder.
 * 2. Walk the graph once per project (visited set), collecting the src/<Component> folder of every project reached.
 * @param {string} csproj Absolute path of the starting project.
 * @returns {string[]} Sorted component names.
 */
function componentsOf(csproj) {
  const seen = new Set();
  const comps = new Set();
  const stack = [csproj];
  while (stack.length) {
    const p = stack.pop();
    if (seen.has(p) || !fs.existsSync(p)) continue;
    seen.add(p);
    const rel = path.relative(path.join(ROOT, 'src'), p).split(path.sep);
    if (rel.length > 1 && rel[0] !== '..') comps.add(rel[0]);
    for (const m of read(p).matchAll(/<ProjectReference\s+Include="([^"]+)"/g)) stack.push(path.resolve(path.dirname(p), m[1].replace(/\\/g, path.sep)));
  }
  return [...comps].sort();
}

/**
 * Counts files with one extension under a folder, skipping bin and obj.
 * @param {string} dir Absolute folder.
 * @param {string} ext Extension such as '.cs'.
 * @returns {number} The count.
 */
function countFiles(dir, ext) {
  let n = 0;
  if (!fs.existsSync(dir)) return 0;
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    if (e.isDirectory()) { if (e.name !== 'bin' && e.name !== 'obj' && e.name !== 'node_modules') n += countFiles(path.join(dir, e.name), ext); }
    else if (e.name.endsWith(ext)) n += 1;
  }
  return n;
}

/** A one or two sentence description of what each src/<Component> folder is for, shown on the Components tab. */
const COMPONENT_PURPOSE = {
  AgentCatalog: 'Reusable, versioned agents, tools, prompts and connector definitions, with maker-checker publish. Workflows pin agents by version (spec §21).',
  AgentContracts: 'Typed agent contracts (ADR 0002): input and output JSON Schemas, the one result envelope every agent returns, and the BCL-only schema validator.',
  AgentHarness: 'The per-step reasoning loop of an agent: assemble the prompt, call the model, parse the reply, call tools, and manage the context window.',
  AgentRunner: 'The execution engine: runs a workflow graph as a Durable Task Framework orchestration on SQL Server, calling the Harness, Toolkit and Runtime, and pausing for approvals.',
  AgentRuntime: 'Opens sessions on target systems with credentials leased from the Credential Broker (through ICredentialBrokerClient, never a vault SDK) and closes them at step end.',
  AgentToolkit: 'The connector abstraction behind agent tools: the HTTP API engine, auth placement of leased secrets, and the per-destination credential check.',
  ApprovalsHitl: 'Human approval tasks: create, assign, reassign, decide and escalate on SLA, then resume the waiting run.',
  Artifacts: 'Encrypted artifact store for run files (screenshots, documents, extracts), Local or S3, with per-artifact data keys bound to tenant, project and run.',
  AssetsService: 'Typed, named configuration values per project or tenant. Credential assets are pointers into the vault, never a second secrets store.',
  Audit: 'The append-only, hash-chained audit trail (IAuditWriter): who did what, from where, granted or denied, for every security-sensitive action.',
  BrowserEngine: 'Browser automation on Playwright for .NET (ADR 0001): isolated sessions per run, browser operations such as click, type and extract table, logins from the Broker.',
  Coordination: 'Named, exclusive, cross-process SQL leases, so exactly one instance runs each singleton background job (trigger scheduler, SLA sweep).',
  CredentialBroker: 'The policy layer in front of the vault: issues short-lived, run-scoped credential leases, revokes them, and checks whether a login exists without reading it.',
  CredentialHosts: 'Binds a credential to the destination of the connection a second person approved, and manages logins by name (vault pointers, never values).',
  DataModel: 'The DbUp migration scripts for every schema, applied in number order, plus the migration tool.',
  EmailIntake: 'Reads a mailbox and turns each message and its attachments into a queue item or a run (AP invoices arrive by e-mail).',
  IdentityAccess: 'Personas and permissions: the database is the only authorization authority. Answers "can this user do this, in this tenant".',
  LlmGateway: 'The single choke point for model calls: provider routing, per-project keys, rate limits, redaction, prompt caching, cost and usage accounting, telemetry.',
  MultiTenancy: 'Shared tenant resolution and data isolation used by every service.',
  Observability: 'OpenTelemetry traces and metrics behind one seam (ILlmSpanEmitter and friends), with GenAI conventions and no secrets in attributes.',
  PlatformApi: 'The one API host (port 5000): composes the Gateway, Workflow Registry and Approvals, plus the trigger scheduler and SLA escalations under SQL leases.',
  ProjectsService: 'Projects (the grouping context for workflows, queues and assets), membership, and IProjectAccessPolicy, the one membership check.',
  QueueConsumer: 'Makes queue items run: a Queue trigger claims items, starts one run per item and completes or fails the item from the run outcome.',
  QueuesService: 'Transactional work-item queues: add, claim, complete, fail and re-queue, with reasons and history.',
  RelationalEngine: 'Read-only database access (SQL Server, PostgreSQL, Oracle): parameterised approved queries, schema discovery, limits and audit.',
  Secrets: 'IPlatformSecretProvider: every platform secret from the one configured vault (HashiCorp, Azure Key Vault, Conjur; Development only in dev).',
  ServiceAuth: 'Service principals: RS256/ES256 service tokens that the Runner signs and the Platform API and Broker verify, with svc.* permission sets.',
  Skeleton: 'The Tier 0 walking skeleton: the first thin slice through every seam. Kept as a reference, not used in production.',
  WebApiGateway: 'The authenticated HTTP surface for the Console: authentication, permission and tenant checks, then delegation to each component.',
  WorkflowRegistry: 'Versioned workflow graphs, promotion between environments with review, triggers and schedules.',
};

/**
 * Describes every src/<Component> folder: its purpose, projects (layers), source size, test project and the hosts that run it.
 * @param {Array<object>} hosts Hosts with their component lists.
 * @returns {Array<object>} One entry per component.
 */
function components(hosts) {
  const src = path.join(ROOT, 'src');
  return fs.readdirSync(src, { withFileTypes: true }).filter((d) => d.isDirectory()).map((d) => {
    const dir = path.join(src, d.name);
    const projects = fs.readdirSync(dir, { withFileTypes: true }).filter((p) => p.isDirectory()).map((p) => ({ name: p.name, layer: p.name.replace(/^AgentPlatform\./, '').split('.').slice(1).join('.') || 'Host', files: countFiles(path.join(dir, p.name), '.cs') }));
    const testDir = path.join(ROOT, 'tests', `AgentPlatform.${d.name}.Tests`);
    return {
      name: d.name,
      purpose: COMPONENT_PURPOSE[d.name] || '',
      projects,
      sourceFiles: projects.reduce((a, p) => a + p.files, 0),
      tests: fs.existsSync(testDir) ? { path: `tests/AgentPlatform.${d.name}.Tests`, files: countFiles(testDir, '.cs') } : null,
      hosts: hosts.filter((h) => h.components.includes(d.name)).map((h) => h.title),
    };
  });
}

/**
 * Lists the DbUp migrations in number order.
 * @returns {Array<{number:string, area:string, name:string, file:string}>} One entry per script.
 */
function migrations() {
  return fs.readdirSync(MIGRATIONS).filter((f) => /^\d{4}_.*\.sql$/i.test(f)).sort().map((f) => {
    const parts = f.replace(/\.sql$/i, '').split('_');
    return { number: parts[0], area: parts[1] || '', name: parts.slice(2).join(' ').replace(/([a-z])([A-Z])/g, '$1 $2'), file: f };
  });
}

/**
 * Returns the text of a markdown section whose heading matches, up to the next heading of the same or higher level.
 * @param {string} md The document.
 * @param {RegExp} heading Pattern tested against the heading text.
 * @returns {string} The section body ('' when absent).
 */
function section(md, heading) {
  const lines = md.split(/\r?\n/);
  const start = lines.findIndex((l) => /^#{1,6}\s/.test(l) && heading.test(l.replace(/^#+\s*/, '')));
  if (start < 0) return '';
  const level = lines[start].match(/^#+/)[0].length;
  let end = lines.length;
  for (let i = start + 1; i < lines.length; i++) { const m = lines[i].match(/^(#+)\s/); if (m && m[1].length <= level) { end = i; break; } }
  return lines.slice(start + 1, end).join('\n').trim();
}

/**
 * Reads the document library, grouped, with each document's title taken from its first heading.
 * @returns {Array<object>} Documents with id, group, title, path and markdown.
 */
function documents() {
  const out = [];
  for (const g of DOC_GROUPS) {
    const files = [...(g.files || [])];
    for (const d of g.dirs || []) { const abs = path.join(ROOT, d); if (fs.existsSync(abs)) for (const f of fs.readdirSync(abs).sort()) if (f.endsWith('.md')) files.push(`${d}/${f}`); }
    for (const rel of files) {
      const abs = path.join(ROOT, rel);
      if (!fs.existsSync(abs)) continue;
      const md = read(abs);
      const h = md.match(/^#\s+(.+)$/m);
      out.push({ id: rel.replace(/[^a-z0-9]+/gi, '-').toLowerCase(), group: g.group, title: h ? h[1].trim() : path.basename(rel), path: rel, md });
    }
  }
  return out;
}

/**
 * Pulls the residual-risk section out of every threat model.
 * @param {Array<object>} docs The library.
 * @returns {Array<{title:string, path:string, docId:string, md:string}>} One entry per threat model that has one.
 */
function residualRisks(docs) {
  return docs.filter((d) => /threat/i.test(d.path)).map((d) => ({ title: d.title, path: d.path, docId: d.id, md: section(d.md, /residual|accepted risk|open risk/i) })).filter((r) => r.md);
}

/** Why each schema exists, in one or two plain sentences (hand-written; the tables under each come from the migrations). */
const SCHEMA_PURPOSE = {
  ref: 'Reference code tables: run statuses, approval statuses, environments, queue item statuses and other fixed lists. Categorical columns elsewhere are foreign keys to these, never free text.',
  tenancy: 'Who exists and what they may do: tenants, users, personas (roles) and their permissions, service accounts and their svc.* permission sets. Database personas are the only authorization authority.',
  registry: 'What can run: workflow definitions, their immutable versions, promotion between environments, triggers (schedule, queue) and the credential scopes a workflow may request.',
  execution: 'What ran: run history and status as the Runner records it, idempotency keys that stop duplicate starts, and cancellation requests.',
  hitl: 'Human in the loop: approval tasks that pause a run until a person decides, with assignee, SLA and escalation history.',
  security: 'Credential bookkeeping, never secret values: run-scoped credential leases issued by the Broker, and the credential scopes each tenant has added.',
  knowledge: 'Reserved for knowledge sources agents can search (tier 12, waiting for an owner decision). Only the original placeholder tables exist.',
  connectors: 'How agents reach outside systems: connector definitions and their versions and operations (as data), connections with revisions, approvals and test results, and links that let a project use a connection with its own login.',
  observability: 'Cost accounting: the ledger of LLM and tool costs per run, used for budgets and reporting.',
  llm: 'Models and keys: the tenant model catalog, each project\'s LLM provider key (encrypted, never shown back) and usage attributed to project and user.',
  projects: 'The grouping that workflows, queues, assets and connections belong to, and its members. Project access is membership or tenant Admin.',
  queues: 'Work queues and their items: one item per unit of work, claimed atomically, retried, and completed or failed from the run that processed it.',
  assets: 'Named, typed configuration values per project or shared (text, number, secret text, Credential). A Credential asset only points to a vault entry; the value never lives here.',
  studio: 'Workflow Studio working state: assistant chat history, canvas layouts and comments on workflows.',
  agents: 'Reusable agents and tools: definitions, immutable published versions (instructions, model, typed contracts, limits) and which tools an agent version may call.',
  artifacts: 'Files produced by runs (screenshots, traces, extracted documents): where each is stored, its wrapped encryption key, retention and who may download it.',
  audit: 'The audit trail: append-only, hash-chained records of every security-sensitive action, granted and denied, with caller identity, address and reason.',
  intake: 'Email intake: mailboxes watched for a project, the cursor of what was read, and each message turned into a queue item or run.',
};

/** One plain sentence per table (hand-written). A table with no entry falls back to the comment above its CREATE TABLE. */
const TABLE_PURPOSE = {
  'agents.Agents': 'An agent: its name, owner, project or tenant scope. The behaviour lives in its versions.',
  'agents.AgentTemplateTools': 'Tools suggested for an agent created from a starter template.',
  'agents.AgentVersions': 'One version of an agent: instructions, model, limits and typed input and output. Published versions never change; workflows pin one.',
  'agents.AgentVersionTools': 'Which tool versions an agent version is allowed to call.',
  'agents.TenantAgentSettings': 'Tenant ceilings for agents: tool calls per response and per step, and how many old tool results stay in context.',
  'agents.Tools': 'A tool an agent or a Run tool step can use, such as a connector operation.',
  'agents.ToolVersions': 'One version of a tool: the connector operation, its input schema, whether it changes data, and the credential it needs.',
  'artifacts.ArtifactAccessLog': 'Every attempt to download a run artifact, allowed or refused.',
  'artifacts.Artifacts': 'A file a run produced (screenshot, trace, extracted document): where it is stored, its size, its wrapped key and its state.',
  'artifacts.TenantArtifactSettings': 'How long a tenant keeps run artifacts.',
  'assets.Assets': 'A named value a workflow reads by name: text, number, yes/no, JSON, secret text, or a Credential asset that points to a vault entry.',
  'audit.AuditEvents': 'The audit trail: one hash-chained, append-only row per security-sensitive action, granted or denied.',
  'audit.AuditPurgeAnchors': 'Where the audit chain was trimmed by retention, so the remaining chain can still be verified.',
  'connectors.ConnectionDraftContributors': 'Who edited a connection draft, so none of them can approve it.',
  'connectors.ConnectionRevisions': 'One version of a connection: address, parameters and the login it uses. Approved versions never change.',
  'connectors.Connections': 'A connection to one outside system, with the revision that is active now.',
  'connectors.ConnectionSubmissions': 'A connection revision submitted for approval, with fingerprints of exactly what the approver saw.',
  'connectors.ConnectionTests': 'Test connection requests and their results, run by the Runner from the execution zone.',
  'connectors.ConnectorCapabilities': 'Capabilities of an entry in the original connector registry.',
  'connectors.ConnectorDefinitions': 'A connector definition (what kind of system and which engine), owned by the tenant.',
  'connectors.ConnectorDefinitionVersions': 'One version of a connector definition: the manifest of operations. Published versions never change.',
  'connectors.ConnectorOperations': 'The catalog of operations each connector type offers (Click, Type into, Read table and so on), each marked Available or Planned.',
  'connectors.ConnectorRegistry': 'The original connector registry from the first data model, kept for compatibility.',
  'connectors.DefinitionDraftContributors': 'Who edited a connector definition draft, so none of them can publish it.',
  'connectors.MailboxConnectionDetails': 'Mailbox settings for a connection revision: protocol, server, port, security and address.',
  'connectors.ProjectConnectionLinkOperations': 'The operations a link revision may call when the project reads "only what I pick".',
  'connectors.ProjectConnectionLinkRevisions': 'One version of a project link: the Credential asset (frozen login pair) and data scope, approved by a second person. Never changed after it is requested.',
  'connectors.ProjectConnectionLinks': 'A project\'s link to a tenant connection, with its approved revision. At run time the running project plus the connection select this link and its login.',
  'connectors.RelationalConnectionDetails': 'Database settings for a connection revision: server, port, database, encryption and read intent.',
  'connectors.RelationalIntrospectionJobs': 'Requests to list a database\'s tables and views (Discover), run by the Runner.',
  'connectors.SpecImportJobs': 'Requests to import an OpenAPI or Postman file into a connector definition.',
  'execution.IdempotencyKeys': 'Remembers the response to a request made with an idempotency key, so a retried start does not start twice.',
  'execution.NodeExecutionLog': 'Per-step execution records of a run.',
  'execution.RunCancellationRequests': 'A request to cancel a run, picked up by the orchestration at its next safe point.',
  'execution.RunHistory': 'One row per run: workflow version, trigger, status and timing. Lists and metrics read this.',
  'execution.RunInputs': 'The input a run started with.',
  'execution.RunOutputs': 'The output a run finished with, or its error category and detail.',
  'hitl.ApprovalTasks': 'A human decision a run is waiting for: assignee rule, deadline, decision and comment.',
  'hitl.NotificationLog': 'Notifications sent about approval tasks, and whether they were delivered.',
  'hitl.SlaEscalations': 'Approval tasks escalated because their deadline passed, and to whom.',
  'intake.IntakeCycles': 'One pass of an email intake over its mailbox: what was listed, stored and why it stopped.',
  'intake.IntakeMailboxState': 'Where an intake got to in its mailbox (highest message read), so nothing is read twice.',
  'intake.Intakes': 'An email intake: which mailbox connection and folder a project watches, and what to do with each message.',
  'intake.MailboxJobs': 'Test and Discover requests for a mailbox connection, run by the Runner.',
  'intake.MessageArtifactGrants': 'Which run may read a message\'s attachments.',
  'intake.MessageAttachments': 'Attachments of an intake message, stored as run artifacts with their hashes.',
  'intake.Messages': 'An email an intake picked up, and the queue item or run it became.',
  'intake.TenantRateCounters': 'Message and byte counts per tenant per time window, for intake limits.',
  'knowledge.KnowledgeBundles': 'Knowledge sources registered for agents (placeholder until the knowledge store is designed).',
  'knowledge.RunArtifacts': 'Original run artifact index from the first data model (the artifacts schema replaced it).',
  'llm.ProjectProviderKeys': 'A project\'s own LLM provider key, encrypted or held in the vault. Only the last four characters are ever shown.',
  'llm.RouteChainEntries': 'The models in a route, in fallback order, with context size and prices.',
  'llm.Routes': 'Model routes per tenant: which models a model alias resolves to.',
  'llm.TenantProviderKeys': 'A tenant-wide LLM provider key, encrypted or held in the vault.',
  'llm.TenantSettings': 'Tenant model settings, such as requiring every project to bring its own key.',
  'observability.CostLedger': 'LLM tokens and cost per call, attributed to run, tenant, project and user.',
  'projects.ProjectMembers': 'Who belongs to a project and with which role.',
  'projects.Projects': 'A project: the folder that workflows, queues, assets and connection links belong to.',
  'queues.QueueItemRuns': 'Each attempt to process a queue item: which run, when it was claimed and last reconciled.',
  'queues.QueueItems': 'One unit of work in a queue: its data, status, priority, retries and result.',
  'queues.WorkQueues': 'A work queue in a project, with its retry limit.',
  'ref.ApprovalStatusCodes': 'Approval task statuses.',
  'ref.AssetTypeCodes': 'Asset types (text, integer, boolean, JSON, credential).',
  'ref.CredentialDecisionCodes': 'Outcomes of a credential request.',
  'ref.EnvironmentCodes': 'Release environments, and whether promotion into each needs a separate approver.',
  'ref.ProjectStatusCodes': 'Project statuses.',
  'ref.QueueItemStatusCodes': 'Queue item statuses: New, In progress, Successful, Failed, Abandoned.',
  'ref.RelationalCostGuardModeCodes': 'How a database query\'s cost guard behaves.',
  'ref.RelationalEncryptModeCodes': 'Database connection encryption modes.',
  'ref.RelationalJobKindCodes': 'Kinds of database background job (test, discover).',
  'ref.RelationalJobStatusCodes': 'Database background job statuses.',
  'ref.RunStatusCodes': 'The eight run statuses, and which ones are final.',
  'ref.WorkflowVersionStatusCodes': 'Workflow version statuses, and which ones can no longer change.',
  'registry.AllowedCredentialScopes': 'Credential scopes the platform operator allows for every tenant.',
  'registry.CredentialScopeDeclarations': 'The credential scopes a workflow version declares it will request; anything else is refused at run time.',
  'registry.PromotionHistory': 'Every promotion and rollback of a workflow between environments, and who did it.',
  'registry.TenantPromotionPolicy': 'Whether a tenant requires a second person to promote.',
  'registry.TriggerFireLog': 'Each time a trigger fired, so a takeover never fires it twice.',
  'registry.Triggers': 'What starts a workflow: a schedule or a queue, with its settings.',
  'registry.WorkflowDefinitions': 'A workflow: its name, project and owner. The graph lives in its versions.',
  'registry.WorkflowPromotions': 'Which version of a workflow is live in each environment.',
  'registry.WorkflowVersions': 'One version of a workflow graph, with its content hash. Published versions never change.',
  'security.CredentialAuditLog': 'Credential decisions made by the Broker for runs (issued, refused, revoked).',
  'security.CredentialLeases': 'Short-lived credential leases the Broker issued to a run, so they can be revoked and reaped.',
  'security.CredentialPresenceChecks': '"Is this login in the vault?" requests: queued by the Platform API, answered by the Credential Broker without reading the value.',
  'security.CredentialScopeAllowedHosts': 'Allowed hosts per credential scope (retired by binding credentials to the approved connection\'s destination).',
  'security.CredentialScopeHostBindings': 'Binds a credential scope to the destination of the connection that was approved with it.',
  'security.SessionRecordingIndex': 'Index of session recordings made on target systems.',
  'security.TenantCredentialScopes': 'Credential scopes a tenant added for its own logins, and who added or replaced each login.',
  'studio.ChatMessages': 'Messages in a Workflow Studio assistant chat.',
  'studio.ChatSessions': 'A Workflow Studio assistant chat about one workflow.',
  'studio.ChatSessionShares': 'Who an assistant chat was shared with.',
  'studio.WorkflowComments': 'Comments on a workflow or one of its steps, with replies.',
  'studio.WorkflowLayouts': 'Where each step sits on the canvas, and the layout direction.',
  'tenancy.Permissions': 'The permission codes personas can grant.',
  'tenancy.RolePermissions': 'Which permissions each persona grants.',
  'tenancy.Roles': 'Personas (roles) such as Admin, Builder or Approver.',
  'tenancy.ServiceAccountPermissions': 'Which svc.* permissions each service account holds.',
  'tenancy.ServiceAccounts': 'Service identities (for example the Agent Runner) that call internal routes.',
  'tenancy.ServicePermissions': 'The svc.* permission codes for service accounts.',
  'tenancy.TenantQuotas': 'Per-tenant limits: active runs, tokens per day, credential leases per hour, queue trigger concurrency.',
  'tenancy.Tenants': 'A tenant (customer organisation) and its data residency region.',
  'tenancy.TenantUserRoles': 'Which personas a user holds in a tenant.',
  'tenancy.TenantUsers': 'Which tenants a user belongs to.',
  'tenancy.Users': 'A person who can sign in, linked to their identity provider subject.',
};

/**
 * Builds the data dictionary from the migrations: every schema and table, its columns, keys and the migration that made it.
 * Steps:
 * 1. Read the scripts in number order; keep the raw text for comments and a comment-stripped copy for parsing.
 * 2. CREATE TABLE: split the body on top-level commas into columns and constraints; the contiguous comment block just above is the table's note.
 * 3. ALTER TABLE ... ADD adds columns; DROP COLUMN and DROP TABLE remove them, so the result is the schema as master leaves it.
 * 4. Group tables under their schema with the hand-written purpose.
 * @returns {Array<object>} Schemas with purpose and tables.
 */
function dataDictionary() {
  const tables = new Map();
  const clean = (n) => n.replace(/[[\]]/g, '');
  const splitTop = (body) => { const out = []; let depth = 0, cur = '', q = false; for (const ch of body) { if (ch === "'") q = !q; if (!q && ch === '(') depth++; if (!q && ch === ')') depth--; if (!q && ch === ',' && depth === 0) { out.push(cur); cur = ''; } else cur += ch; } if (cur.trim()) out.push(cur); return out.map((s) => s.trim()).filter(Boolean); };
  const parseCol = (part, mig) => {
    const m = part.match(/^\[?([A-Za-z_][\w]*)\]?\s+([A-Za-z][A-Za-z0-9]*(?:\s*\([^)]*\))?)([\s\S]*)$/);
    if (!m || /^(CONSTRAINT|PRIMARY|UNIQUE|INDEX|CHECK|FOREIGN|PERIOD)$/i.test(m[1])) return null;
    const rest = m[3];
    const ref = rest.match(/REFERENCES\s+([\w.[\]]+)/i);
    return { name: m[1], type: m[2].replace(/\s+/g, '').toLowerCase(), nullable: !/NOT\s+NULL/i.test(rest), identity: /IDENTITY/i.test(rest), pk: /PRIMARY\s+KEY/i.test(rest), ref: ref ? clean(ref[1]) : '', computed: /^\s*AS\s/i.test(part.slice(m[1].length + 2)), added: mig };
  };
  const files = fs.readdirSync(MIGRATIONS).filter((f) => /^\d{4}_.*\.sql$/i.test(f)).sort();
  for (const f of files) {
    const raw = read(path.join(MIGRATIONS, f));
    const mig = f.slice(0, 4);
    const sql = raw.replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/--[^\n]*/g, '');
    for (const m of sql.matchAll(/CREATE\s+TABLE\s+([\w.[\]]+)\s*\(/gi)) {
      const name = clean(m[1]);
      if (!name.includes('.') || name.startsWith('#')) continue;
      let i = m.index + m[0].length, depth = 1, body = '';
      while (i < sql.length && depth > 0) { const ch = sql[i]; if (ch === '(') depth++; if (ch === ')') depth--; if (depth > 0) body += ch; i++; }
      if (tables.has(name)) continue;
      const parts = splitTop(body);
      const cols = [];
      const keys = { pk: [], fks: [] };
      for (const p of parts) {
        const pk = p.match(/PRIMARY\s+KEY\s*(?:CLUSTERED|NONCLUSTERED)?\s*\(([^)]*)\)/i);
        if (pk && /^(CONSTRAINT|PRIMARY)/i.test(p)) { keys.pk.push(...pk[1].split(',').map((c) => clean(c.trim().split(/\s+/)[0]))); continue; }
        const fk = p.match(/FOREIGN\s+KEY\s*\(([^)]*)\)\s*REFERENCES\s+([\w.[\]]+)/i);
        if (fk) { keys.fks.push({ cols: fk[1].split(',').map((c) => clean(c.trim())), ref: clean(fk[2]) }); continue; }
        const c = parseCol(p, mig);
        if (c) cols.push(c);
      }
      for (const c of cols) { if (keys.pk.includes(c.name)) c.pk = true; const fk = keys.fks.find((k) => k.cols.length === 1 && k.cols[0] === c.name); if (fk && !c.ref) c.ref = fk.ref; }
      // The note: the contiguous comment lines right above this CREATE TABLE in the raw script.
      const rawAt = raw.search(new RegExp('CREATE\\s+TABLE\\s+\\[?' + name.split('.')[0] + '\\]?\\.\\[?' + name.split('.')[1] + '\\]?\\s*\\(', 'i'));
      let note = '';
      if (rawAt >= 0) {
        const before = raw.slice(0, rawAt).split(/\r?\n/);
        before.pop();
        const block = [];
        for (let k = before.length - 1; k >= 0; k--) { const l = before[k].trim(); if (l.startsWith('--')) block.unshift(l.replace(/^-+\s?/, '')); else break; }
        note = block.join(' ').replace(/\s+/g, ' ').trim();
      }
      tables.set(name, { name, schema: name.split('.')[0], table: name.split('.')[1], created: mig, createdFile: f, columns: cols, note });
    }
    for (const m of sql.matchAll(/ALTER\s+TABLE\s+([\w.[\]]+)\s+ADD\s+(?!CONSTRAINT\b)([\s\S]*?)(?=;|\n\s*GO\b|\n\s*END\b|\n\s*(?:IF|ALTER|CREATE|UPDATE|INSERT|EXEC|DECLARE|SET)\b)/gi)) {
      const t = tables.get(clean(m[1]));
      if (!t) continue;
      for (const p of splitTop(m[2])) { const c = parseCol(p, mig); if (c && !t.columns.some((x) => x.name.toLowerCase() === c.name.toLowerCase())) t.columns.push(c); }
    }
    for (const m of sql.matchAll(/ALTER\s+TABLE\s+([\w.[\]]+)\s+DROP\s+COLUMN\s+([\w[\],\s]+?)(?=;|\n)/gi)) {
      const t = tables.get(clean(m[1]));
      if (t) { const drop = m[2].split(',').map((c) => clean(c.trim()).toLowerCase()); t.columns = t.columns.filter((c) => !drop.includes(c.name.toLowerCase())); }
    }
    for (const m of sql.matchAll(/DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?([\w.[\]]+)/gi)) tables.delete(clean(m[1]));
  }
  /** Shortens a note to its first two sentences. */
  const brief = (n) => { if (!n) return ''; const s = n.match(/^(.+?[.!?])(\s|$)(.+?[.!?])?(\s|$)/); const b = s ? (s[1] + (s[3] ? ' ' + s[3] : '')) : n; return b.length > 320 ? b.slice(0, 317) + '…' : b; };
  const schemas = [...new Set([...tables.values()].map((t) => t.schema))].sort();
  return schemas.map((s) => ({
    schema: s,
    purpose: SCHEMA_PURPOSE[s] || '',
    tables: [...tables.values()].filter((t) => t.schema === s).sort((a, b) => a.table.localeCompare(b.table)).map((t) => ({ ...t, brief: TABLE_PURPOSE[t.name] || brief(t.note) })),
  }));
}

const hosts = HOSTS.map((h) => ({ ...h, components: componentsOf(path.join(ROOT, h.csproj)) }));
const claude = read(path.join(ROOT, 'CLAUDE.md'));
const docs = documents();
const migs = migrations();
const data = {
  generatedAt: new Date().toISOString(),
  commit: git('rev-parse --short HEAD'),
  branch: git('rev-parse --abbrev-ref HEAD'),
  lastMigration: migs.length ? migs[migs.length - 1].file : '',
  hosts,
  components: components(hosts),
  migrations: migs,
  dictionary: dataDictionary(),
  rules: section(claude, /^Rules that bite/i),
  decisions: section(claude, /^Owner decisions in force/i),
  layout: section(claude, /^Layout/i),
  risks: residualRisks(docs),
  docs,
};
fs.writeFileSync(OUT, JSON.stringify(data));
process.stdout.write(`Technical reference data written: ${docs.length} documents, ${data.components.length} components, ${migs.length} migrations, ${data.risks.length} threat models with residual risks (${(fs.statSync(OUT).size / 1024).toFixed(0)} KB).\n`);
