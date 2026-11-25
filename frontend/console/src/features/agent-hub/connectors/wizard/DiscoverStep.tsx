/**
 * File: DiscoverStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 4 of the wizard: what can this connection read? The options come from
 * the type's registration (`discover`), so an engine declares its own. REST offers "From a sample request", "Import a
 * spec" (a file, or a link fetched by the Runner) and "Add manually"; each feeds the same list of chosen operations with
 * tick boxes. An imported spec replaces hand-added operations (the server takes one or the other), with a clear way to
 * drop it. For a type whose discovery has no Console panel yet (a database, storage or MCP engine that is not enabled)
 * the step says so in words instead of showing a broken control. A database type (option `tables`, part B) shows the "Tables and
 * views" panel instead: a discovery job in the Runner and a tick box per table or view.
 * Updated 2026-11-25 (build-setup-getting-started): `beforeRun` (the wizard's early submit) is passed to the tables and folders panels.
 */
import { useState } from 'react';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button } from '@/shared/ui';
import type { FrameworkFailure } from '../connectorDisplay';
import { ImportSpecPanel, type ImportedSpec } from './ImportSpecPanel';
import { MailboxFoldersPanel } from './MailboxPanels';
import { ManualPanel } from './ManualPanel';
import { RelationalTablesPanel, type RelationalDiscoverState } from './RelationalTablesPanel';
import { SampleRequestPanel } from './SampleRequestPanel';
import { manifestOperationRows, type ChosenOperation, type DetailsValues } from './wizardModel';

/** An imported spec held by the wizard: the manifest text, the keys still ticked, and the importer's notes. */
export interface ImportedState {
  manifestJson: string;
  keep: ReadonlySet<string>;
  warnings: string[];
  skipped: { name: string; reason: string }[];
}

/** The discover keys this Console has a panel for. */
const KNOWN_PANELS = new Set(['sampleRequest', 'importSpec', 'importUrl', 'manual']);

/**
 * The Discover step.
 * @param props The card, the Details values, the saved ids, the chosen operations and the imported spec with their setters, and the poll interval.
 * @returns The option buttons, the open option's panel and the list of what is chosen.
 * @remarks
 * Steps:
 * 1. Offer one button per `discover` option of the type; the open one shows its panel (`importUrl` shares the import panel).
 * 2. A sample operation or a manual one is added to the list (a repeated key replaces the old row).
 * 3. An import fills the imported state with every operation ticked; the user unticks what to leave out.
 * 4. The chosen list shows operations with a Remove button, or the import's tick boxes; with nothing chosen the Review step will save the platform's one default read of the base URL.
 */
