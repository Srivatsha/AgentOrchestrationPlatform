// File: GridScripts.cs
// The constant page scripts of extract_table (HTML tables, ARIA and div grids, merged cells, virtualized grids, open shadow DOM).
//   * Every script is a compile-time constant: no page text, selector text or caller text is ever interpolated into it. The only inputs are numbers (row limit, cell limit, column limit, scroll mode, settle time).
//   * The scripts run in the page's main world, so their output is untrusted: they bound their own work (columns, cells, rows), and the C# caller bounds it again.
//   * The scripts pierce OPEN shadow roots (a tree walk that enters element.shadowRoot). Closed shadow roots and canvas drawings cannot be seen: the script finds no grid and answers { ok: false }.
//   * A script never returns an error text: any failure inside it answers { ok: false } and the caller reports the plain ACTION_FAILED code (page text never reaches an error, log or span).
//   * Cells that hold a password input or a data-ap-secure element read as '' (also inside grids and shadow DOM).

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>The constant scripts that read a table or grid snapshot and scroll a grid's viewport.</summary>
internal static class GridScripts
{
    /// <summary>Shared prelude: helpers, the deep (shadow-piercing) query and the grid or table root of the target. Declares clean, deepAll, up, root, isTable and shadow.</summary>
    private const string Prelude = """
        const clean = s => (s ?? '').replace(/\s+/g, ' ').trim().slice(0, 1000);
        const GRID = '[role=grid],[role=treegrid],[role=table],.ag-root-wrapper,.ag-root,.k-grid';
        const ROW = '[role=row],tr,.ag-row,.ag-header-row';
        const CELL = '[role=gridcell],[role=cell],[role=columnheader],[role=rowheader],td,th,.ag-cell,.ag-header-cell';
        const SECRET = 'input[type=password],[data-ap-secure]';
        let visits = 0, sawShadow = false;
        const up = e => e.parentElement || (e.parentNode && e.parentNode.host) || null;
        const deepAll = (start, sel) => {
          const out = [];
          const visit = r => {
            if (r.nodeType === 1) { if (r.matches(sel)) out.push(r); if (r.shadowRoot) { sawShadow = true; visit(r.shadowRoot); } }
            const w = document.createTreeWalker(r, NodeFilter.SHOW_ELEMENT);
            for (let e = w.nextNode(); e; e = w.nextNode()) {
              if (++visits > 2000000) throw 0;
              if (e.matches(sel)) out.push(e);
              if (e.shadowRoot) { sawShadow = true; visit(e.shadowRoot); }
            }
          };
          visit(start);
          return out;
        };
        let root = el.tagName === 'TABLE' ? el : null;
        if (!root) { const g = deepAll(el, GRID); root = g.length ? g[0] : (deepAll(el, 'table')[0] || null); }
        if (!root) return { ok: false, has: false };
        const isTable = root.tagName === 'TABLE';
        const shadow = root.getRootNode() !== document;
        """;

