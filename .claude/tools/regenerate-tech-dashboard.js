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

/**
 * Describes every src/<Component> folder: its projects (layers), source size, test project and the hosts that run it.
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
  rules: section(claude, /^Rules that bite/i),
  decisions: section(claude, /^Owner decisions in force/i),
  layout: section(claude, /^Layout/i),
  risks: residualRisks(docs),
  docs,
};
fs.writeFileSync(OUT, JSON.stringify(data));
process.stdout.write(`Technical reference data written: ${docs.length} documents, ${data.components.length} components, ${migs.length} migrations, ${data.risks.length} threat models with residual risks (${(fs.statSync(OUT).size / 1024).toFixed(0)} KB).\n`);