export function DiscoverStep({
  card,
  values,
  connectionId,
  revisionId,
  operations,
  imported,
  onOperations,
  onImported,
  tables = null,
  onTables,
  pollMs,
  beforeRun,
}: {
  card: ConnectionTypeCard;
  values: DetailsValues;
  connectionId: string;
  revisionId: string;
  operations: readonly ChosenOperation[];
  imported: ImportedState | null;
  onOperations(ops: ChosenOperation[]): void;
  onImported(state: ImportedState | null): void;
  /** A database type's discovery state (the finished job, its items and the ticks). */
  tables?: RelationalDiscoverState | null;
  onTables?(state: RelationalDiscoverState | null): void;
  pollMs?: number;
  /** The wizard's early-submit call, run before a login-using discovery (null result means go on). */
  beforeRun?: () => Promise<FrameworkFailure | null>;
}) {
  const [open, setOpen] = useState<string | null>(null);
  const baseUrl = (values.baseUrl ?? '').trim();
  const scope = (values.scope ?? '').trim() || null;
  const hasTables = card.discover.some((o) => o.key === 'tables');
  const hasFolders = card.engine === 'Mailbox' && card.discover.some((o) => o.key === 'folders');
  const options = card.discover.filter((o) => o.key !== 'tables');
  const unsupported = options.filter((o) => !KNOWN_PANELS.has(o.key));

  /** Adds or replaces one operation. */
  function add(op: ChosenOperation) {
    onOperations([...operations.filter((o) => o.key !== op.key), op]);
  }

  /** Receives an import. */
  function received(spec: ImportedSpec) {
    onImported({ manifestJson: spec.manifestJson, keep: new Set(manifestOperationRows(spec.manifestJson).map((r) => r.key)), warnings: spec.warnings, skipped: spec.skipped });
    setOpen(null);
  }

  if (hasFolders) {
    return (
      <div className="flex flex-col gap-4" data-testid="discover-step">
        <MailboxFoldersPanel connectionId={connectionId} pollMs={pollMs} scopeName={values.scope} beforeRun={beforeRun} />
      </div>
    );
  }

  if (hasTables && onTables) {
    return (
      <div className="flex flex-col gap-4" data-testid="discover-step">
        <p className="text-sm text-ink-soft">Choose what this connection can read. You can come back and change it later; the choice is approved together with the connection.</p>
        <RelationalTablesPanel connectionId={connectionId} state={tables} onState={onTables} pollMs={pollMs} scopeName={values.scope} beforeRun={beforeRun} />
      </div>
    );
  }

  const rows = imported ? manifestOperationRows(imported.manifestJson) : [];

  return (
    <div className="flex flex-col gap-4" data-testid="discover-step">
      <p className="text-sm text-ink-soft">Choose what this connection can read. Tick the items you want; you can come back and change them later.</p>
      <div role="group" aria-label="How to discover" className="grid grid-cols-1 gap-2 sm:grid-cols-3">
        {options.map((o) => (
          <button
            key={o.key}
            type="button"
            aria-pressed={open === o.key}
            disabled={!KNOWN_PANELS.has(o.key)}
            onClick={() => setOpen(open === o.key ? null : o.key)}
            className={`flex flex-col gap-1 rounded-md border p-3 text-left disabled:opacity-60 ${open === o.key ? 'border-accent bg-accent-tint' : 'border-line bg-surface hover:border-accent'}`}
          >
            <span className="text-sm font-medium text-ink">{o.label}</span>
            <span className="text-xs text-ink-muted">{o.description}</span>
          </button>
        ))}
      </div>
      {unsupported.length > 0 && <p className="text-xs text-ink-muted">{`Discovery for ${card.displayName} (${unsupported.map((o) => o.label).join(', ')}) is shown here once its engine is enabled.`}</p>}
      {options.length === 0 && <p className="text-sm text-ink-soft">This type has no discovery step.</p>}

      {open === 'sampleRequest' && <SampleRequestPanel connectionId={connectionId} revisionId={revisionId} baseUrl={baseUrl} scope={scope} onAdd={add} pollMs={pollMs} />}
      {(open === 'importSpec' || open === 'importUrl') && <ImportSpecPanel connectionId={connectionId} onImported={received} pollMs={pollMs} />}
      {open === 'manual' && <ManualPanel onAdd={add} />}

      <section aria-label="Chosen items" className="flex flex-col gap-2">
        <h3 className="font-display text-base font-semibold text-ink">What this connection will read</h3>
        {imported ? (
          <div className="flex flex-col gap-2" data-testid="imported-list">
            <Alert tone="info" title="Using the imported spec">
              Operations added by hand or from a sample are not used while a spec is imported.
            </Alert>
            {imported.warnings.length > 0 && (
              <ul className="list-disc pl-5 text-xs text-ink-soft">
                {imported.warnings.map((w) => (
                  <li key={w}>{w}</li>
                ))}
              </ul>
            )}
            {imported.skipped.length > 0 && (
              <p className="text-xs text-ink-muted">{`Left out by the importer: ${imported.skipped.map((s) => `${s.name} (${s.reason})`).join('; ')}`}</p>
            )}
            <ul className="flex flex-col gap-1">
              {rows.map((r) => (
                <li key={r.key}>
                  <label className="flex items-center gap-2 text-sm text-ink">
                    <input
                      type="checkbox"
                      checked={imported.keep.has(r.key)}
                      onChange={(e) => {
                        const keep = new Set(imported.keep);
                        if (e.target.checked) keep.add(r.key);
                        else keep.delete(r.key);
                        onImported({ ...imported, keep });
                      }}
                    />
                    <span className="font-mono text-xs">{`${r.method} ${r.path}`}</span>
                    <span>{r.displayName}</span>
                  </label>
                </li>
              ))}
            </ul>
            <div>
              <Button variant="ghost" size="sm" onClick={() => onImported(null)}>
                Drop the imported spec
              </Button>
            </div>
          </div>
        ) : operations.length === 0 ? (
          <p className="text-sm text-ink-soft">Nothing chosen yet. If you choose nothing, the connection will read just its base URL.</p>
        ) : (
          <ul className="flex flex-col gap-1" data-testid="chosen-list">
            {operations.map((o) => (
              <li key={o.key} className="flex items-center gap-2 text-sm text-ink">
                <input type="checkbox" checked aria-label={`${o.displayName} is chosen`} onChange={() => onOperations(operations.filter((x) => x.key !== o.key))} />
                <span className="font-mono text-xs">{`${o.method} ${o.path}`}</span>
                <span>{o.displayName}</span>
                <Button variant="danger-text" size="sm" aria-label={`Remove ${o.displayName}`} onClick={() => onOperations(operations.filter((x) => x.key !== o.key))}>
                  Remove
                </Button>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}
