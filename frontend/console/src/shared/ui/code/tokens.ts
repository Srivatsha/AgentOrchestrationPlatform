/**
 * File: tokens.ts
 * The shared vocabulary of the code viewer: the token kinds a highlighter produces, the one mapping
 * from a kind to its Tailwind text class (each class reads a `--color-syn-*` design token, so no
 * colour is written anywhere in a component), and helpers to split a token stream into lines.
 * Tokens always carry the exact source text, so concatenating them reproduces the input byte for byte.
 */

/** What a piece of source text is. `plain` is anything with no colour (whitespace, identifiers, unknown characters). */
export type TokenKind = 'key' | 'string' | 'number' | 'boolean' | 'null' | 'punct' | 'keyword' | 'comment' | 'plain' | 'masked' | 'decoded' | 'more';

/** One highlighted run of source text. */
export interface Token {
  readonly kind: TokenKind;
  readonly text: string;
  /** Order of a `more` marker in the document (set by `decorateTokens`); unused for other kinds. */
  readonly index?: number;
}

/** The languages the viewer can colour. `json` and `text` are built in; the others load on demand. */
export type CodeLanguage = 'json' | 'text' | 'expression' | 'javascript' | 'sql' | 'csharp';

/**
 * The single kind-to-class mapping. Class names are written out in full so Tailwind sees each one;
 * the colours behind them live in `frontend/design-tokens/tokens.css`.
 */
export const TOKEN_CLASS: Readonly<Record<TokenKind, string>> = {
  key: 'text-syn-key',
  string: 'text-syn-string',
  number: 'text-syn-number',
  boolean: 'text-syn-boolean',
  null: 'text-syn-null',
  punct: 'text-syn-punct',
  keyword: 'text-syn-keyword',
  comment: 'text-syn-comment italic',
  plain: 'text-ink',
  masked: 'rounded-sm bg-warning-tint px-0.5 text-warning',
  decoded: 'mr-1 rounded-sm bg-surface-2 px-1 text-[10px] text-ink-soft',
  more: 'text-ink-soft',
};

/**
 * Splits a token stream into lines, cutting any token that contains a line break.
 * @param tokens The tokens of the whole source.
 * @returns One token array per source line (always at least one line).
 * @remarks
 * Steps:
 * 1. Walk the tokens; split each token's text on `\n` (a trailing `\r` stays with its line).
 * 2. Append every piece to the current line, and start a new line after each break.
 */
export function splitTokensIntoLines(tokens: readonly Token[]): Token[][] {
  const lines: Token[][] = [[]];
  for (const token of tokens) {
    const parts = token.text.split('\n');
    parts.forEach((part, index) => {
      if (index > 0) lines.push([]);
      if (part.length > 0) lines[lines.length - 1].push({ ...token, text: part });
    });
  }
  return lines;
}
