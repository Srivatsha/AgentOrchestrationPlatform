/**
 * File: JsonView.tsx
 * Shows any JSON value or JSON text as a formatted, coloured, collapsible `CodeBlock`, and falls back to
 * the untouched text with a clear "not valid JSON" note when it cannot be parsed. Also exports
 * `JsonInline`, a one-line coloured rendering for table cells.
 *
 * Fidelity rule: what the Gateway returned is what is shown. For JSON text the only change is
 * whitespace between tokens (see `reindentJson`): numbers keep their written form, key order and
 * duplicate keys are kept, and nothing is un-redacted or rewritten. Invalid text is never repaired.
 *
 * Updated 2026-11-25 (build-run-readability): the default view is easier to read, still without changing the data.
 * - Decoding: a string value that is itself a JSON object or array (trimmed text starting with { or [ that parses) is shown as nested,
 *   formatted JSON with a small "decoded" chip, recursively to 4 levels and for strings up to 200,000 characters; anything else stays text.
 *   "Show as stored" switches to the exact original text (the whitespace-only view above), with no decoding and no folding.
 * - Folding: an array longer than 20 items shows the first 20 and a clickable "N more" line.
 * - Copy copies the as-stored text (the original string, or the value serialized), never the decorated view.
 * - Search highlights matches and shows the count. Masking placeholders the Gateway writes ([REDACTED_...], [secret withheld]) get a "masked" style.
 * All new props are optional and the old ones behave as before.
 */
import { useMemo, useState } from 'react';
import { reindentJson, tokenizeJson } from './code/tokenizeJson';
import { TOKEN_CLASS } from './code/tokens';
import { DEFAULT_ARRAY_LIMIT, formatJsonForView } from './code/formatJsonForView';
import { CodeBlock, countMatches } from './CodeBlock';

/** Props for {@link JsonView}. */
export interface JsonViewProps {
  /** JSON text (a string is parsed to check it) or an already-parsed value (serialized with two-space indent). */
  readonly value: unknown;
  /** Accessible name of the viewer. */
  readonly label: string;
  /** Test hook placed on the code area. */
  readonly testId?: string;
  /** Show line numbers; default true. */
  readonly lineNumbers?: boolean;
  /** Show only this many lines until "Show more"; default 200. */
  readonly maxLines?: number;
  /** Extra classes for the outer box. */
  readonly className?: string;
  /** Tailwind max-height class of the scrolling code area. */
  readonly maxHeightClass?: string;
  /** Show the copy, wrap and fold toolbar; default true. */
  readonly toolbar?: boolean;
  /** Decode strings that hold JSON; default true. */
  readonly decode?: boolean;
  /** Items an array shows before "N more"; default 20. */
  readonly arrayLimit?: number;
  /** Show the search box (needs the toolbar); default true. */
  readonly searchable?: boolean;
}

/** The outcome of preparing a value for display. */
interface Prepared {
  /** The text to show. */
  readonly text: string;
  /** True when `text` is valid JSON (formatted); false when it is the raw text of something that is not. */
  readonly valid: boolean;
}

/**
 * Turns a value into display text and a validity flag.
 * @param value JSON text or a parsed value.
 * @returns The text and whether it is valid JSON.
 * @remarks
 * Steps:
 * 1. A non-string value is serialized with `JSON.stringify` (two-space indent); an unserializable one is shown as invalid.
 * 2. A string is checked with `JSON.parse`; if it parses, re-indent its own text (whitespace only).
 * 3. If it does not parse, return it unchanged and flag it invalid.
 */
export function prepareJson(value: unknown): Prepared {
  if (typeof value !== 'string') {
    try {
      const text = JSON.stringify(value, null, 2);
      return text === undefined ? { text: String(value), valid: false } : { text, valid: true };
    } catch {
      return { text: String(value), valid: false };
    }
  }
  try {
    JSON.parse(value);
    return { text: reindentJson(value), valid: true };
  } catch {
    return { text: value, valid: false };
  }
}

/**
 * A formatted JSON viewer with an invalid-JSON fallback.
 * @param props See {@link JsonViewProps}.
 * @returns The viewer, or a muted "Empty" line for an empty string.
 */
