// File: lexer.ts
// The hand-written tokenizer of the Calculate expression engine (TypeScript port of Lexer.cs; rules in src/Expressions/GRAMMAR.md section 2).
// ASCII only outside text literals, plain digit numbers, double-quoted text with two escapes, and {{ reference }} as ONE token that is never parsed.
// Every token records its 0-based position (UTF-16 units) in the expression.

import { ExprError, LIMITS, charText, isDigit, isLetter, trimBlank } from './errors';

/** The kinds of token. */
export type TokenKind =
  | 'Number' | 'Text' | 'Identifier' | 'Binding' | 'Plus' | 'Minus' | 'Star' | 'Slash' | 'LParen' | 'RParen' | 'Comma' | 'EqEq' | 'NotEq'
  | 'Lt' | 'Le' | 'Gt' | 'Ge' | 'Dot' | 'LBracket' | 'RBracket' | 'Question' | 'Colon' | 'AndAnd' | 'OrOr' | 'Bang' | 'Arrow' | 'End';

/** One token: its kind, the text it carries and where it starts. */
export interface Token {
  readonly kind: TokenKind;
  readonly text: string;
  readonly pos: number;
}

/**
 * Builds the InvalidCharacter failure for a character, with a suggestion for the common slips.
 * @param c The character.
 * @param position Its position.
 * @returns The failure.
 */
function invalid(c: string, position: number): ExprError {
  let suggestion: string | null = null;
  if (c === '=') suggestion = "Use '==' to compare two values; a single '=' only separates a name from its expression.";
  else if (c === '&') suggestion = "Use '&&' or 'and' to combine conditions.";
  else if (c === '|') suggestion = "Use '||' or 'or' to combine conditions.";
  else if (c === "'") suggestion = 'Use double quotes for text, for example "abc".';
  else if (c === '{') suggestion = 'A value from a step is written {{nodes.step.output.field}}.';
  return new ExprError('InvalidCharacter', { body: `character '${charText(c)}' is not allowed here`, suggestion, position });
}

/**
 * Reads a text literal starting at the opening quote.
 * @param text The expression.
 * @param start The position of the opening quote.
 * @returns The unescaped text and the position after the closing quote.
 * @remarks Steps: read until the closing quote; only \" and \\ are escapes (else Syntax); control characters and a lone UTF-16 surrogate (a high one not followed by a low one, or a low one not preceded by a high one) are InvalidCharacter, a valid pair is kept; running out of input is Syntax.
 */
function readText(text: string, start: number): { value: string; next: number } {
  let i = start + 1;
  let out = '';
  for (;;) {
    if (i >= text.length) throw new ExprError('Syntax', { body: 'text is missing its closing quote', position: start });
    const at = i;
    const c = text[i++]!;
    if (c === '"') return { value: out, next: i };
    const code = c.charCodeAt(0);
    const isHigh = code >= 0xd800 && code <= 0xdbff;
    const isSurrogate = isHigh || (code >= 0xdc00 && code <= 0xdfff);
    const pairedLow = isHigh && i < text.length && text.charCodeAt(i) >= 0xdc00 && text.charCodeAt(i) <= 0xdfff;
    if (code < 0x20 || code === 0x7f || (isSurrogate && !pairedLow)) {
      throw new ExprError('InvalidCharacter', { body: `character '${charText(c)}' is not allowed inside text`, position: at });
    }
    if (isHigh) {
      out += c + text[i++];
      continue;
    }
    if (c === '\\') {
      if (i >= text.length || (text[i] !== '"' && text[i] !== '\\')) {
        throw new ExprError('Syntax', { body: 'text can only escape a quote (\\") or a backslash (\\\\)', position: at });
      }
      out += text[i++];
      continue;
    }
    out += c;
  }
}

/**
 * Reads a binding token starting at the opening braces.
 * @param text The expression.
 * @param start The position of the first brace.
 * @returns The trimmed reference and the position after the closing braces.
 * @remarks Steps: read up to the closing braces; a single brace, a nested brace, a control character or the end of input is Syntax; an empty or over-long reference is Syntax.
 */
