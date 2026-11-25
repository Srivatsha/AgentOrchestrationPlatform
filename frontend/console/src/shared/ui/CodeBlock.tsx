/**
 * File: CodeBlock.tsx
 * The one read-only code and data viewer used across the Console. It colours text with the syntax
 * design tokens (token-to-React-element rendering, so content is always escaped by React and never
 * injected as HTML), and offers line numbers, copy, a wrap toggle, collapsible JSON objects and arrays,
 * and "show more" for very long values. It shows exactly the text it is given; formatting a JSON payload
 * is the job of `JsonView`, which only ever changes whitespace.
 *
 * Languages: JSON and plain text are built in; expression, JavaScript, SQL and C# are fetched on demand
 * the first time a block asks for them (see `code/loadLanguage.ts`), and show uncoloured until loaded.
 * Deliberately not an editor: no cursor, no editing, no Monaco or CodeMirror.
 * Updated 2026-11-11 (build-console-brand): the box paints on the code-bg token.
 * Updated 2026-11-25 (build-run-readability): optional `copyText` (Copy copies this instead of `code`), `search` (case-insensitive highlight),
 * and, for JSON, display markers from `formatJsonForView`: a "decoded" chip, a clickable "N more" line (`moreMarkers`, `onExpandMore`) and
 * `masked` placeholders. Display only; the text and `code` are untouched.
 */
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { IconCheck, IconChevronDown, IconChevronRight, IconCopy } from './icons';
import { computeFolds } from './code/computeFolds';
import { getLoadedTokenizer, loadLanguage, type Tokenizer } from './code/loadLanguage';
import { splitTokensIntoLines, TOKEN_CLASS, type CodeLanguage, type Token } from './code/tokens';
import { decorateTokens } from './code/decorateTokens';
import type { MoreMarker } from './code/formatJsonForView';
import { Button } from './Button';

/** Above this many characters the text is shown uncoloured, so a huge payload cannot freeze the page. */
const MAX_HIGHLIGHT_CHARS = 300_000;

/** Display names for the language caption. */
const LANGUAGE_NAME: Readonly<Record<CodeLanguage, string>> = { text: 'Text', json: 'JSON', expression: 'Expression', javascript: 'JavaScript', sql: 'SQL', csharp: 'C#' };

/** Props for {@link CodeBlock}. */
export interface CodeBlockProps {
  /** The exact text to show. */
  readonly code: string;
  /** The language to colour it as; defaults to plain text. */
  readonly language?: CodeLanguage;
  /** Accessible name of the viewer (for example "Live configuration JSON"). The viewer is announced as read-only. */
  readonly label: string;
  /** Test hook placed on the scrollable code area, whose text content is the code. */
  readonly testId?: string;
  /** Show line numbers; default true. */
  readonly lineNumbers?: boolean;
  /** Let objects and arrays collapse (JSON only); default true for JSON. */
  readonly collapsible?: boolean;
  /** Show only this many lines until "Show more" is used; default 200. */
  readonly maxLines?: number;
  /** Start with long lines wrapped; default false. */
  readonly defaultWrap?: boolean;
  /** Show the copy, wrap and fold toolbar; default true. */
  readonly toolbar?: boolean;
  /** Extra Tailwind classes for the outer box. */
  readonly className?: string;
  /** Tailwind max-height class of the scrolling code area; default `max-h-[28rem]`. */
  readonly maxHeightClass?: string;
  /** Text that Copy puts on the clipboard instead of `code` (for example the as-stored original of a decorated view). */
  readonly copyText?: string;
  /** Highlight every case-insensitive match of this text (per line). */
  readonly search?: string;
  /** Folded arrays of the text, in order of their marker lines (JSON built by `formatJsonForView`). */
  readonly moreMarkers?: readonly MoreMarker[];
  /** Called with a folded array's ordinal when its "N more" line is clicked. */
  readonly onExpandMore?: (ordinal: number) => void;
}

/**
 * Finds the case-insensitive matches of a query in a line.
 * @param text The line text.
 * @param query The search text (empty gives no matches).
 * @returns Start offsets of the non-overlapping matches.
 */
export function findMatches(text: string, query: string): number[] {
  if (!query) return [];
  const hay = text.toLowerCase();
  const needle = query.toLowerCase();
  const found: number[] = [];
  for (let at = hay.indexOf(needle); at >= 0; at = hay.indexOf(needle, at + needle.length)) found.push(at);
  return found;
}

/**
 * Counts the matches of a query across a text, line by line (the same rule the viewer highlights by).
 * @param text The text.
 * @param query The search text.
 * @returns The number of matches.
 */
export function countMatches(text: string, query: string): number {
  if (!query) return 0;
  return text.split('\n').reduce((n, line) => n + findMatches(line, query).length, 0);
}

