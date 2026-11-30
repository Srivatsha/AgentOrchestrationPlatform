// File: exactJson.ts
// A small JSON reader that keeps every number as its exact source text (JSON.parse would turn 12.10 into the float 12.1 and lose digits beyond 15), used where money must
// be shown or calculated exactly: the sample values of the Calculate panel and the results table on the run page. It also converts a parsed value to an engine binding value
// the same way the server's JsonValues.FromJson does (number exact, string is text and never parsed, array of objects is a list of rows, null is a missing value).
// Pure and bounded: nesting is limited to 64 levels, so no input can overflow the call stack; invalid text gives null, never an exception.

import { parseDec } from './decimal';
import { LIMITS, isDigit } from './errors';
import { boolV, numV, textV, type BindingValue, type Row, type Scalar } from './values';

/** A JSON value whose numbers keep their source text. */
export type ExactJson =
  | { readonly kind: 'null' }
  | { readonly kind: 'bool'; readonly value: boolean }
  | { readonly kind: 'number'; readonly raw: string }
  | { readonly kind: 'string'; readonly value: string }
  | { readonly kind: 'array'; readonly items: readonly ExactJson[] }
  | { readonly kind: 'object'; readonly entries: readonly (readonly [string, ExactJson])[] };

const MAX_JSON_DEPTH = 64;

/** The cursor state of one parse. */
class Reader {
  readonly text: string;
  pos = 0;

  /**
   * Creates a reader.
   * @param text The JSON text.
   */
  constructor(text: string) {
    this.text = text;
  }

  /** Skips JSON whitespace. */
  skip(): void {
    while (this.pos < this.text.length && ' \t\r\n'.includes(this.text[this.pos]!)) this.pos++;
  }
}

/**
 * Parses JSON text, keeping numbers as text.
 * @param text The JSON text.
 * @returns The value, or null when the text is not valid JSON (or nests deeper than 64 levels).
 * @remarks Steps: skip whitespace; read one value by recursive descent (depth counted); skip whitespace; the text must then be fully consumed.
 */
export function parseExactJson(text: string): ExactJson | null {
  const r = new Reader(text);
  const value = readValue(r, 0);
  if (value === null) return null;
  r.skip();
  return r.pos === text.length ? value : null;
}

/** Reads one JSON value at the cursor; null on any error. */
function readValue(r: Reader, depth: number): ExactJson | null {
  if (depth > MAX_JSON_DEPTH) return null;
  r.skip();
  const c = r.text[r.pos];
  if (c === '{') return readObject(r, depth);
  if (c === '[') return readArray(r, depth);
  if (c === '"') {
    const s = readString(r);
    return s === null ? null : { kind: 'string', value: s };
  }
  const rest = r.text.slice(r.pos, r.pos + 5);
  if (rest.startsWith('true')) { r.pos += 4; return { kind: 'bool', value: true }; }
  if (rest.startsWith('false')) { r.pos += 5; return { kind: 'bool', value: false }; }
  if (rest.startsWith('null')) { r.pos += 4; return { kind: 'null' }; }
  const raw = readNumber(r);
  return raw === null ? null : { kind: 'number', raw };
}

/**
 * Reads a JSON number at the cursor by hand (linear, no regular expression): an optional minus, 0 or a non-zero digit followed by digits, an optional fraction of 1 or more digits, an optional e/E exponent with an optional sign and 1 or more digits.
 * @param r The reader.
 * @returns The number's exact source text (any length; the number rules of decimal.ts refuse a long one later, as NumberOutOfRange), or null when there is no number here.
 */
function readNumber(r: Reader): string | null {
  const t = r.text;
  const start = r.pos;
  let i = start;
  if (t[i] === '-') i++;
  if (t[i] === '0') i++;
  else if (isDigit(t[i])) while (isDigit(t[i])) i++;
  else return null;
  if (t[i] === '.') {
    i++;
    if (!isDigit(t[i])) return null;
    while (isDigit(t[i])) i++;
  }
  if (t[i] === 'e' || t[i] === 'E') {
    i++;
    if (t[i] === '+' || t[i] === '-') i++;
    if (!isDigit(t[i])) return null;
    while (isDigit(t[i])) i++;
  }
  r.pos = i;
  return t.slice(start, i);
}

/**
 * True when the text holds a lone UTF-16 surrogate (a high one not directly followed by a low one, or a low one not preceded by a high one). JSON.parse-style readers accept such text; the engine cannot hold it.
 * @param text The text.
 * @returns True for a lone surrogate.
 */