function readBinding(text: string, start: number): { value: string; next: number } {
  let i = start + 2;
  const refStart = i;
  for (;;) {
    if (i >= text.length) throw new ExprError('Syntax', { body: "'{{' is missing its closing '}}'", position: start });
    const c = text[i]!;
    if (c === '}') {
      if (i + 1 < text.length && text[i + 1] === '}') break;
      throw new ExprError('Syntax', { body: "a value from a step must end with '}}', not a single '}'", position: start });
    }
    const code = c.charCodeAt(0);
    if (c === '{' || code < 0x20 || code === 0x7f) {
      throw new ExprError('Syntax', { body: "a {{...}} reference cannot contain '{' or control characters", position: start });
    }
    i++;
  }
  const reference = trimBlank(text.slice(refStart, i));
  if (reference.length === 0 || reference.length > LIMITS.maxBindingLength) {
    throw new ExprError('Syntax', { body: 'a {{...}} reference must be 1 to 500 characters', position: start });
  }
  return { value: reference, next: i + 2 };
}

/**
 * Tokenizes one expression (the text after the equals sign).
 * @param text The expression text.
 * @returns The tokens, ending with an End token.
 * @throws ExprError InvalidCharacter or Syntax.
 * @remarks Steps: skip space and tab; read a number, a text literal, a binding, an identifier, or an operator (two-character operators first); anything else is InvalidCharacter. The whole input is tokenized before parsing.
 */
export function tokenize(text: string): Token[] {
  const tokens: Token[] = [];
  let i = 0;
  while (i < text.length) {
    const c = text[i]!;
    if (c === ' ' || c === '\t') {
      i++;
      continue;
    }
    const at = i;
    if (isDigit(c)) {
      while (i < text.length && isDigit(text[i])) i++;
      if (i < text.length && text[i] === '.') {
        i++;
        const fractionStart = i;
        while (i < text.length && isDigit(text[i])) i++;
        if (i === fractionStart) throw new ExprError('Syntax', { body: "a number cannot end with '.'; write digits after the point", position: at });
      }
      if (i < text.length && (isLetter(text[i]) || text[i] === '_')) {
        throw new ExprError('Syntax', { body: "a number cannot be followed by letters or '_'; put an operator between them", position: at });
      }
      tokens.push({ kind: 'Number', text: text.slice(at, i), pos: at });
      continue;
    }
    if (c === '"') {
      const r = readText(text, i);
      i = r.next;
      tokens.push({ kind: 'Text', text: r.value, pos: at });
      continue;
    }
    if (c === '{') {
      if (i + 1 < text.length && text[i + 1] === '{') {
        const r = readBinding(text, i);
        i = r.next;
        tokens.push({ kind: 'Binding', text: r.value, pos: at });
        continue;
      }
      throw invalid(c, i);
    }
    if (isLetter(c) || c === '_') {
      while (i < text.length && (isLetter(text[i]) || isDigit(text[i]) || text[i] === '_')) i++;
      tokens.push({ kind: 'Identifier', text: text.slice(at, i), pos: at });
      continue;
    }
    const next = i + 1 < text.length ? text[i + 1] : '\0';
    let kind: TokenKind | null = null;
    let length = 1;
    switch (c) {
      case '+': kind = 'Plus'; break;
      case '-': kind = 'Minus'; break;
      case '*': kind = 'Star'; break;
      case '/': kind = 'Slash'; break;
      case '(': kind = 'LParen'; break;
      case ')': kind = 'RParen'; break;
      case ',': kind = 'Comma'; break;
      case '.': kind = 'Dot'; break;
      case '[': kind = 'LBracket'; break;
      case ']': kind = 'RBracket'; break;
      case '?': kind = 'Question'; break;
      case ':': kind = 'Colon'; break;
      case '=': if (next === '=') { kind = 'EqEq'; length = 2; } else if (next === '>') { kind = 'Arrow'; length = 2; } break;
      case '!': if (next === '=') { kind = 'NotEq'; length = 2; } else kind = 'Bang'; break;
      case '<': if (next === '=') { kind = 'Le'; length = 2; } else kind = 'Lt'; break;
      case '>': if (next === '=') { kind = 'Ge'; length = 2; } else kind = 'Gt'; break;
      case '&': if (next === '&') { kind = 'AndAnd'; length = 2; } break;
      case '|': if (next === '|') { kind = 'OrOr'; length = 2; } break;
      default: break;
    }
    if (kind === null) throw invalid(c, i);
    tokens.push({ kind, text: text.slice(i, i + length), pos: at });
    i += length;
  }
  tokens.push({ kind: 'End', text: '', pos: text.length });
  return tokens;
}

/**
 * Finds the binding references in an expression without parsing it, skipping text literals.
 * @param text The expression text.
 * @returns The reference texts in order (empty when the expression does not tokenize).
 */
export function findBindings(text: string): string[] {
  try {
    return tokenize(text).filter((t) => t.kind === 'Binding').map((t) => t.text);
  } catch {
    return [];
  }
}
