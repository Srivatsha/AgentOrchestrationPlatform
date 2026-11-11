/**
 * File: tokenizeJson.ts
 * The built-in JSON highlighter and the whitespace-only pretty-printer. Both work on the text exactly
 * as received: the tokenizer is lenient (a truncated or broken document still colours as far as it
 * goes and never throws), and the pretty-printer only changes whitespace between tokens, so numbers
 * keep their written form, keys keep their order (duplicates included) and strings are untouched.
 * That is what lets a viewer show a payload formatted without altering what the Gateway returned.
 */
import type { Token } from './tokens';

/** Matches one JSON number at the current position (sticky). */
const NUMBER = /-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/y;
/** Matches one JSON literal word at the current position (sticky). */
const WORD = /true|false|null/y;

/**
 * Tokenizes JSON text into coloured runs.
 * @param text The JSON source (any string; it need not be valid).
 * @returns Tokens whose texts concatenate to exactly `text`.
 * @remarks
 * Steps:
 * 1. Scan left to right. Whitespace becomes one `plain` run.
 * 2. A quote starts a string that ends at the next unescaped quote (or the end of the text if it never closes).
 *    If the next non-space character after it is a colon, it is a `key`, otherwise a `string`.
 * 3. Brackets, braces, commas and colons are `punct`. Numbers, `true`, `false` and `null` get their own kinds.
 * 4. Any other character joins a `plain` run, so invalid input is still shown in full.
 */
export function tokenizeJson(text: string): Token[] {
  const tokens: Token[] = [];
  const push = (kind: Token['kind'], value: string) => {
    const last = tokens[tokens.length - 1];
    if (kind === 'plain' && last?.kind === 'plain') tokens[tokens.length - 1] = { kind, text: last.text + value };
    else tokens.push({ kind, text: value });
  };
  let i = 0;
  while (i < text.length) {
    const ch = text[i];
    if (ch === ' ' || ch === '\t' || ch === '\n' || ch === '\r') {
      let j = i + 1;
      while (j < text.length && ' \t\n\r'.includes(text[j])) j++;
      push('plain', text.slice(i, j));
      i = j;
    } else if (ch === '"') {
      let j = i + 1;
      while (j < text.length && text[j] !== '"') j += text[j] === '\\' ? 2 : 1;
      const end = Math.min(j + 1, text.length);
      let k = end;
      while (k < text.length && ' \t\n\r'.includes(text[k])) k++;
      push(text[k] === ':' ? 'key' : 'string', text.slice(i, end));
      i = end;
    } else if ('{}[],:'.includes(ch)) {
      push('punct', ch);
      i++;
    } else {
      NUMBER.lastIndex = i;
      WORD.lastIndex = i;
      const num = NUMBER.exec(text);
      const word = WORD.exec(text);
      if (num) {
        push('number', num[0]);
        i += num[0].length;
      } else if (word) {
        push(word[0] === 'null' ? 'null' : 'boolean', word[0]);
        i += word[0].length;
      } else {
        push('plain', ch);
        i++;
      }
    }
  }
  return tokens;
}

/**
 * Re-indents valid JSON text, changing nothing but the whitespace between tokens.
 * @param text A JSON document that has already passed `JSON.parse`.
 * @param indent The indent unit (default two spaces).
 * @returns The same document, one value per line; empty `{}` and `[]` stay on one line.
 * @remarks
 * Steps:
 * 1. Tokenize, drop the existing whitespace, then rebuild: a newline and deeper indent after `{` or `[`
 *    (unless it closes at once), a newline after each comma, a space after each colon.
 * 2. Strings, numbers and literals are copied through verbatim, so a 20-digit number is not rounded.
 */
export function reindentJson(text: string, indent = '  '): string {
  const tokens = tokenizeJson(text).filter((t) => !(t.kind === 'plain' && t.text.trim() === ''));
  let out = '';
  let depth = 0;
  tokens.forEach((t, index) => {
    const next = tokens[index + 1];
    if (t.kind !== 'punct') {
      out += t.text;
    } else if (t.text === '{' || t.text === '[') {
      out += t.text;
      if (next && next.kind === 'punct' && (next.text === '}' || next.text === ']')) return;
      depth++;
      out += '\n' + indent.repeat(depth);
    } else if (t.text === '}' || t.text === ']') {
      const prev = tokens[index - 1];
      if (!(prev && prev.kind === 'punct' && (prev.text === '{' || prev.text === '['))) {
        depth = Math.max(0, depth - 1);
        out += '\n' + indent.repeat(depth);
      }
      out += t.text;
    } else if (t.text === ',') {
      out += ',\n' + indent.repeat(depth);
    } else {
      out += ': ';
    }
  });
  return out;
}