export function hasLoneSurrogate(text: string): boolean {
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code >= 0xd800 && code <= 0xdbff) {
      const next = i + 1 < text.length ? text.charCodeAt(i + 1) : 0;
      if (next < 0xdc00 || next > 0xdfff) return true;
      i++;
    } else if (code >= 0xdc00 && code <= 0xdfff) return true;
  }
  return false;
}

/** Reads a JSON string at the opening quote (escapes \" \\ \/ \b \f \n \r \t \uXXXX); null when malformed. */
function readString(r: Reader): string | null {
  r.pos++;
  let out = '';
  for (;;) {
    if (r.pos >= r.text.length) return null;
    const c = r.text[r.pos++]!;
    if (c === '"') return out;
    if (c.charCodeAt(0) < 0x20) return null;
    if (c !== '\\') {
      out += c;
      continue;
    }
    const e = r.text[r.pos++];
    switch (e) {
      case '"': out += '"'; break;
      case '\\': out += '\\'; break;
      case '/': out += '/'; break;
      case 'b': out += '\b'; break;
      case 'f': out += '\f'; break;
      case 'n': out += '\n'; break;
      case 'r': out += '\r'; break;
      case 't': out += '\t'; break;
      case 'u': {
        const hex = r.text.slice(r.pos, r.pos + 4);
        if (!/^[0-9a-fA-F]{4}$/.test(hex)) return null;
        out += String.fromCharCode(parseInt(hex, 16));
        r.pos += 4;
        break;
      }
      default: return null;
    }
  }
}

/** Reads a JSON array at the opening bracket. */
function readArray(r: Reader, depth: number): ExactJson | null {
  r.pos++;
  const items: ExactJson[] = [];
  r.skip();
  if (r.text[r.pos] === ']') { r.pos++; return { kind: 'array', items }; }
  for (;;) {
    const v = readValue(r, depth + 1);
    if (v === null) return null;
    items.push(v);
    r.skip();
    const c = r.text[r.pos++];
    if (c === ',') continue;
    if (c === ']') return { kind: 'array', items };
    return null;
  }
}

/** Reads a JSON object at the opening brace. */
function readObject(r: Reader, depth: number): ExactJson | null {
  r.pos++;
  const entries: (readonly [string, ExactJson])[] = [];
  r.skip();
  if (r.text[r.pos] === '}') { r.pos++; return { kind: 'object', entries }; }
  for (;;) {
    r.skip();
    if (r.text[r.pos] !== '"') return null;
    const key = readString(r);
    if (key === null) return null;
    r.skip();
    if (r.text[r.pos++] !== ':') return null;
    const v = readValue(r, depth + 1);
    if (v === null) return null;
    entries.push([key, v]);
    r.skip();
    const c = r.text[r.pos++];
    if (c === ',') continue;
    if (c === '}') return { kind: 'object', entries };
    return null;
  }
}

/** Converts one JSON scalar to an engine scalar, or a reason code when it cannot be one (the server's JsonValues.Scalar). */
function scalarOf(v: ExactJson): { value: Scalar } | { errorCode: string } {
  switch (v.kind) {
    case 'number': {
      const n = parseDec(v.raw, true);
      return n === null ? { errorCode: 'NumberOutOfRange' } : { value: numV(n) };
    }
    case 'string':
      if (hasLoneSurrogate(v.value)) return { errorCode: 'InvalidText' };
      return v.value.length > LIMITS.maxTextLength ? { errorCode: 'TextTooLong' } : { value: textV(v.value) };
    case 'bool': return { value: boolV(v.value) };
    case 'null': return { errorCode: 'MissingValue' };
    default: return { errorCode: 'TypeMismatch' };
  }
}

/**
 * Converts parsed JSON to an engine binding value, exactly as the server does.
 * @param v The parsed JSON.
 * @returns A number (exact), text, yes/no, or a list of rows (fields that are numbers, strings or booleans; null and nested fields are left out); a failed binding carrying a code otherwise.
 * @remarks Steps: an array becomes a list (over 10,000 rows is ListTooLarge; an element that is not an object is TypeMismatch; a field with a hard error such as NumberOutOfRange or InvalidText (a string or a property name holding a lone surrogate) fails the whole binding, in field order); anything else is one scalar.
 */
