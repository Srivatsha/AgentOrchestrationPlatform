#!/usr/bin/env node
// Stop hook: appends this turn's new assistant text and tool-call/result
// pairs to ../session-activity.jsonl, a shared log every Claude Code session
// in this repo writes to. The build-agent-dashboard Slack tab live-fetches
// it to show real activity alongside the ledger-derived checkpoints.
//
// Purely observational — must never affect whether the assistant is allowed
// to stop. Every failure mode below falls through to the top-level catch and
// exits 0 silently; the hook command itself also wraps this in `|| true` and
// runs it async as a second and third layer of defense.
'use strict';

const fs = require('fs');
const path = require('path');

const MAX_LINES_PER_RUN = 500; // bound worst-case work on a huge/resumed transcript
const MAX_TEXT_CHARS = 2000;
const MAX_OUTPUT_CHARS = 1200;
const MAX_INPUT_CHARS = 400;

function truncate(s, n) {
  s = String(s);
  return s.length > n ? s.slice(0, n - 1) + '…' : s;
}

function summarizeToolInput(tool, input) {
  if (!input) return '';
  if (tool === 'Bash' && input.command) return truncate(input.command, MAX_INPUT_CHARS);
  if ((tool === 'Write' || tool === 'Edit' || tool === 'Read') && input.file_path) return input.file_path;
  try { return truncate(JSON.stringify(input), MAX_INPUT_CHARS); } catch (e) { return ''; }
}

function extractResultText(content) {
  if (typeof content === 'string') return content;
  if (Array.isArray(content)) {
    return content.filter(function (b) { return b && b.type === 'text' && typeof b.text === 'string'; })
      .map(function (b) { return b.text; }).join('\n');
  }
  return '';
}

