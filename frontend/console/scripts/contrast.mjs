/**
 * File: contrast.mjs
 * Measures WCAG 2.x contrast for every text/background pair the Console paints, in light and dark, by
 * parsing frontend/design-tokens/tokens.css (the single source), so the numbers always match what ships.
 * Text pairs need 4.5:1 (AA); non-text graphics (brand mark, focus rings) need 3:1.
 * Also checks that the prefers-color-scheme dark block declares exactly the same values as the
 * explicit [data-theme="dark"] block (they are maintained by hand and must not drift).
 * Usage: node scripts/contrast.mjs   (exits 1 if any pair is under its minimum or the dark blocks differ)
 * Steps: read tokens.css; split into the light, media-dark and explicit-dark blocks; resolve each token
 * (header tokens come from :root, they are not overridden in dark); evaluate every pair; print a table.
 */
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const css = readFileSync(join(dirname(fileURLToPath(import.meta.url)), '../../design-tokens/tokens.css'), 'utf8').split('\r\n').join('\n');
/** Returns the declarations of the block that follows the first occurrence of a selector text. */
function block(sel) {
  const s = css.indexOf('{', css.indexOf(sel));
  return css.slice(s + 1, css.indexOf('}', s));
}
/** Parses `--name: #RRGGBB;` declarations into a map. */
function vars(body) {
  const m = {};
  for (const x of body.matchAll(/--([a-z0-9-]+):\s*(#[0-9A-Fa-f]{6})\s*;/g)) m[x[1].replace(/^color-/, "")] = x[2].toUpperCase();
  return m;
}
const light = vars(block(':root,\n[data-theme="light"]'));
const dark = { ...light, ...vars(block(':root[data-theme="dark"],\n[data-theme="dark"]')) };
const media = { ...light, ...vars(block('  :root:not([data-theme="light"])')) };
/** Relative luminance of a #RRGGBB colour. */
function lum(hex) {
  const c = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
}
/** Contrast ratio of two colours. */
const ratio = (a, b) => { const [x, y] = [lum(a), lum(b)].sort((p, q) => q - p); return (x + 0.05) / (y + 0.05); };

const SURF = ['bg', 'surface', 'surface-2', 'surface-raised', 'code-bg'];
const SYN = ['syn-key', 'syn-string', 'syn-number', 'syn-boolean', 'syn-null', 'syn-punct', 'syn-keyword', 'syn-comment'];
/** [foreground token, background token, minimum ratio, what it is]. */
const pairs = [];
for (const b of SURF) for (const f of ['ink', 'ink-soft', 'ink-muted']) pairs.push([f, b, 4.5, 'text']);
pairs.push(['ink', 'accent-wash', 4.5, 'text on selected nav fill'], ['ink-soft', 'accent-wash', 4.5, 'text']);
pairs.push(['accent-ink', 'accent', 4.5, 'primary button label']);
// Tabs (build-console-polish): the selected page tab is accent-ink on accent (and on accent-hover when hovered); unselected tabs sit on the surface-2 track and fill with surface on hover.
pairs.push(['accent-ink', 'accent-hover', 4.5, 'selected page tab, hovered'], ['ink-soft', 'surface-2', 4.5, 'unselected page tab on its track'], ['ink', 'surface', 4.5, 'hovered page tab / selected section tab']);
for (const b of ['bg', 'surface', 'surface-2', 'accent-tint']) pairs.push(['accent', b, 4.5, 'accent as link / small text']);
for (const b of ['bg', 'surface', 'surface-2', 'accent-tint', 'accent-wash']) pairs.push(['accent-text', b, 4.5, 'accent text, active tab, selected nav']);
for (const s of ['flow-no', 'flow-loop', 'human']) for (const b of ['bg', 'surface', 'surface-2']) pairs.push([s, b, 4.5, `canvas ${s} label on surface`]);
for (const s of ['success', 'danger', 'warning', 'info']) {
  pairs.push([s, `${s}-tint`, 4.5, `${s} status pill`]);
  for (const b of ['bg', 'surface', 'surface-2']) pairs.push([s, b, 4.5, `${s} text on surface`]);
}
// build-console-polish: form-control edges (WCAG 1.4.11 non-text, 3:1), the section strip, and the disabled look.
for (const b of ['bg', 'surface', 'surface-2', 'section-head']) pairs.push(['control-border', b, 3, 'control border (input, secondary button, checkbox edge)']);
for (const f of ['ink', 'ink-soft', 'ink-muted']) pairs.push([f, 'section-head', 4.5, 'text on a section header strip']);
pairs.push(['disabled-ink', 'disabled-bg', 3, 'disabled label (exempt from AA, kept legible)'], ['ink-muted', 'disabled-bg', 3, 'helper text beside a disabled control']);
pairs.push(['ink', 'accent-tint', 4.5, 'text on accent tint'], ['ink', 'danger-tint', 4.5, 'text in danger alert'], ['ink', 'warning-tint', 4.5, 'text in warning alert'], ['ink', 'success-tint', 4.5, 'text in success alert']);
for (const b of ['header-bg', 'header-hover', 'header-active']) pairs.push(['header-ink', b, 4.5, 'header ink on the band']);
pairs.push(['header-badge-ink', 'header-badge-bg', 4.5, 'environment badge on the band'], ['header-badge-prod-ink', 'header-badge-prod-bg', 4.5, 'production badge and alert on the band']);
for (const f of SYN) for (const b of ['code-bg', 'bg', 'surface', 'surface-2']) pairs.push([f, b, 4.5, 'syntax']);
pairs.push(['ink', 'info-tint', 4.5, 'text in info alert'], ['human', 'human-tint', 3, 'approval step stroke (graphic)'], ['ink', 'human-tint', 4.5, 'approval step label']);
pairs.push(['table-head-ink', 'table-head', 4.5, 'table header text on its band'], ['table-head-muted', 'table-head', 4.5, 'muted text on the header band']);
pairs.push(['header-mark', 'header-bg', 3, 'brand mark (graphic)'], ['header-focus', 'header-bg', 3, 'focus ring on the band (graphic)'], ['header-rule', 'header-bg', 1.5, 'gold rule, decorative (informational)']);
for (const b of ['bg', 'surface', 'surface-2']) pairs.push(['accent', b, 3, 'focus ring / selected indicator (graphic)']);

// Persona matrix (owner, 2026-11-25): grant badge, muted dot, chips, group header, row/column hover fill.
pairs.push(['ink', 'group-head', 4.5, 'group header text on its tint'], ['ink-soft', 'surface-2', 4.5, 'Tenant chip'], ['ink', 'row-hover', 4.5, 'row text on hover fill'], ['ink-muted', 'row-hover', 4.5, 'muted text on hover fill']);
for (const b of ['surface', 'surface-2', 'row-hover']) pairs.push(['ink-muted', b, 3, 'muted "no permission" dot (graphic)']);
for (const b of ['surface', 'surface-2']) pairs.push(['control-border', b, 3, 'checkbox edge']);

let fail = false;
for (const [name, t] of [['light', light], ['dark', dark]]) {
  console.log(`\n${name}`);
  for (const [f, b, min, what] of pairs) {
    const r = ratio(t[f], t[b]);
    const ok = r >= min;
    if (!ok) fail = true;
    console.log(`  ${ok ? 'pass' : 'FAIL'}  ${r.toFixed(2).padStart(5)} (min ${min})  ${f} ${t[f]} on ${b} ${t[b]}  [${what}]`);
  }
}
const drift = Object.keys({ ...dark, ...media }).filter((k) => dark[k] !== media[k]);
console.log(`\nprefers-color-scheme dark block vs explicit dark block: ${drift.length ? 'DIFFER in ' + drift.join(', ') : 'identical'}`);
if (drift.length) fail = true;
process.exit(fail ? 1 : 0);
