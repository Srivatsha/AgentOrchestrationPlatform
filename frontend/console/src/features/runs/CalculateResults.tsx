/**
 * File: CalculateResults.tsx
 * Added 2026-11-30 (build-calculate-step). The run page's step detail for a Calculate step (`transform.calculate`): a small table of what the step calculated,
 * one row per named value (name, value), in the order of the lines. Results only: the expressions are not shown here (they stay in the step's Input, where the
 * existing step details show them). Numbers are shown exactly as the step wrote them (the output text is read with a reader that keeps number text, so a
 * money amount never goes through a float), a boolean reads yes or no, and dates and text are shown as given (dates are ISO 8601 text). Every value is plain text:
 * React text nodes only, never HTML and never a link, so a value that looks like markup or a formula is shown exactly as typed.
 */
import { readCalculateOutput, type ResultRow } from '@/features/studio/domain/calculate/exactJson';

/** The node type id of the Calculate step. */
export const CALCULATE_NODE_TYPE = 'transform.calculate';

/**
 * Reads a Calculate step's results out of its output text.
 * @param nodeType The step's node type id.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the text; it is then not valid JSON and is never read.
 * @returns The rows (possibly none), or null when this is not a Calculate step or the text is absent, shortened or not a JSON object.
 * @remarks Steps: refuse other node types, absent and shortened text; read the object with exact numbers; return its entries in order.
 */
export function parseCalculateResults(nodeType: string, output: string | null, shortened: boolean): ResultRow[] | null {
  if (nodeType !== CALCULATE_NODE_TYPE || output === null || shortened) return null;
  return readCalculateOutput(output);
}

/**
 * The results table of a Calculate step.
 * @param props The rows from parseCalculateResults.
 * @returns A labelled section with a table of name and value, or a plain sentence when the step produced no values.
 */
export function CalculateResults({ rows }: { rows: readonly ResultRow[] }) {
  return (
    <section className="flex flex-col gap-1" data-testid="drawer-calculate-results">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Calculated values</h4>
      {rows.length === 0 ? (
        <p className="text-ink-soft" data-testid="drawer-calculate-none">The step calculated no values.</p>
      ) : (
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Values calculated by this step</caption>
          <thead>
            <tr className="text-xs text-ink-muted">
              <th scope="col" className="pr-3 font-semibold">Name</th>
              <th scope="col" className="font-semibold">Value</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.name} className="border-t border-line" data-testid={`drawer-calculate-row-${row.name}`}>
                <th scope="row" className="py-1 pr-3 font-mono text-xs font-medium text-ink">{row.name}</th>
                <td className={`py-1 font-mono text-xs text-ink ${row.kind === 'number' ? 'text-right' : ''} break-all`} data-testid={`drawer-calculate-value-${row.name}`}>
                  {row.text}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
