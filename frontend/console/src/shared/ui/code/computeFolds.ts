/**
 * File: computeFolds.ts
 * Works out which lines of a tokenized JSON document can be collapsed. A line can fold when its last
 * significant token opens an object or array and the matching closer sits on a later line; folding hides
 * the lines between and shows the closer on the opening line.
 */
import type { Token } from './tokens';

/**
 * Finds foldable ranges.
 * @param lines The tokens of each line (from `splitTokensIntoLines`).
 * @returns A map from the opening line's index to the index of the line holding its matching closer.
 * @remarks
 * Steps:
 * 1. Walk every punctuation token in order, keeping a stack of open brackets.
 * 2. Push the line index for an opener only if it is the last significant token on its line (otherwise push -1,
 *    so closers still pair correctly but that bracket is not foldable).
 * 3. On a closer, pop; if the opener was foldable and the closer is on a later line, record the pair.
 */
export function computeFolds(lines: readonly (readonly Token[])[]): Map<number, number> {
  const folds = new Map<number, number>();
  const stack: number[] = [];
  lines.forEach((line, lineIndex) => {
    const significant = line.filter((t) => !(t.kind === 'plain' && t.text.trim() === ''));
    const last = significant[significant.length - 1];
    for (const t of line) {
      if (t.kind !== 'punct') continue;
      if (t.text === '{' || t.text === '[') {
        stack.push(t === last ? lineIndex : -1);
      } else if (t.text === '}' || t.text === ']') {
        const opener = stack.pop();
        if (opener !== undefined && opener >= 0 && opener < lineIndex) folds.set(opener, lineIndex);
      }
    }
  });
  return folds;
}