/**
 * Renders one line's tokens, highlighting search matches that may span token boundaries.
 * @param tokens The line's tokens.
 * @param query The search text.
 * @param more The folded arrays.
 * @param onMore Click handler of a "more" marker.
 * @returns The elements of the line.
 * @remarks
 * Steps:
 * 1. Find the match ranges over the joined line text.
 * 2. Cut each token at the range edges and wrap the covered pieces in `mark`.
 * 3. `decoded` tokens render as a chip and `more` tokens as a button, never as their marker character.
 */
function renderLine(tokens: readonly Token[], query: string, more: readonly MoreMarker[], onMore?: (ordinal: number) => void) {
  const starts = findMatches(tokens.map((t) => t.text).join(''), query);
  const len = query.length;
  let offset = 0;
  return tokens.map((token, key) => {
    const from = offset;
    offset += token.text.length;
    if (token.kind === 'decoded') {
      return (
        <span key={key} className={TOKEN_CLASS.decoded} data-token="decoded" title="This value was a JSON string; shown decoded. Use Show as stored to see the original.">
          decoded
        </span>
      );
    }
    if (token.kind === 'more') {
      const marker = more[token.index ?? 0];
      return (
        <button
          key={key}
          type="button"
          data-token="more"
          onClick={() => marker && onMore?.(marker.ordinal)}
          className="rounded-sm text-ink-soft hover:text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
        >
          ▸ {marker ? marker.remaining : ''} more
        </button>
      );
    }
    const hits = starts.filter((s) => s < offset && s + len > from);
    if (hits.length === 0) return renderToken(token, key);
    const pieces: ReactNode[] = [];
    let cursor = 0;
    for (const s of hits) {
      const a = Math.max(s - from, 0);
      const b = Math.min(s + len - from, token.text.length);
      if (a > cursor) pieces.push(token.text.slice(cursor, a));
      pieces.push(
        <mark key={`${key}-${s}`} className="rounded-sm bg-warning-tint text-ink" data-match="true">
          {token.text.slice(a, b)}
        </mark>,
      );
      cursor = b;
    }
    if (cursor < token.text.length) pieces.push(token.text.slice(cursor));
    return (
      <span key={key} className={TOKEN_CLASS[token.kind]} data-token={token.kind}>
        {pieces}
      </span>
    );
  });
}

/**
 * Renders one token as a coloured span (React escapes the text).
 * @param token The token.
 * @param key The React key.
 * @returns The span.
 */
function renderToken(token: Token, key: number) {
  return (
    <span key={key} className={TOKEN_CLASS[token.kind]} data-token={token.kind}>
      {token.text}
    </span>
  );
}

/**
 * The read-only, syntax-coloured code viewer.
 * @param props See {@link CodeBlockProps}.
 * @returns The viewer.
 * @remarks
 * Steps:
 * 1. Pick the tokenizer: built-in ones at once; others load on demand and the block re-renders when ready.
 * 2. Tokenize (unless the text is huge), split into lines, and for JSON work out which lines can fold.
 * 3. Decide the visible rows: skip lines hidden by a collapsed fold, and stop at `maxLines` until "Show more".
 * 4. Render each row with its line number, a fold toggle where foldable, and its coloured tokens.
 * 5. The toolbar copies the full original text (not just what is visible), toggles wrapping, and folds all or none.
 */