    /// <summary>The snapshot body: reads the header and the rows now in the DOM (a real table, or a grid), expands merged cells and answers { ok, kind, shadow, headers, rows: [{ k, c }], stop }; a grid also answers declared (its aria-rowcount, -1 when absent) and headerOffset (header rows seen).</summary>
    private const string SnapshotBody = """
        const lim = (n, d) => (Number.isFinite(n) && n > 0 ? n : d);
        const rowLimit = lim(a.rowLimit, 1001), cellLimit = lim(a.cellLimit, 100000), maxCols = Math.min(lim(a.columnLimit, 200), 200);
        let cut = false;
        const span = (v, max) => { const n = parseInt(v, 10); return Number.isFinite(n) && n >= 1 ? Math.min(n, max) : 1; };
        const texts = new Map();
        const textOf = c => {
          if (!texts.has(c)) {
            const secret = c.matches(SECRET) || !!c.querySelector(SECRET) || (sawShadow && deepAll(c, SECRET).length > 0);
            texts.set(c, secret ? '' : clean(c.innerText));
          }
          return texts.get(c);
        };
        const place = items => {
          let pending = [], section = null;
          const out = [];
          for (let r = 0; r < items.length; r++) {
            const it = items[r];
            if (it.section !== section) { pending = []; section = it.section; }
            const line = [], used = [];
            for (let c = 0; c < pending.length; c++) if (pending[c] && pending[c].left > 0) { line[c] = pending[c].cell; used[c] = true; pending[c].left--; }
            let col = 0;
            for (const cell of it.cells) {
              if (cell.col >= 0) col = cell.col;
              while (col < maxCols && used[col]) col++;
              if (col >= maxCols) { cut = true; continue; }
              let left = cell.rowspan - 1;
              if (cell.rowspan === 0) { left = 0; for (let k = r + 1; k < items.length && items[k].section === section && left < 65534; k++) left++; }
              if (col + cell.colspan > maxCols) cut = true;
              for (let k = 0; k < cell.colspan && col + k < maxCols; k++) { line[col + k] = cell.el; used[col + k] = true; pending[col + k] = left > 0 ? { cell: cell.el, left } : undefined; }
              col += cell.colspan;
            }
            out.push(line);
          }
          return out;
        };
        const textLine = line => Array.from({ length: line.length }, (_, i) => (line[i] ? textOf(line[i]) : ''));
        const emit = (count, lineAt, keyAt) => {
          const rows = []; let cells = 0, stop = '';
          for (let i = 0; i < count; i++) {
            if (rows.length >= rowLimit) { stop = 'rows'; break; }
            const line = lineAt(i);
            if (cells + line.length > cellLimit) { stop = 'cells'; break; }
            const c = textLine(line);
            rows.push({ k: keyAt(i), c });
            cells += c.length;
          }
          return { rows, stop };
        };
        if (isTable) {
          const rows = Array.from(root.rows);
          if (rows.length === 0) return { ok: true, kind: 'table', shadow, headers: [], rows: [], stop: '', cut: false };
          let headerRow = null;
          if (root.tHead && root.tHead.rows.length > 0) headerRow = root.tHead.rows[root.tHead.rows.length - 1];
          else if (rows[0].cells.length > 0 && Array.from(rows[0].cells).every(c => c.tagName === 'TH')) headerRow = rows[0];
          const items = rows.map(r => ({ section: r.parentNode, cells: Array.from(r.cells).map(c => ({ el: c, col: -1, colspan: span(c.colSpan, 1000), rowspan: c.rowSpan === 0 ? 0 : span(c.rowSpan, 65534) })) }));
          const lines = place(items);
          const headers = headerRow ? textLine(lines[rows.indexOf(headerRow)]) : [];
          const body = [];
          for (let i = 0; i < rows.length; i++) {
            const r = rows[i];
            if (r === headerRow || (root.tHead && root.tHead.contains(r)) || (root.tFoot && root.tFoot.contains(r))) continue;
            body.push(i);
          }
          const e = emit(body.length, i => lines[body[i]], () => null);
          return { ok: true, kind: 'table', shadow, headers, rows: e.rows, stop: e.stop, cut };
        }
        const inFoot = r => { for (let p = up(r); p && p !== root; p = up(p)) if (p.tagName === 'TFOOT') return true; return false; };
        const FILTERROW = '.k-filter-row,.ag-header-row-floating-filter,.ag-header-row-column-group';
        const allRows = deepAll(root, ROW);
        const rowEls = allRows.filter(r => !r.matches(FILTERROW) && !inFoot(r));
        const buckets = new Map(rowEls.map(r => [r, []]));
        const rowOf = c => { for (let p = up(c); p; p = up(p)) if (p.matches(ROW)) return p; return null; };
        deepAll(root, CELL).forEach(c => { const r = rowOf(c); if (r && buckets.has(r)) buckets.get(r).push(c); });
        const isHdr = c => { const r = c.getAttribute('role'); return r === 'columnheader' || (!r && c.tagName === 'TH' && c.getAttribute('scope') !== 'row') || c.classList.contains('ag-header-cell'); };
        const rank = e => {
          for (let p = e; p && p !== root; p = up(p)) {
            const c = p.getAttribute('class') || '';
            if (c.includes('ag-pinned-left') || c.includes('k-grid-header-locked') || c.includes('k-grid-content-locked')) return 0;
            if (c.includes('ag-pinned-right')) return 2;
          }
          return 1;
        };
        const toCell = c => {
          const ci = parseInt(c.getAttribute('aria-colindex'), 10);
          const native = c.tagName === 'TD' || c.tagName === 'TH';
          return {
            el: c,
            col: Number.isFinite(ci) && ci >= 1 && ci <= 10000 ? ci - 1 : -1,
            colspan: Math.max(native ? span(c.colSpan, 1000) : 1, span(c.getAttribute('aria-colspan'), 1000)),
            rowspan: Math.max(native && c.rowSpan !== 0 ? span(c.rowSpan, 65534) : 1, span(c.getAttribute('aria-rowspan'), 65534)),
          };
        };
        const headerRows = [], bodyRows = [];
        for (const r of rowEls) { const cs = buckets.get(r); if (cs.length === 0) continue; (cs.every(isHdr) ? headerRows : bodyRows).push(r); }
        const lastByRank = {};
        for (const r of headerRows) lastByRank[rank(r)] = r;
        const headerCells = [];
        for (const rk of [0, 1, 2]) if (lastByRank[rk]) buckets.get(lastByRank[rk]).forEach(c => headerCells.push(toCell(c)));
        const groups = [], byKey = new Map();
        for (const r of bodyRows) {
          const key = ((r.getAttribute('aria-rowindex') || r.getAttribute('row-index') || '').trim().slice(0, 64)) || null;
          let g = key !== null ? byKey.get(key) : null;
          if (!g) { g = { key, parts: [] }; groups.push(g); if (key !== null) byKey.set(key, g); }
          g.parts.push({ rank: rank(r), cells: buckets.get(r) });
        }
        if (groups.length > 0 && groups.every(g => g.key !== null && /^-?\d+(\.\d+)?$/.test(g.key))) groups.sort((x, y) => parseFloat(x.key) - parseFloat(y.key));
        if (headerCells.length === 0 && groups.length === 0) return { ok: false, has: false };
        const headers = headerCells.length > 0 ? textLine(place([{ section: null, cells: headerCells }])[0]) : [];
        const lines = place(groups.map(g => { g.parts.sort((p, q) => p.rank - q.rank); return { section: null, cells: g.parts.flatMap(p => p.cells.map(toCell)) }; }));
        const e = emit(groups.length, i => lines[i], i => groups[i].key);
        const dn = parseInt(root.getAttribute('aria-rowcount') || (deepAll(root, '[aria-rowcount]')[0] || root).getAttribute('aria-rowcount'), 10);
        const declared = Number.isFinite(dn) && dn >= 0 ? dn : -1;
        const headerOffset = headerRows.length + allRows.filter(r => r.matches(FILTERROW)).length;
        return { ok: true, kind: 'grid', shadow, headers, rows: e.rows, stop: e.stop, cut, declared, headerOffset };
        """;

