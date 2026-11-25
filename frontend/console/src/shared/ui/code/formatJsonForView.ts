/**
 * File: formatJsonForView.ts
 * Builds the display text of the shared JSON viewer from valid JSON text. On top of the whitespace-only
 * pretty-printing of `reindentJson` it can:
 * - decode string values that are themselves JSON objects or arrays (trimmed text starting with `{` or `[` that parses),
 *   recursively, bounded by `MAX_DECODE_DEPTH` and `MAX_DECODE_CHARS`; the decoded value is shown inline, preceded by a
 *   `DECODED_MARK` character that the viewer paints as a small "decoded" chip. Invalid or oversized strings stay as text.
 * - fold long arrays: after `arrayLimit` items a `MORE_MARK` line stands for the rest (the viewer paints it as a
 *   clickable "N more" line); arrays whose ordinal is in `expanded` show everything.
 * Numbers, key order and strings are copied through from the source tokens, so nothing is rewritten. The result is a
 * display text, not valid JSON (decoded values replace strings); the viewer's "Show as stored" goes back to the original text.
 */
import { tokenizeJson } from './tokenizeJson';
import type { Token } from './tokens';

/** Private-use character placed before a value that was decoded from a string. */
export const DECODED_MARK = '';
/** Private-use character that stands for the hidden rest of a folded array on its own line. */
export const MORE_MARK = '';

/** Strings nested deeper than this are left as text. */
export const MAX_DECODE_DEPTH = 4;
/** Strings longer than this many characters are left as text. */
export const MAX_DECODE_CHARS = 200_000;
/** Items an array shows before it folds. */
export const DEFAULT_ARRAY_LIMIT = 20;

/** One folded array. */
export interface MoreMarker {
  /** Order of the array in the document (counting every array); the key for expanding it. */
  readonly ordinal: number;
  /** Items hidden. */
  readonly remaining: number;
}

/** Options of {@link formatJsonForView}. */
export interface FormatOptions {
  /** Decode strings that hold JSON. */
  readonly decode: boolean;
  /** Items shown before an array folds. */
  readonly arrayLimit: number;
  /** Ordinals of arrays the user expanded. */
  readonly expanded: ReadonlySet<number>;
}

/** The formatted display text and what was done to get it. */
export interface FormattedJson {
  /** Display text. */
  readonly text: string;
  /** Strings decoded into nested JSON. */
  readonly decodedCount: number;
  /** Folded arrays, in document order (the Nth `MORE_MARK` in `text` is `more[N]`). */
  readonly more: readonly MoreMarker[];
}

/** Shared state of one formatting pass. */
interface Ctx {
  readonly opts: FormatOptions;
  decodedCount: number;
  arrayOrdinal: number;
  readonly more: MoreMarker[];
}

/** A cursor over the meaningful (non-whitespace) tokens. */
class Cursor {
  private i = 0;
  private readonly tokens: readonly Token[];
  constructor(tokens: readonly Token[]) {
    this.tokens = tokens;
  }
  /** The next token without consuming it. */
  peek(): Token | undefined {
    return this.tokens[this.i];
  }
  /** Consumes and returns the next token. */
  next(): Token | undefined {
    return this.tokens[this.i++];
  }
}

/** Tokens without whitespace-only runs. */
function meaningful(text: string): Token[] {
  return tokenizeJson(text).filter((t) => !(t.kind === 'plain' && t.text.trim() === ''));
}

/**
 * Formats valid JSON text for display.
 * @param text A document that has passed `JSON.parse`.
 * @param opts Decode, fold and expansion choices.
 * @returns The display text, the number of decoded strings and the folded arrays.
 * @remarks
 * Steps:
 * 1. Tokenize the text and walk it as a tree (objects, arrays, scalars), writing two-space indentation.
 * 2. For a string value, when `decode` is on, try `tryDecode`; a success is written inline after a decoded mark.
 * 3. For an array longer than `arrayLimit` that is not expanded, write the first items and a more mark line.
 */
