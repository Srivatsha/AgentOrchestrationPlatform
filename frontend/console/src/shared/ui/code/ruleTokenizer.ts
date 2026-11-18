/**
 * File: ruleTokenizer.ts
 * A tiny ordered-rule tokenizer that the on-demand language modules (expression, JavaScript, SQL, C#)
 * are built from. It is deliberately not a parser: it colours comments, strings, numbers, keywords and
 * punctuation by regular expression and leaves everything else plain. Like the JSON tokenizer it keeps
 * every character, so the tokens always concatenate to the input.
 */
import type { Token, TokenKind } from './tokens';

/** One rule: a sticky-compatible pattern and the kind it produces. */
export interface TokenRule {
  readonly kind: TokenKind;
  readonly pattern: RegExp;
}

/**
 * Builds a tokenizer from rules.
 * @param rules Rules tried in order at each position; the first that matches wins.
 * @returns A function turning source text into tokens.
 * @remarks
 * Steps:
 * 1. Compile every rule to a sticky regex so it only matches at the current position.
 * 2. At each position take the first matching rule's text as one token (zero-length matches are ignored).
 * 3. If no rule matches, take one character as `plain`; adjacent `plain` runs are merged.
 */
export function createRuleTokenizer(rules: readonly TokenRule[]): (text: string) => Token[] {
  const compiled = rules.map((r) => ({ kind: r.kind, re: new RegExp(r.pattern.source, r.pattern.flags.replace('y', '') + 'y') }));
  return (text: string) => {
    const tokens: Token[] = [];
    const push = (kind: TokenKind, value: string) => {
      const last = tokens[tokens.length - 1];
      if (kind === 'plain' && last?.kind === 'plain') tokens[tokens.length - 1] = { kind, text: last.text + value };
      else tokens.push({ kind, text: value });
    };
    let i = 0;
    while (i < text.length) {
      let matched = false;
      for (const rule of compiled) {
        rule.re.lastIndex = i;
        const m = rule.re.exec(text);
        if (m && m[0].length > 0) {
          push(rule.kind, m[0]);
          i += m[0].length;
          matched = true;
          break;
        }
      }
      if (!matched) {
        push('plain', text[i]);
        i++;
      }
    }
    return tokens;
  };
}

/**
 * Builds a case-sensitive or case-insensitive whole-word pattern from a keyword list.
 * @param words The keywords.
 * @param ignoreCase True for languages such as SQL where keywords are case-insensitive.
 * @returns A pattern that matches any one of the words as a whole word.
 */
export function wordList(words: readonly string[], ignoreCase = false): RegExp {
  return new RegExp(`\\b(?:${words.join('|')})\\b`, ignoreCase ? 'i' : '');
}
