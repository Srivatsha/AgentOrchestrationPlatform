// dev-logins.js: DEVELOPMENT ONLY helper for scripts/dev-services-up.sh (the bash twin of scripts/dev-logins.ps1).
// Creates the git-ignored dev-logins file (never overwrites it) and prints one "Secrets__Development__<name>=<json>" line per valid row
// for the caller to pass to `env` for the Credential Broker process only. Never prints a password except in those lines, which the caller
// must not echo; warnings go to stderr and name a row index only.
//
// Usage: node scripts/dev-logins.js <dev-logins.json path> <demolab.env path>
//   stdout: first line "STATUS exists|seeded|empty", then one line per valid row.
//
// Steps: 1. create the file when absent (seed the lab reader when the lab env file has DEMOLAB_READER_PASSWORD).
//        2. validate each row (tenant GUID, kind, scope, fields); skip bad rows with a warning by index.
//        3. print the status line and the env lines.
const fs = require('fs');
const path = require('path');

const [filePath, labEnvPath] = process.argv.slice(2);
let status = 'exists';

// Step 1: create on first run, never overwrite.
if (!fs.existsSync(filePath)) {
  const rows = [];
  status = 'empty';
  if (fs.existsSync(labEnvPath)) {
    const line = fs.readFileSync(labEnvPath, 'utf8').split(/\r?\n/).find((l) => l.startsWith('DEMOLAB_READER_PASSWORD='));
    if (line) {
      rows.push({ tenantId: '11111111-1111-1111-1111-111111111111', kind: 'relational', scope: 'db-read', username: 'demolab_reader', password: line.slice(line.indexOf('=') + 1) });
      status = 'seeded';
    }
  }
  fs.mkdirSync(path.dirname(filePath), { recursive: true });
  fs.writeFileSync(filePath, JSON.stringify({ logins: rows }, null, 2));
}

// Step 2: validate rows.
let doc = {};
try { doc = JSON.parse(fs.readFileSync(filePath, 'utf8')); } catch { process.stderr.write('dev-logins.json is not valid JSON; no dev logins loaded.\n'); }
const lines = [];
(Array.isArray(doc.logins) ? doc.logins : []).forEach((row, i) => {
  const tenant = String(row && row.tenantId || '').toLowerCase();
  const kind = String(row && row.kind || '').toLowerCase();
  const scope = String(row && row.scope || '').toLowerCase();
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(tenant)) { process.stderr.write(`dev-logins.json row ${i}: tenantId is not a GUID; skipped.\n`); return; }
  if (!/^[a-z0-9][a-z0-9-]{0,38}$/.test(kind)) { process.stderr.write(`dev-logins.json row ${i}: kind is not valid; skipped.\n`); return; }
  if (!/^[a-z0-9][a-z0-9.-]{0,39}$/.test(scope)) { process.stderr.write(`dev-logins.json row ${i}: scope is not valid; skipped.\n`); return; }
  let cred;
  if (row.username && row.password) cred = { username: String(row.username), password: String(row.password) };
  else if (row.apiKey) cred = { apiKey: String(row.apiKey) };
  else { process.stderr.write(`dev-logins.json row ${i}: needs username and password, or apiKey; skipped.\n`); return; }
  lines.push(`Secrets__Development__credentials/${tenant}/${kind}/${scope}=${JSON.stringify(cred)}`);
});

// Step 3: output.
process.stdout.write(`STATUS ${status}\n${lines.join('\n')}${lines.length ? '\n' : ''}`);
