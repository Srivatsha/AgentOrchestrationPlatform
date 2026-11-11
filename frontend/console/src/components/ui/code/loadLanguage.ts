/**
 * File: loadLanguage.ts
 * The language registry. JSON and plain text are built in; every other language is a separate module
 * fetched with a dynamic import the first time a CodeBlock asks for it, so a page that never shows SQL
 * never downloads the SQL rules (Vite emits one small chunk per language).
 */
import { tokenizeJson } from './tokenizeJson';
import type { CodeLanguage, Token } from './tokens';

/** A function that colours source text. */
export type Tokenizer = (text: string) => Token[];

/** Plain text: one uncoloured token (nothing to escape or reformat). */
const tokenizeText: Tokenizer = (text) => (text.length > 0 ? [{ kind: 'plain', text }] : []);

/** Loaders for the on-demand languages. */
const LOADERS: Readonly<Partial<Record<CodeLanguage, () => Promise<{ default: Tokenizer }>>>> = {
  expression: () => import('./languages/expression'),
  javascript: () => import('./languages/javascript'),
  sql: () => import('./languages/sql'),
  csharp: () => import('./languages/csharp'),
};

/** Tokenizers already fetched, so later blocks colour synchronously. */
const cache = new Map<CodeLanguage, Tokenizer>([
  ['json', tokenizeJson],
  ['text', tokenizeText],
]);

/**
 * Returns a language's tokenizer if it is already available without a fetch.
 * @param language The language.
 * @returns The tokenizer, or undefined while an on-demand language has not loaded.
 */
export function getLoadedTokenizer(language: CodeLanguage): Tokenizer | undefined {
  return cache.get(language);
}

/**
 * Loads a language's tokenizer, fetching its module the first time.
 * @param language The language.
 * @returns The tokenizer; plain text if the module cannot be loaded (code is still shown, just uncoloured).
 * @remarks
 * Steps:
 * 1. Return the cached tokenizer if present.
 * 2. Otherwise run its dynamic import, cache the result and return it.
 * 3. If the import fails, fall back to plain text rather than hiding the code.
 */
export async function loadLanguage(language: CodeLanguage): Promise<Tokenizer> {
  const cached = cache.get(language);
  if (cached) return cached;
  try {
    const loaded = await LOADERS[language]!();
    cache.set(language, loaded.default);
    return loaded.default;
  } catch {
    return tokenizeText;
  }
}
