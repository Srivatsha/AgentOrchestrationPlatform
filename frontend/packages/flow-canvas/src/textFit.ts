// File: textFit.ts
// Fits a piece of text into a box of known width: it breaks the text into at most N lines and cuts the last
// line with an ellipsis, so a long name never spills out of its node. The browser cannot be asked how wide a
// string is while the canvas is being laid out (and jsdom cannot at all), so widths are ESTIMATED from a
// per-character width; the estimate is deliberately a little generous, and the full text always stays available
// to the host for a tooltip and the screen-reader name.
//
// Pure geometry on strings: no React, no DOM.

/** Estimated width of one character at the node title size (14px), in canvas units. */
export const TITLE_CHAR_WIDTH = 7.2;
/** Estimated width of one character at the small text size (12px), in canvas units. */
export const SMALL_CHAR_WIDTH = 6.6;

/** The result of fitting text: the lines to draw, and whether anything was cut. */
export interface FittedText {
  /** The lines to draw, in order (never more than `maxLines`). */
  readonly lines: readonly string[];
  /** True when the text did not fit and the last line ends with an ellipsis. */
  readonly truncated: boolean;
}

/** The widest line the box allows, per line. A number applies to every line; an array gives each line its own width (a diamond is narrower at its top). */
export type LineWidths = number | readonly number[];

/** The width allowed for line `index`. */
function widthOf(widths: LineWidths, index: number): number {
  return typeof widths === 'number' ? widths : (widths[Math.min(index, widths.length - 1)] ?? 0);
}

/** How many characters fit in `width` at `charWidth` (at least 2, so a cut word always keeps a letter and the ellipsis). */
function capacity(width: number, charWidth: number): number {
  return Math.max(2, Math.floor(width / charWidth));
}

/**
 * Breaks text into lines that fit, with an ellipsis when it does not all fit.
 * @param text The text to fit.
 * @param maxLines The most lines allowed (at least 1).
 * @param widths The widest each line may be, in canvas units (one number, or one per line).
 * @param charWidth Estimated width of one character, in canvas units.
 * @returns The lines and whether the text was cut.
 * @remarks
 * Steps:
 * 1. Fill lines greedily with whole words; a word longer than its line is split across lines.
 * 2. If that needs no more than `maxLines` lines, those are the lines.
 * 3. Otherwise keep the first `maxLines` lines and cut the last one so that it, plus an ellipsis, fits its width.
 */
export function fitLines(text: string, maxLines: number, widths: LineWidths, charWidth: number): FittedText {
  const limitLines = Math.max(1, maxLines);
  const words = text.trim().split(/\s+/).filter((w) => w.length > 0);
  const lines: string[] = [];
  let current = '';
  for (let word of words) {
    for (;;) {
      const cap = capacity(widthOf(widths, lines.length), charWidth);
      const candidate = current === '' ? word : `${current} ${word}`;
      if (candidate.length <= cap) {
        current = candidate;
        break;
      }
      if (current !== '') {
        lines.push(current);
        current = '';
        continue;
      }
      // A single word wider than an empty line: split it.
      lines.push(word.slice(0, cap));
      word = word.slice(cap);
      if (word === '') break;
    }
    if (lines.length > limitLines) break;
  }
  if (current !== '') lines.push(current);
  if (lines.length <= limitLines) return { lines: lines.length > 0 ? lines : [''], truncated: false };
  const kept = lines.slice(0, limitLines);
  const last = limitLines - 1;
  const cap = capacity(widthOf(widths, last), charWidth);
  const body = kept[last].length >= cap ? kept[last].slice(0, cap - 1) : kept[last];
  kept[last] = `${body.trimEnd()}…`;
  return { lines: kept, truncated: true };
}

/**
 * The estimated width of a drawn line, in canvas units.
 * @param line One line of text.
 * @param charWidth Estimated width of one character.
 * @returns The width.
 */
export function estimateWidth(line: string, charWidth: number): number {
  return line.length * charWidth;
}
