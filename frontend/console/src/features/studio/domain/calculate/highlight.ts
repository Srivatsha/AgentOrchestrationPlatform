// File: highlight.ts
// Token colouring and error ranges for the "Values to calculate" editor. It reuses the shared code-viewer vocabulary (token kinds and their design-token classes, so no colour is
// written here) and is deliberately forgiving: it colours text that does not parse yet, because it runs on every keystroke, and keeps every character so the coloured overlay
// lines up with the text area under it. Pure functions; the engine (engine.ts) decides what is an error, this only decides what to colour and what to underline.

import { createRuleTokenizer, wordList } from '@/shared/ui/code/ruleTokenizer';
import type { Token, TokenKind } from '@/shared/ui/code/tokens';

/** Colours one physical line of a Calculate step (the name before = is a key, {{bindings}} are one unit, words and numbers as in the grammar). */
const tokenizeLine = createRuleTokenizer([
  { kind: 'keyword', pattern: /\{\{[^}\n]*\}\}/ },
  { kind: 'key', pattern: /^[ \t]*[A-Za-z_]\w*(?=[ \t]*=(?![=>]))/ },
  { kind: 'string', pattern: /"(?:[^"\\\n]|\\.)*"?/ },
  { kind: 'number', pattern: /\d+(?:\.\d+)?/ },
  { kind: 'boolean', pattern: wordList(['true', 'false']) },
  { kind: 'keyword', pattern: wordList(['and', 'or', 'not']) },
  { kind: 'key', pattern: /\b[A-Za-z_]\w*(?=[ \t]*\()/ },
  { kind: 'punct', pattern: /[=+\-*/<>!&|?:,.()[\]]+/ },
]);

/** One run of text with its colour kind and whether it is under an error. */
export interface Segment {
  readonly kind: TokenKind;
  readonly text: string;
  readonly error: boolean;
}

/**
 * Splits one line into coloured runs, marking the run an error points at.
 * @param line The physical line (no line break).
 * @param errorColumn The 1-based column the line's error points at, or null for no error.
 * @returns The runs; their text concatenates to the line.
 * @remarks Steps: colour the line; when there is an error, work out the range to underline (the word, text or {{binding}} that starts at the column, at least one character, and the last character when the column is past the end of the line); cut the runs at the range edges and mark the inside.
 */
export function lineSegments(line: string, errorColumn: number | null): Segment[] {
  const tokens: readonly Token[] = tokenizeLine(line);
  if (errorColumn === null || line.length === 0) return tokens.map((t) => ({ kind: t.kind, text: t.text, error: false }));
  let start = Math.min(Math.max(errorColumn - 1, 0), line.length - 1);
  if (line[start] === ' ' || line[start] === '\t') {
    // Point at the next visible character when the column lands on a space.
    const next = line.slice(start).search(/\S/);
    if (next > 0) start += next;
  }
  const word = /^(?:\{\{[^}\n]*\}\}|"(?:[^"\\\n]|\\.)*"?|[A-Za-z0-9_]+|\S)/.exec(line.slice(start));
  const end = start + Math.max(word ? word[0].length : 1, 1);
  const out: Segment[] = [];
  let offset = 0;
  for (const token of tokens) {
    const tokenStart = offset;
    const tokenEnd = offset + token.text.length;
    offset = tokenEnd;
    const cuts = [tokenStart, tokenEnd];
    if (start > tokenStart && start < tokenEnd) cuts.push(start);
    if (end > tokenStart && end < tokenEnd) cuts.push(end);
    cuts.sort((a, b) => a - b);
    for (let i = 0; i + 1 < cuts.length; i++) {
      const a = cuts[i]!;
      const b = cuts[i + 1]!;
      if (b > a) out.push({ kind: token.kind, text: line.slice(a, b), error: a >= start && b <= Math.max(end, start + 1) });
    }
  }
  return out;
}
