/**
 * File: ReviewStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 5 of the wizard: a plain summary of what will be saved (type, name,
 * address, the credential NAME and how it is sent, and what the connection will read), a note that tools are generated
 * AFTER approval (a draft tool needs an approved connection, so the choice is offered on the connection's Tools tab),
 * and the two ways out: Save draft (keep working later) and Submit for approval (a second person with publish rights
 * approves the connection, which publishes its generated definition in the same step). After a submit it says who
 * decides next and what happens, and links to the connection. Part B: a data engine's adapter supplies the summary rows (SQL Server:
 * server and port, database, encryption, cost guard) and the tables ticked in Discover are listed as what will be read.
 * Updated 2026-11-26 (build-browser-connection-wizard): an adapter can word "no login" (Browser: "No sign-in (the start page is public)") and the Credential row says "login" for Browser.
 * Updated 2026-11-20 (build-console-polish): the summary sits on a card so it reads as one short list to check before submitting.
 * Updated 2026-11-20 (part 2b): a relational connection with nothing ticked (and no real item already saved) cannot be submitted; the step says
 * "Choose at least one table or view in Discover" with a button that goes to Discover.
 * Updated 2026-12-02 (build-simple-approvals): an optional "Link to a project" section (`linkSection`) sits above the buttons; Submit waits while a ticked link is unfinished; the outcome says the link is approved in the same step.
 * Updated 2026-11-20 (part 2a): a one-sentence lead says what to do here and the "nothing chosen" hint is shorter. Steps, rows, buttons and every rule are unchanged.
 */
import type { ReactNode } from 'react';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button } from '@/shared/ui';
import { TypeIcon } from '@/shared/ui/typeIcons/typeIcons';
import type { RelationalDiscoverState } from './RelationalTablesPanel';
import { adapterFor } from './typeAdapters';
import { CHOOSE_ITEM_MESSAGE, manifestOperationRows, type AuthChoice, type ChosenOperation, type DetailsValues } from './wizardModel';

/**
 * The Review step.
 * @param props The card, values, auth choice, chosen operations, the imported manifest and kept keys, the busy flag, the outcome (saved or submitted) and the callbacks.
 * @returns The summary, the tools note, the buttons and the outcome message.
 * @remarks Steps: list what will be read (the ticked import rows, the chosen operations, or the one default read of the base URL); explain tools come after approval; Save draft and Submit are disabled while a call is in flight; after a submit the outcome offers Open connection.
 */