export function CodeBlock({
  code,
  language = 'text',
  label,
  testId,
  lineNumbers = true,
  collapsible,
  maxLines = 200,
  defaultWrap = false,
  toolbar = true,
  className = '',
  maxHeightClass = 'max-h-[28rem]',
  copyText,
  search = '',
  moreMarkers = [],
  onExpandMore,
}: CodeBlockProps) {
  const [loaded, setLoaded] = useState<{ language: CodeLanguage; tokenizer: Tokenizer } | null>(null);
  const [wrap, setWrap] = useState(defaultWrap);
  const [collapsed, setCollapsed] = useState<ReadonlySet<number>>(new Set());
  const [expanded, setExpanded] = useState(false);
  const [copied, setCopied] = useState(false);
  const copiedTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(() => {
    if (getLoadedTokenizer(language)) return;
    let cancelled = false;
    void loadLanguage(language).then((tokenizer) => {
      if (!cancelled) setLoaded({ language, tokenizer });
    });
    return () => {
      cancelled = true;
    };
  }, [language]);
  useEffect(() => () => clearTimeout(copiedTimer.current), []);

  const tokenizer = getLoadedTokenizer(language) ?? (loaded?.language === language ? loaded.tokenizer : undefined);
  const lines = useMemo(() => {
    const highlight = tokenizer && code.length <= MAX_HIGHLIGHT_CHARS ? tokenizer : undefined;
    const tokens = highlight ? highlight(code) : code.length > 0 ? [{ kind: 'plain' as const, text: code }] : [];
    return splitTokensIntoLines(language === 'json' ? decorateTokens(tokens) : tokens);
  }, [code, tokenizer, language]);
  const canFold = (collapsible ?? language === 'json') && language === 'json';
  const folds = useMemo(() => (canFold ? computeFolds(lines) : new Map<number, number>()), [canFold, lines]);

  // Folds and "show more" belong to one document: reset them when the text changes.
  useEffect(() => {
    setCollapsed(new Set());
    setExpanded(false);
  }, [code]);

  const rows: number[] = [];
  let hiddenByLimit = 0;
  for (let i = 0; i < lines.length; i++) {
    if (!expanded && rows.length >= maxLines) {
      hiddenByLimit = lines.length - i;
      break;
    }
    rows.push(i);
    const end = folds.get(i);
    if (collapsed.has(i) && end !== undefined) i = end;
  }

  /** Flips one fold. */
  const toggleFold = (line: number) =>
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (next.has(line)) next.delete(line);
      else next.add(line);
      return next;
    });

  /** Copies the whole original text and shows "Copied" briefly. */
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(copyText ?? code);
      setCopied(true);
      clearTimeout(copiedTimer.current);
      copiedTimer.current = setTimeout(() => setCopied(false), 1800);
    } catch {
      setCopied(false);
    }
  };

  return (
    <div className={`flex min-h-0 flex-col overflow-hidden rounded-md border border-line bg-code-bg ${className}`} data-testid={testId ? `${testId}-box` : undefined}>
      {toolbar && (
        <div className="flex items-center justify-between gap-2 border-b border-line px-2 py-1">
          <span className="text-xs text-ink-soft">
            {LANGUAGE_NAME[language]} · read-only
          </span>
          <div className="flex items-center gap-1" role="toolbar" aria-label={`${label} tools`}>
            {folds.size > 0 && (
              <>
                <Button size="sm" variant="ghost" onClick={() => setCollapsed(new Set(folds.keys()))}>
                  Collapse all
                </Button>
                <Button size="sm" variant="ghost" onClick={() => setCollapsed(new Set())}>
                  Expand all
                </Button>
              </>
            )}
            <Button size="sm" variant="ghost" aria-pressed={wrap} onClick={() => setWrap((w) => !w)}>
              Wrap
            </Button>
            <Button size="sm" variant="ghost" onClick={() => void copy()} aria-label={`Copy ${label}`}>
              {copied ? <IconCheck size={14} aria-hidden /> : <IconCopy size={14} aria-hidden />}
              <span>{copied ? 'Copied' : 'Copy'}</span>
            </Button>
            <span role="status" aria-live="polite" className="sr-only">
              {copied ? 'Copied to clipboard' : ''}
            </span>
          </div>
        </div>
      )}
      <div
        role="region"
        aria-label={`${label} (read-only)`}
        tabIndex={0}
        data-testid={testId}
        data-language={language}
        className={`min-h-0 flex-1 overflow-auto ${maxHeightClass} py-2 font-mono text-xs leading-5 text-ink [font-variant-ligatures:none] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus`}
      >
        {rows.map((i) => {
          const end = folds.get(i);
          const isFolded = collapsed.has(i) && end !== undefined;
          const closer = isFolded ? lines[end!].map((t) => t.text).join('').trim() : '';
          return (
            <div key={i} className="flex min-h-5 px-2" data-line-index={i}>
              {lineNumbers && (
                <span
                  aria-hidden="true"
                  data-line={i + 1}
                  className="w-10 shrink-0 select-none pr-2 text-right text-ink-soft before:content-[attr(data-line)]"
                />
              )}
              {canFold && (
                <span className="flex w-4 shrink-0 items-center justify-center">
                  {end !== undefined && (
                    <button
                      type="button"
                      aria-expanded={!isFolded}
                      aria-label={`${isFolded ? 'Expand' : 'Collapse'} block starting on line ${i + 1}`}
                      onClick={() => toggleFold(i)}
                      className="rounded-sm text-ink-soft hover:text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
                    >
                      {isFolded ? <IconChevronRight size={12} aria-hidden /> : <IconChevronDown size={12} aria-hidden />}
                    </button>
                  )}
                </span>
              )}
              <span className={`min-w-0 flex-1 ${wrap ? 'whitespace-pre-wrap break-all' : 'whitespace-pre'}`}>
                {renderLine(lines[i], search, moreMarkers, onExpandMore)}
                {isFolded && (
                  <>
                    <button
                      type="button"
                      aria-label={`Expand ${end! - i} hidden lines`}
                      onClick={() => toggleFold(i)}
                      className="mx-1 rounded-sm bg-surface px-1 text-syn-comment hover:text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
                    >
                      …
                    </button>
                    <span className={TOKEN_CLASS.punct}>{closer}</span>
                  </>
                )}
              </span>
            </div>
          );
        })}
        {hiddenByLimit > 0 && (
          <div className="px-2 pt-1">
            <Button size="sm" variant="secondary" onClick={() => setExpanded(true)}>
              Show {hiddenByLimit} more {hiddenByLimit === 1 ? 'line' : 'lines'}
            </Button>
          </div>
        )}
      </div>
    </div>
  );
}
