#!/usr/bin/env node
// Serves the .claude folder read-only on http://127.0.0.1:<port> so the agent dashboard runs in Live mode:
// served over http://, the page re-reads the ledger, roster, build queue and test guide every 60 seconds instead
// of showing the snapshot embedded at regeneration time. Node built-ins only, no third-party package.
//
// Usage:
//   node .claude/tools/serve-dashboard.js [port]      (default 8890; never use the owner's ports 5000, 5173-5180, 8443)
// Then open http://127.0.0.1:8890/ (redirects to dashboard-v2.html; dashboard.html is next to it).
'use strict';

const http = require('http');
const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..');
const PORT = Number(process.argv[2] || 8890);
const TYPES = { '.html': 'text/html; charset=utf-8', '.json': 'application/json; charset=utf-8', '.md': 'text/markdown; charset=utf-8', '.jsonl': 'text/plain; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.svg': 'image/svg+xml', '.png': 'image/png', '.xml': 'application/xml; charset=utf-8', '.drawio': 'application/xml; charset=utf-8' };

/**
 * Answers one GET request with a file from the .claude folder.
 * Steps:
 * 1. Refuse anything but GET and HEAD.
 * 2. Redirect "/" to the dashboard page.
 * 3. Resolve the decoded path under ROOT and refuse anything that escapes it.
 * 4. Stream the file with a no-store cache header, or answer 404.
 * @param {http.IncomingMessage} req The request.
 * @param {http.ServerResponse} res The response.
 */
function handle(req, res) {
  if (req.method !== 'GET' && req.method !== 'HEAD') { res.writeHead(405); res.end(); return; }
  const urlPath = decodeURIComponent((req.url || '/').split('?')[0]);
  if (urlPath === '/') { res.writeHead(302, { Location: '/skills/build-agent-dashboard/dashboard-v2.html' }); res.end(); return; }
  const file = path.resolve(ROOT, '.' + urlPath);
  if (file !== ROOT && !file.startsWith(ROOT + path.sep)) { res.writeHead(403); res.end(); return; }
  fs.stat(file, (err, st) => {
    if (err || !st.isFile()) { res.writeHead(404); res.end(); return; }
    res.writeHead(200, { 'Content-Type': TYPES[path.extname(file).toLowerCase()] || 'application/octet-stream', 'Cache-Control': 'no-store' });
    if (req.method === 'HEAD') { res.end(); return; }
    fs.createReadStream(file).pipe(res);
  });
}

http.createServer(handle).listen(PORT, '127.0.0.1', () => {
  process.stdout.write(`Dashboard (live): http://127.0.0.1:${PORT}/\n`);
});
