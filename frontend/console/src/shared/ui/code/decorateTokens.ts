/**
 * File: decorateTokens.ts
 * Post-processes the JSON token stream of the shared viewer for display only: splits out the decoded-value and
 * folded-array marker characters (see `formatJsonForView`) into their own token kinds, and marks the masking
 * placeholders the Gateway writes in place of secrets (`[REDACTED_SECRET]`, `[REDACTED_EMAIL]`, `[REDACTED_NUMBER]`,
 * `[REDACTED_SENSITIVE_FIELD]`, `[secret withheld]`) with the `masked` kind. The token texts still concatenate to the same text.
 */
import { DECODED_MARK, MORE_MARK } from './formatJsonForView';
import type { Token } from './tokens';

/** The masking placeholders. */
const MASKED = /\[(?:REDACTED[A-Z_]*|secret withheld)\]/g;

/**
 * Splits markers and masked placeholders into their own tokens.
 * @param tokens JSON tokens.
 * @returns Decorated tokens; `more` tokens carry their order in the document in `index`.
 * @remarks
 * Steps:
 * 1. A plain token containing a marker character is cut at each marker; the marker becomes a `decoded` or `more` token.
 * 2. A string or key token containing a masking placeholder is cut around each placeholder, which becomes a `masked` token.
 */
export function decorateTokens(tokens: readonly Token[]): Token[] {
  const out: Token[] = [];
  let moreIndex = 0;
  for (const t of tokens) {
    if (t.kind === 'plain' && (t.text.includes(DECODED_MARK) || t.text.includes(MORE_MARK))) {
      let buffer = '';
      for (const ch of t.text) {
        if (ch === DECODED_MARK || ch === MORE_MARK) {
          if (buffer) out.push({ kind: 'plain', text: buffer });
          buffer = '';
          out.push(ch === DECODED_MARK ? { kind: 'decoded', text: ch } : { kind: 'more', text: ch, index: moreIndex++ });
        } else buffer += ch;
      }
      if (buffer) out.push({ kind: 'plain', text: buffer });
    } else if ((t.kind === 'string' || t.kind === 'key') && t.text.includes('[')) {
      let last = 0;
      for (const m of t.text.matchAll(MASKED)) {
        const at = m.index ?? 0;
        if (at > last) out.push({ kind: t.kind, text: t.text.slice(last, at) });
        out.push({ kind: 'masked', text: m[0] });
        last = at + m[0].length;
      }
      if (last === 0) out.push(t);
      else if (last < t.text.length) out.push({ kind: t.kind, text: t.text.slice(last) });
    } else out.push(t);
  }
  return out;
}