export function formatJsonForView(text: string, opts: FormatOptions): FormattedJson {
  const ctx: Ctx = { opts, decodedCount: 0, arrayOrdinal: 0, more: [] };
  const out = writeValue(new Cursor(meaningful(text)), 0, 0, ctx);
  return { text: out, decodedCount: ctx.decodedCount, more: ctx.more };
}

/** The indentation of a depth. */
function pad(depth: number): string {
  return '  '.repeat(depth);
}

/**
 * Writes one value at a depth.
 * @param c The cursor.
 * @param depth Indent depth of the line the value starts on.
 * @param decodeDepth How many string decodes deep this value is.
 * @param ctx The pass state.
 * @returns The value's text (multi-line for containers).
 */
function writeValue(c: Cursor, depth: number, decodeDepth: number, ctx: Ctx): string {
  const t = c.next();
  if (!t) return '';
  if (t.kind === 'punct' && (t.text === '{' || t.text === '[')) return writeContainer(c, t.text, depth, decodeDepth, ctx);
  if (t.kind === 'string' && ctx.opts.decode && decodeDepth < MAX_DECODE_DEPTH) {
    const decoded = tryDecode(t.text, depth, decodeDepth, ctx);
    if (decoded !== null) return decoded;
  }
  return t.text;
}

/**
 * Writes an object or array.
 * @param c The cursor, just after the opening bracket.
 * @param open `{` or `[`.
 * @param depth Indent depth.
 * @param decodeDepth String decode depth.
 * @param ctx The pass state.
 * @returns The container text.
 */
function writeContainer(c: Cursor, open: string, depth: number, decodeDepth: number, ctx: Ctx): string {
  const isArray = open === '[';
  const ordinal = isArray ? ctx.arrayOrdinal++ : -1;
  const items: string[] = [];
  for (;;) {
    const p = c.peek();
    if (!p) break;
    if (p.kind === 'punct' && (p.text === '}' || p.text === ']')) {
      c.next();
      break;
    }
    if (p.kind === 'punct' && p.text === ',') {
      c.next();
      continue;
    }
    if (isArray) {
      items.push(writeValue(c, depth + 1, decodeDepth, ctx));
    } else {
      const key = c.next()!.text;
      const colon = c.peek();
      if (colon && colon.kind === 'punct' && colon.text === ':') c.next();
      items.push(`${key}: ${writeValue(c, depth + 1, decodeDepth, ctx)}`);
    }
  }
  const close = isArray ? ']' : '}';
  if (items.length === 0) return open + close;
  const folded = isArray && items.length > ctx.opts.arrayLimit && !ctx.opts.expanded.has(ordinal);
  const shown = folded ? items.slice(0, ctx.opts.arrayLimit) : items;
  if (folded) ctx.more.push({ ordinal, remaining: items.length - shown.length });
  const inner = pad(depth + 1);
  return `${open}\n${inner}${shown.join(`,\n${inner}`)}${folded ? `,\n${inner}${MORE_MARK}` : ''}\n${pad(depth)}${close}`;
}

/**
 * Tries to read a string token as nested JSON.
 * @param tokenText The string token with its quotes.
 * @param depth Indent depth to write at.
 * @param decodeDepth Current decode depth.
 * @param ctx The pass state.
 * @returns The decoded value text with the decoded mark, or null when the string is not a JSON object or array.
 */
function tryDecode(tokenText: string, depth: number, decodeDepth: number, ctx: Ctx): string | null {
  let inner: unknown;
  try {
    inner = JSON.parse(tokenText);
  } catch {
    return null;
  }
  if (typeof inner !== 'string' || inner.length > MAX_DECODE_CHARS) return null;
  const trimmed = inner.trim();
  if (!(trimmed.startsWith('{') || trimmed.startsWith('['))) return null;
  try {
    const parsed: unknown = JSON.parse(trimmed);
    if (parsed === null || typeof parsed !== 'object') return null;
  } catch {
    return null;
  }
  ctx.decodedCount++;
  return DECODED_MARK + writeValue(new Cursor(meaningful(trimmed)), depth, decodeDepth + 1, ctx);
}
