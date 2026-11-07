#!/usr/bin/env node
// Regenerates the JSON snapshot embedded in both agent dashboard pages, so they stay accurate when
// opened straight from disk. The page's live refresh only reaches the ledger and roster, and only
// over http://, so this is also the one way a chunk's description, dependencies, Deliverables,
// Definition of Done, and Do-not list get into the page.
//
// Usage:
//   node .claude/tools/regenerate-dashboard-snapshot.js
//
// Run it after changing .claude/build-status.md, .claude/agent-roster.json, or a chunk's SKILL.md.
// It replaces only the #dashboard-data block; the page's markup, styles, and scripts are untouched.
// It reads each source once and writes the page once, so it is safe to re-run at any time.
'use strict';

const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', '..');
const DASHBOARD_FOLDER = path.join(ROOT, '.claude', 'skills', 'build-agent-dashboard');
const DASHBOARD_PATH = path.join(DASHBOARD_FOLDER, 'dashboard.html');
const DASHBOARD_V2_PATH = path.join(DASHBOARD_FOLDER, 'dashboard-v2.html');
const BLOB_PATTERN = /(<script type="application\/json" id="dashboard-data">\s*)([\s\S]*?)(\s*<\/script>)/;
const NO_SKILL_NOTE = 'Not available - this chunk has no SKILL.md of its own; see its ledger notes.';

/**
 * Reads every chunk row from the build ledger.
 * Steps:
 * 1. Keep only table rows naming a build-* chunk, which skips the header and the escalation log.
 * 2. Split the fixed columns, and rejoin everything after them so a pipe in the notes survives.
 * @returns {Array<object>} One entry per chunk, in ledger order.
 */
function readLedgerRows() {
  const ledger = fs.readFileSync(path.join(ROOT, '.claude', 'build-status.md'), 'utf8');
  return ledger
    .split(/\r?\n/)
    .filter((line) => line.startsWith('| build-'))
    .map((line) => {
      const cells = line.trim().split('|').slice(1, -1).map((cell) => cell.trim());
      return {
        id: cells[0],
        tier: cells[1],
        preStart: cells[2],
        postCompletion: cells[3],
        revisionCycles: parseInt(cells[4], 10) || 0,
        notes: cells.slice(5).join('|').trim(),
      };
    });
}

/**
 * Collects the top-level bullets under one "## Heading" of a SKILL.md, verbatim.
 * Steps:
 * 1. Find the heading and stop at the next "## " heading. "###" subheadings stay in the section.
 * 2. Strip each bullet's checkbox, and append indented lines to the bullet they continue.
 * @param {string} markdown The SKILL.md text.
 * @param {string} heading The heading text, without its "## " prefix.
 * @returns {string[]} The section's bullets, or an empty array if the heading is absent.
 */
function readSectionItems(markdown, heading) {
  const lines = markdown.split(/\r?\n/);
  const start = lines.findIndex((line) => line.trim() === `## ${heading}`);
  if (start < 0) return [];

  const items = [];
  for (let i = start + 1; i < lines.length && !lines[i].startsWith('## '); i++) {
    const bullet = lines[i].match(/^- (?:\[[ xX]\] )?(.*)$/);
    if (bullet) {
      items.push(bullet[1].trim());
    } else if (items.length > 0 && /^\s+\S/.test(lines[i])) {
      items[items.length - 1] += ` ${lines[i].trim()}`;
    }
  }
  return items;
}

/**
 * Reads the facts the dashboard shows from one chunk's SKILL.md.
 * @param {string} chunkId The chunk id, which is also its skill folder name.
 * @returns {object|null} The chunk's facts, or null for a ledger row with no SKILL.md.
 */
function readSkillFacts(chunkId) {
  const skillPath = path.join(ROOT, '.claude', 'skills', chunkId, 'SKILL.md');
  if (!fs.existsSync(skillPath)) return null;

  const markdown = fs.readFileSync(skillPath, 'utf8');
  const readField = (label) => {
    const match = markdown.match(new RegExp(`^- ${label}: (.*)$`, 'm'));
    return match ? match[1].trim() : '';
  };
  return {
    description: (markdown.match(/^description: (.*)$/m) || [])[1] || '',
    dependsOn: readField('Depends on'),
    blocks: readField('Blocks'),
    precondition: (markdown.match(/^- \*\*Precondition[^*]*\*\*\s*(.*)$/m) || [])[1] || null,
    deliverables: readSectionItems(markdown, 'Deliverables'),
    definitionOfDone: readSectionItems(markdown, 'Definition of done'),
    doNot: readSectionItems(markdown, 'Do not'),
  };
}