export function toBindingValue(v: ExactJson): BindingValue {
  if (v.kind === 'array') {
    if (v.items.length > LIMITS.maxListRows) return { errorCode: 'ListTooLarge' };
    const rows: Row[] = [];
    for (const element of v.items) {
      if (element.kind !== 'object') return { errorCode: 'TypeMismatch' };
      const row = new Map<string, Scalar>();
      for (const [name, field] of element.entries) {
        const cell = scalarOf(field);
        if ('errorCode' in cell) {
          if (cell.errorCode !== 'MissingValue' && cell.errorCode !== 'TypeMismatch') return { errorCode: cell.errorCode };
          continue;
        }
        if (hasLoneSurrogate(name)) return { errorCode: 'InvalidText' };
        row.set(name, cell.value);
      }
      rows.push(row);
    }
    return { value: { t: 'list', rows } };
  }
  const s = scalarOf(v);
  return 'errorCode' in s ? { errorCode: s.errorCode } : { value: s.value };
}

/**
 * The JSON bridge for raw JSON text (the server's JsonValues.FromJson).
 * @param json The raw JSON text of one binding.
 * @returns The binding value; text that is not valid JSON (leading zeros such as 007, trailing text, nesting over 64) is a TypeMismatch binding.
 */
export function jsonTextToBinding(json: string): BindingValue {
  const parsed = parseExactJson(json);
  return parsed === null ? { errorCode: 'TypeMismatch' } : toBindingValue(parsed);
}

/**
 * Turns what a person typed as a sample value into a binding value.
 * @param text The typed text.
 * @returns null when empty (no value, so a line using it fails as missing); a list for JSON starting with [ ; a number for plain digits; true/false as yes/no; JSON text in double quotes as that text; anything else as text.
 * @remarks The text is a value, never parsed as an expression. Steps: trim; empty is null; [ ... ] is parsed with exact numbers (invalid is a TypeMismatch binding); true or false; a plain decimal number; a double-quoted JSON string; else the text as typed.
 */
export function parseSampleValue(text: string): BindingValue | null {
  const t = text.trim();
  if (t === '') return null;
  if (t.startsWith('[')) {
    const json = parseExactJson(t);
    return json === null ? { errorCode: 'TypeMismatch' } : toBindingValue(json);
  }
  if (t === 'true') return { value: boolV(true) };
  if (t === 'false') return { value: boolV(false) };
  if (/^-?\d+(\.\d+)?$/.test(t)) {
    const n = parseDec(t, true);
    return n === null ? { errorCode: 'NumberOutOfRange' } : { value: numV(n) };
  }
  if (t.startsWith('"')) {
    const json = parseExactJson(t);
    if (json !== null && json.kind === 'string') return hasLoneSurrogate(json.value) ? { errorCode: 'InvalidText' } : { value: textV(json.value) };
  }
  return { value: textV(text) };
}

/** One result row of a Calculate step's output, ready to show. */
export interface ResultRow {
  readonly name: string;
  /** The value as text: a number exactly as written in the output, yes/no for a boolean, ISO text for a date. */
  readonly text: string;
  readonly kind: 'number' | 'text' | 'bool' | 'other';
}

/**
 * Reads the output of a Calculate step into rows of name and value.
 * @param outputJson The step's output JSON text (an object of the named values).
 * @returns The rows in the order of the output, or null when the text is not a JSON object.
 * @remarks Numbers keep their exact source text (no float round trip), booleans read yes/no, text and dates (ISO text) are shown as given; a nested value is shown as compact JSON text. The caller must render the text as text (React escapes it).
 */
export function readCalculateOutput(outputJson: string): ResultRow[] | null {
  const json = parseExactJson(outputJson);
  if (json === null || json.kind !== 'object') return null;
  return json.entries.map(([name, v]): ResultRow => {
    switch (v.kind) {
      case 'number': return { name, text: v.raw, kind: 'number' };
      case 'bool': return { name, text: v.value ? 'yes' : 'no', kind: 'bool' };
      case 'string': return { name, text: v.value, kind: 'text' };
      case 'null': return { name, text: '', kind: 'other' };
      default: return { name, text: compactJson(v), kind: 'other' };
    }
  });
}

/** Writes a parsed value back as compact JSON text (numbers as their source text). */
function compactJson(v: ExactJson): string {
  switch (v.kind) {
    case 'null': return 'null';
    case 'bool': return v.value ? 'true' : 'false';
    case 'number': return v.raw;
    case 'string': return JSON.stringify(v.value);
    case 'array': return '[' + v.items.map(compactJson).join(',') + ']';
    default: return '{' + v.entries.map(([k, x]) => JSON.stringify(k) + ':' + compactJson(x)).join(',') + '}';
  }
}
