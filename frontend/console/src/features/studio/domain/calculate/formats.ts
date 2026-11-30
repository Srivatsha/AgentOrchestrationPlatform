// File: formats.ts
// The fixed allow-list of ToString formats, the suggestion search and the text helpers of the Calculate engine (TypeScript port of TextFormats.cs and Suggestions.cs).
// No locale and no format string is ever passed through to the platform: the numeric format is parsed by hand and applied to the exact decimal.

import { decToString, makeDec, roundDec, absDec, sign, type Dec } from './decimal';

/** A parsed numeric format. */
export interface NumericFormat {
  readonly grouping: boolean;
  readonly minInt: number;
  readonly minFrac: number;
  readonly maxFrac: number;
}

/** The one allowed date format. */
export const DATE_FORMAT = 'yyyy-MM-dd';

/**
 * Classifies a ToString format string.
 * @param format The format.
 * @returns { isDate } for the date format, { numeric } for a numeric one, or null when the format is not on the allow-list.
 * @remarks Steps: yyyy-MM-dd is the date format; otherwise 1 to 32 characters of 0 # . , with at most one point; the integer digits read #* 0* with no leading, trailing or doubled comma; the fraction (when a point exists, 1 to 10 characters, no comma) reads 0* #*; at least one digit placeholder overall.
 */
export function parseFormat(format: string): { isDate: boolean; numeric: NumericFormat | null } | null {
  if (format === DATE_FORMAT) return { isDate: true, numeric: null };
  if (format.length === 0 || format.length > 32 || /[^0#.,]/.test(format)) return null;
  const point = format.indexOf('.');
  if (point >= 0 && format.indexOf('.', point + 1) >= 0) return null;
  const integerPart = point < 0 ? format : format.slice(0, point);
  const fractionPart = point < 0 ? '' : format.slice(point + 1);
  if (point >= 0 && (fractionPart.length === 0 || fractionPart.length > 10 || fractionPart.includes(','))) return null;
  if (integerPart.length > 0 && (integerPart[0] === ',' || integerPart[integerPart.length - 1] === ',' || integerPart.includes(',,'))) return null;
  const digits = integerPart.replace(/,/g, '');
  const firstZero = digits.indexOf('0');
  if (firstZero >= 0 && digits.slice(firstZero).includes('#')) return null;
  const zeroEnd = fractionPart.replace(/#+$/, '');
  if (zeroEnd.includes('#') || fractionPart.replace(/^0+/, '').includes('0')) return null;
  if (digits.length + fractionPart.length === 0) return null;
  return {
    isDate: false,
    numeric: {
      grouping: integerPart.includes(','),
      minInt: (digits.match(/0/g) ?? []).length,
      minFrac: (fractionPart.match(/0/g) ?? []).length,
      maxFrac: fractionPart.length,
    },
  };
}

/**
 * Formats a number with a parsed numeric format.
 * @param value The number.
 * @param f The parsed format.
 * @returns The text.
 * @remarks Steps: round half away from zero to the most fraction digits; split the magnitude's canonical text at the point; an integer of 0 becomes empty, then pad left with zeros to the least integer digits; group in threes when asked; pad the fraction right with zeros to the least fraction digits; a leading minus only when the rounded value is below zero.
 */
export function formatNumber(value: Dec, f: NumericFormat): string {
  const rounded = roundDec(value, f.maxFrac);
  const canonicalText = decToString(absDec(rounded));
  const point = canonicalText.indexOf('.');
  let integer = point < 0 ? canonicalText : canonicalText.slice(0, point);
  let fraction = point < 0 ? '' : canonicalText.slice(point + 1);
  if (integer === '0') integer = '';
  integer = integer.padStart(f.minInt, '0');
  if (f.grouping && integer.length > 3) {
    let grouped = '';
    for (let i = 0; i < integer.length; i++) {
      if (i > 0 && (integer.length - i) % 3 === 0) grouped += ',';
      grouped += integer[i];
    }
    integer = grouped;
  }
  fraction = fraction.padEnd(f.minFrac, '0');
  return (sign(rounded) < 0 ? '-' : '') + integer + (fraction.length > 0 ? '.' + fraction : '');
}

/** Upper-cases only ASCII letters a to z (no locale). */
export function toUpperAscii(text: string): string {
  return text.replace(/[a-z]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 32));
}

/** Lower-cases only ASCII letters A to Z (no locale). */
export function toLowerAscii(text: string): string {
  return text.replace(/[A-Z]/g, (c) => String.fromCharCode(c.charCodeAt(0) + 32));
}

/** True for the code of a space, tab, carriage return or line feed. */
function isAsciiBlank(code: number): boolean {
  return code === 0x20 || code === 0x09 || code === 0x0d || code === 0x0a;
}

/** Removes leading and trailing space, tab, carriage return and line feed (and nothing else). */
export function trimAscii(text: string): string {
  let start = 0;
  let end = text.length;
  while (start < end && isAsciiBlank(text.charCodeAt(start))) start++;
  while (end > start && isAsciiBlank(text.charCodeAt(end - 1))) end--;
  return text.slice(start, end);
}

/** One thing an unknown word might have been: the text compared against and the text to show. */
export interface Candidate {
  readonly match: string;
  readonly display: string;
}

/** The Levenshtein distance between two short strings (insert, delete, substitute, each cost 1; no transposition). */
function distance(a: string, b: string): number {
  let previous = Array.from({ length: b.length + 1 }, (_, j) => j);
  let current = new Array<number>(b.length + 1).fill(0);
  for (let i = 1; i <= a.length; i++) {
    current[0] = i;
    for (let j = 1; j <= b.length; j++) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      current[j] = Math.min(previous[j]! + 1, current[j - 1]! + 1, previous[j - 1]! + cost);
    }
    [previous, current] = [current, previous];
  }
  return previous[b.length]!;
}

/**
 * Finds the nearest candidate and words it as a suggestion (GRAMMAR section 11).
 * @param unknown The word the author wrote.
 * @param candidates The candidates in their fixed order.
 * @returns "Did you mean 'x'?" or null when nothing is near enough.
 * @remarks Steps: null for an empty word or one over 64 characters; use at most the first 100 candidates; distance between ASCII-lower-cased texts; accept at most 1 (1 to 4 chars), 2 (5 to 8) or 3 (9+) and strictly less than the word length; the smallest wins, the earliest on a tie.
 */
export function closest(unknown: string, candidates: readonly Candidate[]): string | null {
  if (unknown.length === 0 || unknown.length > 64) return null;
  const allowed = unknown.length <= 4 ? 1 : unknown.length <= 8 ? 2 : 3;
  const word = toLowerAscii(unknown);
  let best: string | null = null;
  let bestDistance = Number.MAX_SAFE_INTEGER;
  for (let i = 0; i < candidates.length && i < 100; i++) {
    const match = candidates[i]!.match;
    if (match.length > 64) continue;
    const d = distance(word, toLowerAscii(match));
    if (d <= allowed && d < unknown.length && d < bestDistance) {
      bestDistance = d;
      best = candidates[i]!.display;
    }
  }
  return best === null ? null : `Did you mean '${best}'?`;
}

// Re-exported so a caller building numbers from rows has one import site.
export { makeDec };