export function ReviewStep({
  card,
  values,
  auth,
  operations,
  imported,
  tables = null,
  busy,
  outcome,
  onSave,
  onSubmit,
  onOpen,
  existingItems = false,
  onDiscover,
  linkSection = null,
  linkIncomplete = false,
  linked = false,
}: {
  /** The optional "Link to a project" picks, drawn above the buttons (build-simple-approvals). */
  linkSection?: ReactNode;
  /** True while the picks of a ticked link are unfinished: Submit waits. */
  linkIncomplete?: boolean;
  /** True when the submit carried a project link (the outcome then says one approval covers both). */
  linked?: boolean;
  /** True when the resumed draft's definition already holds a real table or view (not only the placeholder). */
  existingItems?: boolean;
  /** Goes back to the Discover step (offered with the "choose a table" message). */
  onDiscover?(): void;
  card: ConnectionTypeCard;
  values: DetailsValues;
  auth: AuthChoice;
  operations: readonly ChosenOperation[];
  imported: { manifestJson: string; keep: ReadonlySet<string> } | null;
  tables?: RelationalDiscoverState | null;
  busy: boolean;
  outcome: 'saved' | 'submitted' | null;
  onSave(): void;
  onSubmit(): void;
  onOpen(): void;
}) {
  const scope = (values.scope ?? '').trim();
  const adapter = adapterFor(card);
  const ticked = tables ? tables.items.filter((i) => tables.keys.includes(i.key)).map((i) => `${i.schema}.${i.object}`) : [];
  const reads = adapter ? ticked : imported ? manifestOperationRows(imported.manifestJson).filter((r) => imported.keep.has(r.key)).map((r) => `${r.method} ${r.path}  ${r.displayName}`) : operations.map((o) => `${o.method} ${o.path}  ${o.displayName}`);
  const needsItem = card.engine === 'Relational' && ticked.length === 0 && !existingItems;
  const rows: [string, string][] = [
    ['Name', (values.name ?? '').trim()],
    ...(adapter ? adapter.reviewRows(values) : ([['Address', (values.baseUrl ?? '').trim()]] as [string, string][])),
    ['Credential', scope === '' ? (adapter ? (adapter.noCredentialText ?? 'None chosen yet') : 'None (an open API)') : `${scope} (${card.engine === 'HttpApi' ? (auth.type === 'apiKey' ? `API key in the ${auth.headerName} header` : auth.type === 'basic' ? 'basic' : 'bearer token') : (adapter?.credentialNoun ?? 'database login')}). The secret stays in the vault.`],
  ];
  const note = adapter?.reviewNote === undefined ? { title: 'Tools come after approval', text: "Once a second person approves this connection, you can generate draft tools for what it reads from the connection's Tools tab. Nothing here can be used by a tool until then." } : adapter.reviewNote;
  return (
    <div className="flex flex-col gap-4" data-testid="review-step">
      <div className="flex items-center gap-2">
        <TypeIcon iconKey={card.iconKey} size={24} />
        <h3 className="font-display text-lg font-semibold text-ink">{card.displayName}</h3>
      </div>
      <p className="text-sm text-ink-soft">Check this over. Submit it when it looks right, and a second person approves it before anything can use it.</p>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-2 rounded-lg border border-line bg-section-head p-4 text-sm sm:grid-cols-[10rem_1fr]">
        {rows.map(([k, v]) => (
          <div key={k} className="contents">
            <dt className="text-ink-soft">{k}</dt>
            <dd className="break-all text-ink">{v}</dd>
          </div>
        ))}
        {!adapter?.hidesReads && (
          <>
            <dt className="text-ink-soft">Will read</dt>
            <dd className="text-ink">
              {reads.length === 0 ? (
                <span>{adapter ? 'Nothing chosen yet. Go back to Discover and tick at least one table or view. You need one to submit.' : 'Just the base URL (one default read). You can add more later.'}</span>
              ) : (
                <ul className="list-disc pl-5 font-mono text-xs">
                  {reads.map((r) => (
                    <li key={r}>{r}</li>
                  ))}
                </ul>
              )}
            </dd>
          </>
        )}
      </dl>
      {outcome !== 'submitted' && linkSection}
      {note && (
        <Alert tone="info" title={note.title}>
          {note.text}
        </Alert>
      )}
      {outcome === 'submitted' ? (
        <Alert tone="success" title="Submitted for approval">
          Another person with publish rights must approve this connection before it can be used (if your tenant does not require a second person, you can approve it yourself). They will see exactly what you see here. Until then it stays a draft.
          {linked && <span className="mt-1 block">The project link you chose is approved in the same step.</span>}
          <span className="ml-2">
            <Button size="sm" onClick={onOpen}>
              Open connection
            </Button>
          </span>
        </Alert>
      ) : (
        <div className="flex flex-wrap items-center gap-2">
          <Button disabled={busy} onClick={onSave}>
            Save draft
          </Button>
          <Button variant="primary" disabled={busy || needsItem || linkIncomplete} onClick={onSubmit}>
            Submit for approval
          </Button>
          {linkIncomplete && (
            <span role="status" className="text-sm text-ink" data-testid="link-incomplete-message">
              Finish choosing the project link, or untick it.
            </span>
          )}
          {needsItem && (
            <span role="alert" className="flex items-center gap-2 text-sm text-ink" data-testid="choose-item-message">
              {`${CHOOSE_ITEM_MESSAGE}.`}
              {onDiscover && (
                <Button size="sm" onClick={onDiscover}>
                  Go to Discover
                </Button>
              )}
            </span>
          )}
          {outcome === 'saved' && <span role="status" className="text-xs text-ink-muted">Draft saved.</span>}
        </div>
      )}
    </div>
  );
}
