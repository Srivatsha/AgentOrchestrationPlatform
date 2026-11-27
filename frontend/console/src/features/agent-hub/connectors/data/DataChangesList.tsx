/**
 * File: DataChangesList.tsx
 * Added 2026-11-27 (build-project-connections-b, B4; design D7). What the approver reads on the Approval tab of a relational
 * connection: a plain list of the data items that were added, changed or removed. A query shows its name, description, the full
 * SQL (read-only, monospace), its inputs with types and required flags, its output columns, what it reads, and whether the exact
 * text was test-run. A table that gains columns says how many project links picked it; a removed row lists the tools pinned to a
 * version that still holds it. Everything is rendered as text. The SQL arrives only for callers who may see it (otherwise null).
 */
import type { OperationDiff } from '@/shared/api/IConnectionWizardClient';
import { formatWhen } from '../connectorDisplay';
import { REMOVED_TOOLTIP, dataKindLabel, parameterTypeWords } from './dataWords';

/** The mark and word of a change, so a change is never colour alone. */
const CHANGE_WORD: Record<string, string> = { added: '+ Added', changed: '~ Changed', removed: '- Removed' };

/** Row tint of a change. */
const CHANGE_TINT: Record<string, string> = { added: 'bg-success-tint', changed: 'bg-warning-tint', removed: 'bg-danger-tint' };

/**
 * One item of the list.
 * @param props The operation diff.
 * @returns A bordered block with the change word, the item and its details.
 */
function DataChange({ op }: { op: OperationDiff }) {
  const isQuery = op.kind === 'approvedQuery' || (op.sql !== undefined && op.sql !== null);
  const label = op.kindLabel ?? (op.kind === 'approvedQuery' ? 'Query' : dataKindLabel(op.objectKind ?? 'tableOrView'));
  return (
    <li className={`rounded-md border border-line p-3 ${CHANGE_TINT[op.change] ?? ''}`} data-testid={`data-change-${op.key}`} data-change={op.change}>
      <p className="text-sm">
        <span className="font-semibold text-ink">{CHANGE_WORD[op.change] ?? op.change}</span>
        <span className="ml-2 font-medium text-ink">{op.displayName ?? op.key}</span>
        <span className="ml-2 text-xs text-ink-soft">{label}</span>
        {op.schemaObject && <span className="ml-2 font-mono text-xs text-ink-soft">{op.schemaObject}</span>}
        <span className="ml-2 font-mono text-xs text-ink-muted">{op.key}</span>
      </p>
      {op.description && <p className="mt-1 text-sm text-ink-soft">{op.description}</p>}
      {op.columnsAdded && op.columnsAdded.columns.length > 0 && (
        <p className="mt-1 text-sm font-medium text-ink" data-testid="columns-added">
          {`Adds columns ${op.columnsAdded.columns.join(', ')} to ${op.displayName ?? op.key}, which ${op.columnsAdded.linkCount} project ${op.columnsAdded.linkCount === 1 ? 'link' : 'links'} picked.`}
        </p>
      )}
      {op.change !== 'removed' && isQuery && (
        <div className="mt-2 flex flex-col gap-2 text-sm">
          {op.sql ? (
            <pre className="max-h-64 overflow-auto whitespace-pre-wrap break-words rounded-sm border border-line bg-surface p-2 font-mono text-xs text-ink" data-testid={`sql-${op.key}`} aria-label={`Query text of ${op.displayName ?? op.key}`}>
              {op.sql}
            </pre>
          ) : (
            <p className="text-xs text-ink-muted">The query text is shown to people who manage or publish connectors.</p>
          )}
          <div>
            <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Inputs</span>
            {op.parameters && op.parameters.length > 0 ? (
              <ul className="list-disc pl-5 font-mono text-xs">
                {op.parameters.map((p) => (
                  <li key={p.name}>{`@${p.name}: ${parameterTypeWords(p.type)}, ${p.required ? 'required' : 'optional'}`}</li>
                ))}
              </ul>
            ) : (
              <p className="text-xs text-ink-soft">None.</p>
            )}
          </div>
          <div>
            <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Output columns</span>
            {op.columns && op.columns.length > 0 ? (
              <p className="font-mono text-xs">{op.columns.map((c) => `${c.name} (${c.type}${c.sensitive ? ', sensitive' : ''})`).join(', ')}</p>
            ) : (
              <p className="text-xs text-ink-soft">None declared.</p>
            )}
          </div>
          {op.readsFrom && op.readsFrom.length > 0 && (
            <div>
              <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Reads from</span>
              <p className="font-mono text-xs">{op.readsFrom.join(', ')}</p>
            </div>
          )}
          <p className="text-xs font-medium text-ink" data-testid={`tested-${op.key}`}>
            {op.testedAt ? `Test-run: yes, ${formatWhen(op.testedAt)}` : 'Not test-run'}
          </p>
        </div>
      )}
      {op.change === 'removed' && (
        <div className="mt-1 text-sm text-ink-soft" data-testid={`removed-${op.key}`}>
          {op.pinnedTools && op.pinnedTools.length > 0 ? (
            <p>
              {`Tools pinned to a version that still holds this keep running it: ${op.pinnedTools.map((t) => `${t.name} (version ${t.version})`).join(', ')}.`} {REMOVED_TOOLTIP}
            </p>
          ) : (
            <p>{`No tool is pinned to it. ${REMOVED_TOOLTIP}`}</p>
          )}
        </div>
      )}
    </li>
  );
}

/**
 * The plain list of data changes.
 * @param props The operations of the submission's definition diff.
 * @returns The list of added, changed and removed items, or a sentence when no item changed.
 */
export function DataChangesList({ operations }: { operations: OperationDiff[] }) {
  const changed = operations.filter((o) => o.change === 'added' || o.change === 'changed' || o.change === 'removed');
  return (
    <div className="flex flex-col gap-2" data-testid="data-changes">
      <h4 className="text-sm font-semibold text-ink">Data changes</h4>
      {changed.length === 0 ? (
        <p className="text-sm text-ink-soft">No table, view or query changes.</p>
      ) : (
        <ul className="flex flex-col gap-2">
          {changed.map((op) => (
            <DataChange key={op.key} op={op} />
          ))}
        </ul>
      )}
    </div>
  );
}