    /// <summary>The scroll body: finds the grid's scroll viewport, scrolls it to the top (mode 0) or down by 60 percent of its height (mode 1), waits for the grid to redraw and answers { has, moved, atEnd }.</summary>
    private const string ScrollBody = """
        if (isTable) return { ok: true, has: false };
        if (Number.isFinite(a.deadline) && Date.now() > a.deadline) return { ok: true, has: false, late: true };
        const scrollable = e => { const o = getComputedStyle(e).overflowY; return (o === 'auto' || o === 'scroll' || o === 'overlay') && e.scrollHeight > e.clientHeight + 1; };
        let sc = deepAll(root, '.ag-body-viewport,.k-grid-content,.k-virtual-scrollable-wrap').find(e => e.scrollHeight > e.clientHeight + 1) || null;
        if (!sc) { let best = null; for (const e of deepAll(root, '*')) if (scrollable(e) && (!best || e.scrollHeight > best.scrollHeight)) best = e; sc = best; }
        if (!sc) for (let p = root; p; p = up(p)) if (p.nodeType === 1 && scrollable(p)) { sc = p; break; }
        if (!sc) return { ok: true, has: false };
        const before = sc.scrollTop;
        if (a.mode === 0) sc.scrollTop = 0; else sc.scrollTop = before + Math.max(1, Math.floor(sc.clientHeight * 0.6));
        await new Promise(r => { let done = false; const fin = () => { if (!done) { done = true; r(); } }; requestAnimationFrame(() => requestAnimationFrame(fin)); setTimeout(fin, 250); });
        await new Promise(r => setTimeout(r, Math.min(Math.max(a.settleMs | 0, 0), 500)));
        return { ok: true, has: true, moved: sc.scrollTop !== before, atEnd: sc.scrollTop + sc.clientHeight >= sc.scrollHeight - 1 };
        """;

    /// <summary>Reads one snapshot of the target's table or grid. Argument: { rowLimit, cellLimit, columnLimit } (numbers). The answer carries cut: true when columns beyond the column limit were dropped.</summary>
    internal const string SnapshotScript = "async (el, a) => { try { " + Prelude + SnapshotBody + " } catch (e) { return { ok: false, has: false }; } }";

    /// <summary>Scrolls the target grid's viewport one step. Argument: { mode, settleMs, deadline } (numbers; mode 0 scrolls to the top, 1 scrolls down; deadline is the epoch milliseconds after which the script, when it only gets to run late because the page was busy, does nothing and does not scroll).</summary>
    internal const string ScrollScript = "async (el, a) => { try { " + Prelude + ScrollBody + " } catch (e) { return { ok: false, has: false }; } }";
}
