// File: CalculateEditor.tsx
// The settings panel of the Calculate step ("Values to calculate"), added 2026-11-30 (build-calculate-step). One line per value, written `name = expression`; a later line can use
// an earlier name. The panel has: a small hand-built editor (a transparent text area over a coloured copy of the same text, with a line gutter and a wavy underline where the
// engine says a line is wrong; no editor library); "Insert value from a step" (the same binding picker the other steps use); a live check that parses every line with the
// TypeScript port of the engine and lists each output with its type, or the line, column, message and suggestion of what is wrong; "Try it with sample values" (type a sample for
// each value the lines read, and the Console evaluates them with the same engine, exact decimals, nothing sent to a server); the "What you can use" list; and the failure note.
// Everything shown is text React escapes; sample values are values and are never read as expressions. Colours and spacing come from design tokens only.

import { useId, useMemo, useRef, useState, type ChangeEvent, type UIEvent } from 'react';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import { TOKEN_CLASS } from '@/shared/ui/code/tokens';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { evaluateExpressions, findBindingUses, parseExpressions } from '../../domain/calculate/engine';
import { lineSegments } from '../../domain/calculate/highlight';
import { parseSampleValue } from '../../domain/calculate/exactJson';
import { canonical, type BindingValue, type ExprType, type Scalar } from '../../domain/calculate/values';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { BindingPicker } from './BindingPicker';

/** The property this editor edits. */
const VALUES_KEY = 'Values';

/** Props for the Calculate editor. */
export interface CalculateEditorProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly contracts?: AgentContracts;
}

/** What the language offers, shown under "What you can use" (kept in step with src/Expressions/GRAMMAR.md). */
export const CALCULATE_VOCABULARY: readonly { readonly title: string; readonly items: readonly string[] }[] = [
  { title: 'Numbers and text', items: ['12, 0.10 (exact decimals: 0.1 + 0.2 is 0.3)', '"text" in double quotes', 'true and false (yes or no)', 'date("2026-01-31") for a date (ISO 8601, UTC)'] },
  { title: 'Arithmetic and comparison', items: ['+ - * / and brackets (division rounds to 10 decimals)', '== != < <= > >=', 'and, or, not (also && || !)', 'condition ? a : b, or IF(condition, a, b)'] },
  { title: 'Functions', items: ['abs(x), round(x, digits), min(a, b), max(a, b)', 'sum(list, "Field"), count(list), avg(list, "Field")', 'join(a, b, ...) joins text; days(dateA, dateB) counts days', 'Also Math.Abs, Math.Round, Math.Min, Math.Max and Excel-style ROUND, ABS, MIN, MAX, SUM, IF'] },
  { title: 'Rows of a list', items: ['{{nodes.po.output.lines}}.Sum(r => r.Price * r.Quantity)', '.Count(), .Average(r => r.Field), .Any(r => ...), .All(r => ...)', '{{nodes.po.output.lines}}[0].Field reads one row'] },
  { title: 'Text helpers', items: ['.ToUpper(), .ToLower(), .Trim(), .ToString("0.00")', 'string.Join(", ", a, b)'] },
];

/**
 * The word shown for a line's inferred type.
 * @param type The inferred type.
 * @returns A plain word.
 */
function typeLabel(type: ExprType | null): string {
  switch (type) {
    case 'number': return 'number';
    case 'text': return 'text';
    case 'bool': return 'yes or no';
    case 'date': return 'date';
    case 'any': return 'known when it runs';
    default: return '';
  }
}

/**
 * Shows one result value as text: yes/no for a boolean, the exact canonical text otherwise.
 * @param value The value.
 * @returns The text.
 */
function valueText(value: Scalar): string {
  return value.t === 'bool' ? (value.v ? 'yes' : 'no') : canonical(value);
}