// A Claude Code `session_id` is not 1:1 with a named roster agent: agents
// spawned via the Agent tool (Architect under a Manager, specialist under
// an Architect) run as subagents of the SAME top-level session and share
// its session_id (confirmed empirically — a spawned test subagent reported
// the identical scratchpad/session UUID as its parent). So the only honest
// way to know "who" is acting within one session's transcript is to watch
// for the moment an agent writes its own name into the ledger — this repo's
// own convention already has every Architect and specialist do exactly
// that ("Architect <Name>, pre-start/post-completion:", "Specialist
// assigned: <Name>.") the moment it starts or finishes its own review.
// Scoped to edits of build-status.md specifically, since those two phrases
// appear verbatim elsewhere too (e.g. this very dashboard's own embedded
// JSON snapshot) and would otherwise false-positive.
function detectDeclaredName(text) {
  if (!text) return null;
  var m = /Architect ([A-Z][A-Za-z.'’\- ]*?), (?:pre-start|post-completion)/.exec(text);
  if (m) return m[1].trim();
  m = /Specialist assigned: ([A-Z][A-Za-z.'’\- ]*?)\./.exec(text);
  if (m) return m[1].trim();
  return null;
}

// The explicit, intentional signal: every dispatched agent's first action
// is to call the reusable .claude/tools/register-agent.js tool with its own
// assigned name (see that file for the convention and master-build-
// orchestrator/SKILL.md's "Naming & the agent roster" for where it's
// invoked from). This is preferred over the ledger-text/description
// heuristics below whenever present — it's a deliberate declaration, not
// text incidentally matching a pattern, and critically it survives a
// rate-limit resume: a resumed agent registers again as its first action in
// its brand-new transcript, exactly where the old ledger-write heuristic
// goes blind.
function detectRegistrationCall(command) {
  if (!command || command.indexOf('register-agent.js') === -1) return null;
  var m = /--name[= ]"([^"]+)"/.exec(command) || /--name[= ]'([^']+)'/.exec(command) || /--name[= ](\S+)/.exec(command);
  return m ? m[1].trim() : null;
}

// The incremental walk in extractEntries only ever looks at the last
// MAX_LINES_PER_RUN new lines (bounding per-run cost on a huge transcript),
// which means a session's first-ever declaration can sit well outside that
// window on the very first run against an already-large, pre-existing
// transcript — this repo's real Manager/orchestrator session is 1900+ lines
// with its declaration at line ~370, so the windowed walk alone would never
// see it and every entry would be stuck with declaredActor: null forever.
// This is the fix: whenever a session has no cached persona yet, scan the
// WHOLE transcript once, backward from the end, purely to find the most
// recent declaration — cheap in the common case (it stops at the first
// hit, and the most recent declaration is usually near the end), and only
// ever runs until a persona is found and cached in that session's state.
function findLatestDeclaredName(lines) {
  for (var i = lines.length - 1; i >= 0; i--) {
    var msg;
    try { msg = JSON.parse(lines[i]); } catch (e) { continue; }
    if (msg.type !== 'assistant') continue;
    var content = msg.message && msg.message.content;
    if (!Array.isArray(content)) continue;
    for (var j = content.length - 1; j >= 0; j--) {
      var block = content[j];
      if (block.type !== 'tool_use' || !block.input) continue;
      if (block.name === 'Bash') {
        var registered = detectRegistrationCall(block.input.command);
        if (registered) return registered;
      } else if ((block.name === 'Edit' || block.name === 'Write') && /build-status\.md$/.test(String(block.input.file_path || ''))) {
        var declared = detectDeclaredName(block.input.new_string || block.input.content || '');
        if (declared) return declared;
      }
    }
  }
  return null;
}

// A rate-limited/resumed agent gets a BRAND NEW subagent transcript file —
// confirmed from a real report in this repo's own log ("Five agents hit the
// same rate limit and were resumed... each picked back up from its actual
// last checkpoint") — so it never re-writes the original "Architect <Name>,
// pre-start:" line into build-status.md; that line only exists in the old,
// now-abandoned transcript. findLatestDeclaredName alone goes blind after a
// resume. This is the second, independent signal that survives it: every
// subagent's own <id>.meta.json carries a `description` that names the
// chunk in plain text (empirically: "Build agent-runtime chunk", "Security
// review of LLM Gateway chunk", ...) even on a fresh resume, since the
// dispatching prompt is rebuilt fresh each time. Matching that chunk name
// against agent-roster.json's own chunk assignments resolves the name
// directly — no ledger text required at all.
function loadChunkAgentMap(claudeDir) {
  var map = {};
  try {
    var roster = JSON.parse(fs.readFileSync(path.join(claudeDir, 'agent-roster.json'), 'utf8'));
    (roster.agents || []).forEach(function (a) {
      if (!a.chunk) return;
      if (!map[a.chunk]) map[a.chunk] = [];
      map[a.chunk].push({ name: a.name, type: a.type });
    });
  } catch (e) { /* roster not readable: fall back handled by caller */ }
  return map;
}

function resolveNameFromDescription(description, agentType, chunkMap) {
  if (!description) return null;
  var descLower = description.toLowerCase();
  var chunkIds = Object.keys(chunkMap);
  var matchedChunk = null;
  for (var i = 0; i < chunkIds.length; i++) {
    var cid = chunkIds[i];
    var bare = cid.replace(/^build-/, '');
    if (descLower.indexOf(cid.toLowerCase()) !== -1 || descLower.indexOf(bare.toLowerCase()) !== -1) {
      matchedChunk = cid;
      break;
    }
  }
  if (!matchedChunk) return null;
  var candidates = chunkMap[matchedChunk] || [];
  if (!candidates.length) return null;
  // Two roles (an Architect and a specialist) commonly share one chunk —
  // agentType (when it's a real type, not the generic "general-purpose"
  // dispatch fallback) is what disambiguates which of them this is.
  if (agentType && agentType !== 'general-purpose') {
    var typed = candidates.filter(function (c) { return c.type === agentType; });
    if (typed.length === 1) return typed[0].name;
  }
  if (candidates.length === 1) return candidates[0].name;
  return null; // genuinely ambiguous — abstain rather than guess wrong
}

// Walks the transcript lines that are new since this session's last run,
// pairing each tool_use with the tool_result that follows it in the same
// turn (they are always adjacent - the assistant's tool_use message is
// immediately followed by a user-role message carrying the result). Also
// threads a "currently declared actor" through the walk, carried in from
// (and back out to) the session's persisted state so it survives across
// separate Stop-hook invocations of the same long-running session.
function extractEntries(newLines, sessionId, cwd, startingPersona) {
  var entries = [];
  var pendingToolUses = {}; // tool_use_id -> { tool, input, ts }
  var currentPersona = startingPersona || null;

  newLines.forEach(function (line) {
    var msg;
    try { msg = JSON.parse(line); } catch (e) { return; }
    var role = msg.type;
    var ts = msg.timestamp || new Date().toISOString();
    var content = msg.message && msg.message.content;

    if (role === 'assistant') {
      if (typeof content === 'string' && content.trim()) {
        entries.push({ ts: ts, sessionId: sessionId, cwd: cwd, kind: 'text', text: truncate(content.trim(), MAX_TEXT_CHARS), declaredActor: currentPersona });
      } else if (Array.isArray(content)) {
        content.forEach(function (block) {
          if (block.type === 'text' && block.text && block.text.trim()) {
            entries.push({ ts: ts, sessionId: sessionId, cwd: cwd, kind: 'text', text: truncate(block.text.trim(), MAX_TEXT_CHARS), declaredActor: currentPersona });
          } else if (block.type === 'tool_use' && block.id) {
            pendingToolUses[block.id] = { tool: block.name, input: block.input, ts: ts };
            if (block.name === 'Bash' && block.input) {
              var registered = detectRegistrationCall(block.input.command);
              if (registered) currentPersona = registered;
            } else if ((block.name === 'Edit' || block.name === 'Write') && block.input && /build-status\.md$/.test(String(block.input.file_path || ''))) {
              var declared = detectDeclaredName(block.input.new_string || block.input.content || '');
              if (declared) currentPersona = declared;
            }
          }
        });
      }
    } else if (role === 'user' && Array.isArray(content)) {
      content.forEach(function (block) {
        if (block.type !== 'tool_result' || !block.tool_use_id) return;
        var call = pendingToolUses[block.tool_use_id];
        if (!call) return; // result for a tool_use outside this batch: skip rather than guess
        delete pendingToolUses[block.tool_use_id];
        entries.push({
          ts: call.ts, sessionId: sessionId, cwd: cwd,
          kind: 'tool', tool: call.tool,
          input: summarizeToolInput(call.tool, call.input),
          output: truncate(extractResultText(block.content), MAX_OUTPUT_CHARS),
          isError: !!block.is_error,
          declaredActor: currentPersona
        });
      });
    }
  });

  return { entries: entries, endingPersona: currentPersona };
}

// Processes one session's transcript file incrementally: reads only what's
// new since that session's own persisted state, extracts entries, appends
// them, and updates the state. Skips the read entirely when the file's size
// hasn't changed since last time — most sibling sessions are idle between
// any one session's own turns, and these transcripts can run into the tens
// of megabytes, so re-reading an unchanged one on every invocation would be
// pure waste.
function processTranscriptFile(transcriptPath, sessionId, cwd, outputFile, stateDir, descriptionHint) {
  var stateFile = path.join(stateDir, sessionId + '.json');
  var stat;
  try { stat = fs.statSync(transcriptPath); } catch (e) { return; }

  var lastLine = 0, lastSize = -1, startingPersona = null;
  try {
    var state = JSON.parse(fs.readFileSync(stateFile, 'utf8'));
    if (typeof state.lastLine === 'number') lastLine = state.lastLine;
    if (typeof state.lastSize === 'number') lastSize = state.lastSize;
    if (typeof state.persona === 'string') startingPersona = state.persona;
  } catch (e) { /* no prior state for this session: process from the start */ }

  if (stat.size === lastSize) return; // unchanged since last run — nothing to do

  var lines = fs.readFileSync(transcriptPath, 'utf8').split(/\r?\n/).filter(Boolean);

  // Ledger self-declaration first (this session's own explicit word on who
  // it is); the meta.json description-based chunk match only fills in when
  // that's genuinely absent (most commonly: a post-resume session that
  // hasn't reached another pre-start/post-completion write yet).
  if (startingPersona === null) startingPersona = findLatestDeclaredName(lines) || descriptionHint || null;

  if (lastLine >= lines.length) {
    fs.mkdirSync(stateDir, { recursive: true });
    fs.writeFileSync(stateFile, JSON.stringify({ lastLine: lines.length, lastSize: stat.size, persona: startingPersona }), 'utf8');
    return;
  }

  var startIndex = Math.max(lastLine, lines.length - MAX_LINES_PER_RUN);
  var result = extractEntries(lines.slice(startIndex), sessionId, cwd, startingPersona);

  if (result.entries.length) {
    var payload = result.entries.map(function (e) { return JSON.stringify(e); }).join('\n') + '\n';
    fs.appendFileSync(outputFile, payload, 'utf8');
  }

  fs.mkdirSync(stateDir, { recursive: true });
  fs.writeFileSync(stateFile, JSON.stringify({ lastLine: lines.length, lastSize: stat.size, persona: result.endingPersona }), 'utf8');
}

// A top-level session and every agent it spawns via the Agent tool (an
// Architect under the Manager, a specialist under an Architect, at any
// depth) share ONE session_id — but each spawned agent still gets its own
// FULL transcript, filed at <transcriptDir>/<topLevelSessionId>/subagents/
// agent-<id>.jsonl, flat regardless of nesting depth (confirmed empirically
// against this repo's real orchestrator session: 24 subagent files, spawn
// depths 1 and 2, all sitting directly in that one folder — and this is
// where each Architect's/specialist's own "Architect <Name>, pre-start:"
// self-declaration actually lives, NOT in the parent's transcript, which
// only ever sees the single outgoing Agent tool_use and its final returned
// summary). So a session's activity means its own transcript PLUS every
// file under its subagents/ folder, each walked and attributed
// independently.
function processSessionTree(transcriptDir, topLevelId, cwd, outputFile, stateDir, chunkMap) {
  var topFile = path.join(transcriptDir, topLevelId + '.jsonl');
  processTranscriptFile(topFile, topLevelId, cwd, outputFile, stateDir, null);

  var subDir = path.join(transcriptDir, topLevelId, 'subagents');
  var subFiles;
  try { subFiles = fs.readdirSync(subDir); } catch (e) { subFiles = []; }
  subFiles.forEach(function (fname) {
    if (!/\.jsonl$/.test(fname)) return;
    var base = fname.slice(0, -'.jsonl'.length);
    var subId = topLevelId + '__' + base;
    var descriptionHint = null;
    try {
      var meta = JSON.parse(fs.readFileSync(path.join(subDir, base + '.meta.json'), 'utf8'));
      descriptionHint = resolveNameFromDescription(meta.description, meta.agentType, chunkMap);
    } catch (e) { /* no meta.json, or unreadable: no hint available for this file */ }
    processTranscriptFile(path.join(subDir, fname), subId, cwd, outputFile, stateDir, descriptionHint);
  });
}

// This session's own Stop event is the trigger, but not the only thing
// processed: every session for this project writes its live transcript to
// the SAME directory Claude Code hands us as this session's own
// `transcript_path` (one file per top-level session_id, updated
// continuously, independent of whether that other session's own hooks ever
// loaded — a session already running when the Stop hook was first
// registered never picks it up until it restarts or reloads config). So
// rather than depend on every session having a working hook, this one
// opportunistically scans every sibling top-level transcript (and each
// one's own subagents/ tree) in that same directory each time it fires —
// turning "one session's Stop hook" into "the whole project's activity
// gets updated whenever any hooked session takes a turn."
function main() {
  var input = JSON.parse(fs.readFileSync(0, 'utf8'));
  var sessionId = input.session_id || 'unknown-session';
  var transcriptPath = input.transcript_path;
  if (!transcriptPath || !fs.existsSync(transcriptPath)) return;

  var claudeDir = path.join(__dirname, '..'); // .claude/hooks/.. -> .claude
  var outputFile = path.join(claudeDir, 'session-activity.jsonl');
  var stateDir = path.join(claudeDir, '.session-log-state');
  var cwd = input.cwd || '';
  var transcriptDir = path.dirname(transcriptPath);
  var chunkMap = loadChunkAgentMap(claudeDir);

  processSessionTree(transcriptDir, sessionId, cwd, outputFile, stateDir, chunkMap);

  var siblings;
  try { siblings = fs.readdirSync(transcriptDir); } catch (e) { siblings = []; }
  siblings.forEach(function (fname) {
    if (!/\.jsonl$/.test(fname)) return;
    var siblingId = fname.slice(0, -'.jsonl'.length);
    if (siblingId === sessionId) return; // already handled above with the richer stdin-provided cwd
    processSessionTree(transcriptDir, siblingId, cwd, outputFile, stateDir, chunkMap);
  });
}

try { main(); } catch (e) { /* fail silent: never block Stop */ }
process.exit(0);
