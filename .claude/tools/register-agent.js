#!/usr/bin/env node
// Reusable registration tool: every dispatched agent (Architect or
// specialist/Team Member) calls this once, as its very first action, right
// after being told its own name, chunk, and role in its dispatch prompt.
//
// Usage:
//   node .claude/tools/register-agent.js --name "Falcon" --chunk build-multitenancy-library --role architect
//
// Why this exists: a Claude Code session_id is not 1:1 with a named roster
// agent (an Architect and every specialist it dispatches all run as
// subagents of one shared top-level session), and a rate-limited/resumed
// agent gets a brand-new transcript file with no memory of what it already
// wrote elsewhere. Parsing ledger prose or task descriptions to guess who's
// acting is a fallback of last resort — this call is the real fix: printing
// this line is the entire mechanism. It lands in this agent's own
// transcript as a Bash tool call, and the session-activity Stop hook
// (.claude/hooks/log-session-activity.js) scans every subagent transcript
// for exactly this call to resolve "who is this," reliably and explicitly,
// including freshly after a resume — since the resumed agent is told to
// call it again as its first action too, in its own new transcript.
//
// This script has no effect on anything but its own stdout and (best-
// effort, non-fatal) an audit trail file — it never blocks or influences
// the calling agent's actual work.
'use strict';

const fs = require('fs');
const path = require('path');

function arg(name) {
  var i = process.argv.indexOf('--' + name);
  return i !== -1 && process.argv[i + 1] !== undefined ? process.argv[i + 1] : null;
}

var name = arg('name');
var chunk = arg('chunk');
var role = arg('role');

if (!name) {
  console.error('Usage: node register-agent.js --name "<Team name, e.g. Backend Dev (otel)>" [--chunk <chunk-id>] [--role <architect|specialist-type>]');
  process.exit(1);
}

var record = { name: name, chunk: chunk || null, role: role || null, ts: new Date().toISOString() };

// This printed line is the actual mechanism — the Stop hook's transcript
// scan looks for it verbatim (see detectRegistrationCall). Keep the --name
// flag and its value together and unambiguous if this format ever changes.
console.log('AGENT-REGISTER --name "' + name + '" --chunk "' + (chunk || '') + '" --role "' + (role || '') + '" --ts "' + record.ts + '"');

// Best-effort audit trail, not required for the mechanism above to work —
// never let a filesystem hiccup here make this call look like it failed.
try {
  var claudeDir = path.join(__dirname, '..'); // .claude/tools/.. -> .claude
  var registryFile = path.join(claudeDir, '.session-log-state', '_agent-registrations.jsonl');
  fs.mkdirSync(path.dirname(registryFile), { recursive: true });
  fs.appendFileSync(registryFile, JSON.stringify(record) + '\n', 'utf8');
} catch (e) { /* audit trail only — never fail the registration on its account */ }

process.exit(0);