/**
 * Builds the dashboard's data object, reusing the agent-type list the page already embeds.
 * @param {object} previous The currently embedded data.
 * @returns {object} The replacement data.
 */
function buildSnapshot(previous) {
  const roster = JSON.parse(fs.readFileSync(path.join(ROOT, '.claude', 'agent-roster.json'), 'utf8'));
  const assignedByChunk = Object.fromEntries((roster.chunks || []).map((chunk) => [chunk.id, chunk.assignedAgent]));

  const chunks = readLedgerRows().map((row) => {
    const facts = readSkillFacts(row.id);
    return {
      id: row.id,
      tier: row.tier,
      description: facts ? facts.description : 'Tracked in the ledger without its own SKILL.md - see the notes below.',
      dependsOn: facts ? facts.dependsOn : 'See ledger notes',
      blocks: facts ? facts.blocks : 'See ledger notes',
      precondition: facts ? facts.precondition : null,
      preStart: row.preStart,
      postCompletion: row.postCompletion,
      revisionCycles: row.revisionCycles,
      notes: row.notes,
      assignedAgent: assignedByChunk[row.id] ?? null,
      deliverables: facts ? facts.deliverables : [NO_SKILL_NOTE],
      definitionOfDone: facts ? facts.definitionOfDone : [NO_SKILL_NOTE],
      doNot: facts ? facts.doNot : [],
    };
  });

  const skillCount = chunks.filter((chunk) => chunk.deliverables[0] !== NO_SKILL_NOTE).length;
  return {
    meta: {
      snapshotAt: new Date().toISOString(),
      rosterLastUpdated: roster.lastUpdated,
      sources: [
        '.claude/build-status.md',
        '.claude/agent-roster.json',
        '.claude/skills/master-build-orchestrator/SKILL.md',
        `all ${skillCount} chunk .claude/skills/build-*/SKILL.md files`,
      ],
    },
    agentTypes: previous.agentTypes,
    roster: roster.agents.map((agent) => ({
      name: agent.name,
      type: agent.type,
      chunk: agent.chunk,
      status: agent.status,
      presence: agent.presence || (agent.status === 'In Progress' ? 'Online' : 'Offline'),
      startedAt: agent.startedAt,
    })),
    chunks,
  };
}

/**
 * Replaces one page's embedded data block.
 * @param {string} pagePath The page to update.
 * @param {string} json The serialized snapshot. A replacer function keeps "$" in values literal.
 */
function writeSnapshot(pagePath, json) {
  const html = fs.readFileSync(pagePath, 'utf8');
  if (!BLOB_PATTERN.test(html)) throw new Error(`Could not find the #dashboard-data block in ${pagePath}.`);
  fs.writeFileSync(pagePath, html.replace(BLOB_PATTERN, (_, open, __, close) => open + json + close));
}

/**
 * Rewrites both pages' data and prints a summary.
 * Steps:
 * 1. Parse dashboard.html's current block, which supplies the agent-type list.
 * 2. Serialize the new data, escaping "</" so a value can never close the surrounding script tag.
 * 3. Write the same data to both pages.
 */
function main() {
  const blob = fs.readFileSync(DASHBOARD_PATH, 'utf8').match(BLOB_PATTERN);
  if (!blob) throw new Error('Could not find the #dashboard-data block in dashboard.html.');

  const snapshot = buildSnapshot(JSON.parse(blob[2]));
  const json = JSON.stringify(snapshot, null, 2).replace(/<\//g, '<\\/');
  writeSnapshot(DASHBOARD_PATH, json);
  writeSnapshot(DASHBOARD_V2_PATH, json);

  console.log(`Dashboard snapshots regenerated: ${snapshot.chunks.length} chunks, ${snapshot.roster.length} agents.`);
}

main();