export function JsonView({
  value,
  label,
  testId,
  lineNumbers = true,
  maxLines,
  className,
  maxHeightClass,
  toolbar,
  decode = true,
  arrayLimit = DEFAULT_ARRAY_LIMIT,
  searchable = true,
}: JsonViewProps) {
  const prepared = useMemo(() => prepareJson(value), [value]);
  const [stored, setStored] = useState(false);
  const [query, setQuery] = useState('');
  const [expanded, setExpanded] = useState<ReadonlySet<number>>(new Set());
  const formatted = useMemo(
    () => (prepared.valid ? formatJsonForView(prepared.text, { decode, arrayLimit, expanded }) : null),
    [prepared, decode, arrayLimit, expanded],
  );
  if (typeof value === 'string' && value.trim() === '') return <p className="text-xs text-ink-soft">Empty.</p>;
  const showFormatted = formatted !== null && !stored;
  const shown = showFormatted ? formatted.text : prepared.text;
  const decodedCount = formatted?.decodedCount ?? 0;
  const matches = query ? countMatches(shown, query) : 0;
  const showTools = toolbar !== false && prepared.valid;
  return (
    <div className="flex flex-col gap-1">
      {showTools && (searchable || decodedCount > 0) && (
        <div className="flex flex-wrap items-center gap-2 text-xs text-ink-soft">
          {searchable && (
            <>
              <input
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Search"
                aria-label={`Search ${label}`}
                className="field-input h-7 w-40 py-0 text-xs"
              />
              {query && (
                <span role="status" aria-live="polite" data-testid={testId ? `${testId}-matches` : undefined}>
                  {matches} {matches === 1 ? 'match' : 'matches'}
                </span>
              )}
            </>
          )}
          {decodedCount > 0 && (
            <>
              <span data-testid={testId ? `${testId}-decoded-note` : undefined}>
                {stored ? `${decodedCount} text ${decodedCount === 1 ? 'value holds' : 'values hold'} JSON` : `${decodedCount} ${decodedCount === 1 ? 'value' : 'values'} decoded from text`}
              </span>
              <button type="button" className="rounded-sm text-accent hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus" aria-pressed={stored} onClick={() => setStored((v) => !v)}>
                {stored ? 'Show decoded' : 'Show as stored'}
              </button>
            </>
          )}
        </div>
      )}
      {!prepared.valid && (
        <p role="note" className="text-xs text-warning" data-testid={testId ? `${testId}-invalid` : undefined}>
          Not valid JSON. Shown exactly as received.
        </p>
      )}
      <CodeBlock
        code={shown}
        copyText={typeof value === 'string' ? value : prepared.text}
        search={query}
        moreMarkers={showFormatted ? formatted.more : undefined}
        onExpandMore={(ordinal) => setExpanded((prev) => new Set(prev).add(ordinal))}
        language={prepared.valid ? 'json' : 'text'}
        label={label}
        testId={testId}
        lineNumbers={lineNumbers}
        maxLines={maxLines}
        defaultWrap={!prepared.valid}
        className={className}
        maxHeightClass={maxHeightClass}
        toolbar={toolbar}
      />
    </div>
  );
}

/** Props for {@link JsonInline}. */
export interface JsonInlineProps {
  /** The text, shown exactly as given (it may be truncated or invalid). */
  readonly text: string;
  /** Extra classes for the wrapper. */
  readonly className?: string;
}

/**
 * One-line coloured JSON for table cells (a preview, so no formatting, folding or validity note).
 * @param props See {@link JsonInlineProps}.
 * @returns A span of coloured tokens that concatenate to exactly `text`.
 */
export function JsonInline({ text, className = '' }: JsonInlineProps) {
  const tokens = useMemo(() => tokenizeJson(text), [text]);
  return (
    <span className={className}>
      {tokens.map((t, i) => (
        <span key={i} className={TOKEN_CLASS[t.kind]} data-token={t.kind}>
          {t.text}
        </span>
      ))}
    </span>
  );
}
