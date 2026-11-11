/**
 * File: syntax-contrast.mjs
 * Measures WCAG 2.x contrast of every --color-syn-* token against the code backgrounds, per theme,
 * by parsing frontend/design-tokens/tokens.css (the single source), so the numbers always match what ships.
 * Usage: node scripts/syntax-contrast.mjs   (exits 1 if any pair is under 4.5:1)
 * Steps: read tokens.css; split into the light block and the dark block; resolve each token to hex;
 * compute relative luminance and the ratio for each syntax token on bg, surface and surface-2.
 */
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const css = readFileSync(join(dirname(fileURLToPath(import.meta.url)), '../../design-tokens/tokens.css'), 'utf8').split('\r\n').join('\n');
/** Returns the declarations of the first block whose selector list matches. */
function block(sel) {
  const i = css.indexOf(sel);
  const s = css.indexOf('{', i);
  return css.slice(s + 1, css.indexOf('}', s));
}
const themes = { light: block(':root,\n[data-theme="light"]'), dark: block(':root[data-theme="dark"],\n[data-theme="dark"]') };
/** Relative luminance of a #RRGGBB colour. */
function lum(hex) {
  const c = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
}
/** Contrast ratio of two colours. */
const ratio = (a, b) => { const [x, y] = [lum(a), lum(b)].sort((p, q) => q - p); return (x + 0.05) / (y + 0.05); };
let fail = false;
for (const [name, body] of Object.entries(themes)) {
  const get = (t) => body.match(new RegExp('--color-' + t + '[:] *(#[0-9A-Fa-f]{6})'))?.[1];
  const bgs = ['bg', 'surface', 'surface-2'];
  console.log(`\n${name}  (backgrounds: ${bgs.map((b) => `${b} ${get(b)}`).join(', ')})`);
  for (const t of ['syn-key', 'syn-string', 'syn-number', 'syn-boolean', 'syn-null', 'syn-punct', 'syn-keyword', 'syn-comment']) {
    const fg = get(t);
    const rs = bgs.map((b) => ratio(fg, get(b)));
    if (Math.min(...rs) < 4.5) fail = true;
    console.log(`  ${t.padEnd(12)} ${fg}  ${bgs.map((b, i) => `${b} ${rs[i].toFixed(2)}`).join('  ')}  min ${Math.min(...rs).toFixed(2)}`);
  }
}
process.exit(fail ? 1 : 0);