/**
 * The calculate panel. See the file header for what it holds.
 * @param props The node, the change callback and the data-flow context for the binding picker.
 * @returns The panel.
 * @remarks Steps: parse the text on every render of a change (memoised), draw the editor with the error underline of each bad line, list the outputs and errors, and (when the sample section is open) evaluate the typed sample values with the same engine.
 */
export function CalculateEditor({ node, onPropertyChange, graph, registry, assets, contracts }: CalculateEditorProps) {
  const baseId = useId();
  const inputId = `prop-${node.nodeId}-${VALUES_KEY}`;
  const text = node.properties[VALUES_KEY] ?? '';
  const textRef = useRef<HTMLTextAreaElement | null>(null);
  const overlayRef = useRef<HTMLDivElement | null>(null);
  const gutterRef = useRef<HTMLDivElement | null>(null);
  /** Where the caret was last seen in the text area (null until the person has used it, then insertion goes to the end). */
  const caretRef = useRef<{ start: number; end: number } | null>(null);
  const [trying, setTrying] = useState(false);
  const [samples, setSamples] = useState<Record<string, string>>({});

  const parsed = useMemo(() => parseExpressions(text), [text]);
  const physicalLines = useMemo(() => (text === '' ? [''] : text.split('\n')), [text]);
  const errorByLine = useMemo(() => {
    const map = new Map<number, number>();
    for (const d of parsed.diagnostics) if (d.error && !map.has(d.line)) map.set(d.line, d.error.column);
    return map;
  }, [parsed]);
  const references = useMemo(() => Array.from(new Set(findBindingUses(text).map((u) => u.reference))), [text]);
  const hasContent = text.trim() !== '';

  /** Evaluates the typed sample values (only while the section is open). */
  const sampleResult = useMemo(() => {
    if (!trying || !hasContent) return null;
    const bindings = new Map<string, BindingValue>();
    for (const ref of references) {
      const value = parseSampleValue(samples[ref] ?? '');
      if (value !== null) bindings.set(ref, value);
    }
    return evaluateExpressions(text, bindings);
  }, [trying, hasContent, references, samples, text]);

  /** Keeps the coloured copy and the line numbers lined up with the text area when it scrolls. */
  const syncScroll = (e: UIEvent<HTMLTextAreaElement>) => {
    const { scrollTop, scrollLeft } = e.currentTarget;
    if (overlayRef.current) {
      overlayRef.current.scrollTop = scrollTop;
      overlayRef.current.scrollLeft = scrollLeft;
    }
    if (gutterRef.current) gutterRef.current.scrollTop = scrollTop;
  };

  /** Inserts a binding at the caret (or at the end when the text area has not been used). */
  const insertBinding = (binding: string) => {
    const start = Math.min(caretRef.current?.start ?? text.length, text.length);
    const end = Math.min(caretRef.current?.end ?? text.length, text.length);
    onPropertyChange(VALUES_KEY, text.slice(0, start) + binding + text.slice(end));
  };

  const rows = Math.min(Math.max(physicalLines.length, 4), 12);
  const outputs = parsed.diagnostics.filter((d) => d.error === null && d.name !== null);
  const errors = parsed.diagnostics.filter((d) => d.error !== null);

  return (
    <div className="flex flex-col gap-2" data-testid="calculate-editor">
      <label htmlFor={inputId} className="text-xs text-ink-soft">
        Values to calculate
        <span className="text-danger"> *</span>
      </label>

      <div className="flex border border-border rounded-sm bg-surface font-mono text-xs leading-5 focus-within:ring-2 focus-within:ring-focus">
        <div ref={gutterRef} aria-hidden="true" data-testid="calculate-gutter" className="select-none overflow-hidden bg-surface-2 py-1 pl-1 pr-2 text-right text-ink-muted">
          {physicalLines.map((_, i) => (
            <div key={i} className={errorByLine.has(i + 1) ? 'font-semibold text-danger' : undefined} data-testid={errorByLine.has(i + 1) ? `calculate-gutter-error-${i + 1}` : undefined}>
              {errorByLine.has(i + 1) ? '!' : ''}
              {i + 1}
            </div>
          ))}
        </div>
        <div className="relative min-w-0 flex-1">
          <div ref={overlayRef} aria-hidden="true" data-testid="calculate-overlay" className="pointer-events-none absolute inset-0 overflow-hidden whitespace-pre px-2 py-1">
            {physicalLines.map((line, i) => (
              <div key={i} className="min-h-5">
                {lineSegments(line, errorByLine.get(i + 1) ?? null).map((seg, j) => (
                  <span key={j} className={`${TOKEN_CLASS[seg.kind]}${seg.error ? ' underline decoration-wavy decoration-danger underline-offset-2' : ''}`}>
                    {seg.text}
                  </span>
                ))}
              </div>
            ))}
          </div>
          <textarea
            id={inputId}
            ref={textRef}
            value={text}
            rows={rows}
            wrap="off"
            spellCheck={false}
            autoCapitalize="off"
            autoCorrect="off"
            aria-describedby={`${baseId}-check`}
            aria-invalid={errors.length > 0}
            placeholder={'total = price * quantity\nwithinTolerance = abs(variance) <= 0.5'}
            className="relative block w-full resize-none overflow-auto whitespace-pre bg-transparent px-2 py-1 font-mono text-xs leading-5 text-transparent caret-ink outline-none placeholder:text-ink-muted"
            onChange={(e: ChangeEvent<HTMLTextAreaElement>) => {
              caretRef.current = { start: e.target.selectionStart, end: e.target.selectionEnd };
              onPropertyChange(VALUES_KEY, e.target.value);
            }}
            onSelect={(e) => {
              caretRef.current = { start: e.currentTarget.selectionStart, end: e.currentTarget.selectionEnd };
            }}
            onScroll={syncScroll}
          />
        </div>
      </div>

      {graph && registry && (
        <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={inputId} buttonLabel="Insert value from a step" onInsert={insertBinding} />
      )}

      <section id={`${baseId}-check`} aria-label="Live check" role="status" aria-live="polite" className="flex flex-col gap-1 rounded-sm border border-line bg-surface-2 p-2" data-testid="calculate-live-check">
        <h4 className="text-[10px] font-semibold uppercase tracking-wide text-ink-muted">Live check</h4>
        {!hasContent && <p className="text-xs text-ink-muted">Write one value per line, for example total = price * quantity. Each line becomes an output you can use in later steps.</p>}
        {outputs.length > 0 && (
          <ul className="flex flex-col gap-0.5" aria-label="Outputs">
            {outputs.map((d) => (
              <li key={d.line} className="flex items-baseline justify-between gap-2 text-xs" data-testid={`calculate-output-${d.name}`}>
                <span className="font-mono text-ink">{d.name}</span>
                <span className="text-ink-soft">{typeLabel(d.outputType)}</span>
              </li>
            ))}
          </ul>
        )}
        {errors.length > 0 && (
          <ul className="flex flex-col gap-1" aria-label="Problems">
            {errors.map((d) => (
              <li key={d.line} className="rounded-sm bg-danger-tint px-2 py-1 text-xs text-danger" data-testid={`calculate-error-${d.line}`}>
                <span className="font-semibold">Line {d.line}, column {d.error!.column}.</span>{' '}
                <span>{messageWithoutSuggestion(d.error!.message, d.error!.suggestion)}</span>
                {d.error!.suggestion !== null && <span className="block italic">{d.error!.suggestion}</span>}
              </li>
            ))}
          </ul>
        )}
        {hasContent && errors.length === 0 && <p className="text-xs text-ink-muted" data-testid="calculate-check-ok">Every line is valid. A value that depends on a step is checked when the workflow runs.</p>}
      </section>

      <div className="flex flex-col gap-2">
        <button type="button" aria-expanded={trying} aria-controls={`${baseId}-try`} onClick={() => setTrying((t) => !t)} className="btn-secondary btn-sm self-start">
          Try it with sample values
        </button>
        {trying && (
          <section id={`${baseId}-try`} aria-label="Try it with sample values" className="flex flex-col gap-2 rounded-sm border border-line p-2" data-testid="calculate-try">
            {!hasContent && <p className="text-xs text-ink-muted">Write a line above first.</p>}
            {hasContent && references.length === 0 && <p className="text-xs text-ink-muted">These lines read nothing from earlier steps, so the result below is what the step would give.</p>}
            {references.length > 0 && (
              <div className="flex flex-col gap-1">
                <p className="text-xs text-ink-muted">Type a sample for each value the lines read. A number such as 12.50, true or false, text, or a list of rows such as [&#123;&quot;Price&quot;: 2.5, &quot;Qty&quot;: 4&#125;]. Samples stay in your browser and are never read as expressions.</p>
                {references.map((ref, i) => {
                  const sampleId = `${baseId}-sample-${i}`;
                  return (
                    <div key={ref} className="flex flex-col gap-0.5">
                      <label htmlFor={sampleId} className="font-mono text-[11px] text-ink-soft">{`{{${ref}}}`}</label>
                      <input id={sampleId} type="text" value={samples[ref] ?? ''} spellCheck={false} onChange={(e) => setSamples((s) => ({ ...s, [ref]: e.target.value }))} className="rounded-sm border border-border bg-surface px-2 py-1 font-mono text-xs text-ink" />
                    </div>
                  );
                })}
              </div>
            )}
            {sampleResult && sampleResult.succeeded && (
              <table className="w-full text-xs" aria-label="Sample results" data-testid="calculate-sample-results">
                <thead>
                  <tr className="text-left text-ink-muted"><th className="pr-2 font-semibold">Name</th><th className="font-semibold">Value</th></tr>
                </thead>
                <tbody>
                  {sampleResult.values.map((v) => (
                    <tr key={v.name} className="border-t border-line">
                      <td className="py-0.5 pr-2 font-mono text-ink">{v.name}</td>
                      <td className="py-0.5 font-mono text-ink" data-testid={`calculate-sample-${v.name}`}>{valueText(v.value)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            {sampleResult && !sampleResult.succeeded && sampleResult.failure && (
              <p role="alert" className="rounded-sm bg-danger-tint px-2 py-1 text-xs text-danger" data-testid="calculate-sample-error">
                {sampleResult.failure.message}
              </p>
            )}
          </section>
        )}
      </div>

      <details className="rounded-sm border border-line p-2 text-xs text-ink-soft" data-testid="calculate-vocabulary">
        <summary className="cursor-pointer text-ink">What you can use</summary>
        <div className="mt-2 flex flex-col gap-2">
          {CALCULATE_VOCABULARY.map((group) => (
            <div key={group.title}>
              <h4 className="text-[10px] font-semibold uppercase tracking-wide text-ink-muted">{group.title}</h4>
              <ul className="list-disc pl-4">
                {group.items.map((item) => (
                  <li key={item} className="font-mono">{item}</li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      </details>

      <p className="text-xs text-ink-muted" data-testid="calculate-failure-note">
        A failing line stops the step. To carry on when a calculation fails, add an On error line from this step.
      </p>
      <p className="text-xs text-ink-muted">At most 50 lines, 2,000 characters per line, and 64 different values from the run per step.</p>
    </div>
  );
}

/**
 * Removes the suggestion sentence from the end of a message, so the panel can show it on its own line.
 * @param message The engine's message ("Line n: body. suggestion").
 * @param suggestion The suggestion, or null.
 * @returns The message without the "Line n: " prefix and without the suggestion.
 */
function messageWithoutSuggestion(message: string, suggestion: string | null): string {
  let body = message.replace(/^Line \d+: /, '');
  if (suggestion !== null && body.endsWith(' ' + suggestion)) body = body.slice(0, body.length - suggestion.length - 1);
  return body;
}
