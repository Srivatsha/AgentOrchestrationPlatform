/**
 * File: ConnectionWizard.tsx
 * Added 2026-11-19 (build-connection-wizard). The "Add connection" wizard of Agent Hub > Connections: five steps (Type,
 * Details, Test, Discover, Review) for every connection type, replacing the definition-first flow. The wizard holds the
 * whole draft in one place and talks to the server in two moments: leaving Details saves the connection as a Draft (one
 * transaction: an owned definition, its Draft version, the connection and its Draft revision), which Test and Discover
 * need (they run against that Draft); and Review saves the final choices and optionally submits for the one approval.
 * Tools are NOT generated here: a draft tool needs an approved connection, so the Review step explains that they are
 * offered on the Tools tab afterwards. The step list is an ordered list; a visited step can be reopened.
 * Part B (SQL Server): the type's adapter (`typeAdapters.ts`) maps the Details values to the save body (`relational`), the first save
 * carries the details only (a Draft with a placeholder that cannot be submitted), and the save after Discover also carries
 * `discovery` (the job and the ticked keys). Editing Details after a discovery clears it, since its ticks belonged to the old details.
 * Updated 2026-11-20 (build-console-polish): the steps keep their order and names; the step buttons use the shared disabled look,
 * the body sits on a raised card, and Back / Next live in the sticky action bar with "Step N of 5" beside them. No logic changed.
 */
import { useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button, StickyActionBar } from '@/shared/ui';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { DetailsStep } from './DetailsStep';
import { DiscoverStep, type ImportedState } from './DiscoverStep';
import type { RelationalDiscoverState } from './RelationalTablesPanel';
import { ReviewStep } from './ReviewStep';
import { TestStep } from './TestStep';
import { TypeStep } from './TypeStep';
import { DEFAULT_AUTH, WIZARD_STEPS, initialValues, keepManifestOperations, toSaveInput, validateDetails, validateOperations, type AuthChoice, type ChosenOperation, type DetailsValues, type WizardStepId } from './wizardModel';

/** What the wizard knows about the saved Draft. */
interface Saved {
  connectionId: string;
  revisionId: string;
}

/**
 * The wizard.
 * @param props `onClose` leaves the wizard; `onOpenConnection` opens the saved connection; `pollMs` is the test poll interval (tests shorten it).
 * @returns The step list, the open step, the refusal (if any) and the Back and Next buttons.
 * @remarks
 * Steps:
 * 1. Load the type cards. Choosing an available card sets its form values from the schema defaults.
 * 2. Next from Details checks the form, then saves the Draft (create the first time, update after). A refusal is worded and the user stays.
 * 3. Test is optional; Discover collects operations (or an imported spec); Next from Discover checks the operation rules.
 * 4. Review saves the final choices and either stops (Save draft) or submits for approval.
 * 5. A visited step can be reopened from the list; steps not reached yet cannot.
 */
export function ConnectionWizard({ onClose, onOpenConnection, pollMs }: { onClose(): void; onOpenConnection(connectionId: string): void; pollMs?: number }) {
  const { connectionWizardClient } = useClients();
  const types = useHubLoad(() => connectionWizardClient.listTypes(), [connectionWizardClient]);
  const [step, setStep] = useState<WizardStepId>('type');
  const [reached, setReached] = useState(0);
  const [card, setCard] = useState<ConnectionTypeCard | null>(null);
  const [values, setValues] = useState<DetailsValues>({});
  const [auth, setAuth] = useState<AuthChoice>(DEFAULT_AUTH);
  const [showProblems, setShowProblems] = useState(false);
  const [saved, setSaved] = useState<Saved | null>(null);
  const [operations, setOperations] = useState<ChosenOperation[]>([]);
  const [imported, setImported] = useState<ImportedState | null>(null);
  const [tables, setTables] = useState<RelationalDiscoverState | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [outcome, setOutcome] = useState<'saved' | 'submitted' | null>(null);

  const index = WIZARD_STEPS.findIndex((s) => s.id === step);
  const fields = card?.formSchema?.fields ?? [];
  const problems = useMemo(() => (card ? validateDetails(fields, values, card) : {}), [card, fields, values]);

  // Keep the focus heading's step announced: move reached forward whenever the user advances.
  useEffect(() => {
    setReached((r) => Math.max(r, index));
  }, [index]);

  /** Chooses an available type. */
  function choose(c: ConnectionTypeCard) {
    setCard(c);
    setValues(initialValues(c.formSchema?.fields ?? []));
    setAuth(DEFAULT_AUTH);
    setTables(null);
  }

  /** Takes edited Details values; a discovery made for the old details no longer applies, so it is cleared. */
  function changeValues(next: DetailsValues) {
    setValues(next);
    if (tables) setTables(null);
  }

  /** Saves the Draft with the current choices. */
  async function save(): Promise<Saved | null> {
    if (!card) return null;
    setBusy(true);
    setFailure(null);
    try {
      const body = toSaveInput(card, values, auth, operations, imported ? keepManifestOperations(imported.manifestJson, imported.keep) : null, tables && tables.keys.length > 0 ? { jobId: tables.jobId, keys: tables.keys } : null);
      const result = saved ? await connectionWizardClient.update(saved.connectionId, body) : await connectionWizardClient.create(body);
      const next = { connectionId: result.connectionId, revisionId: result.revisionId };
      setSaved(next);
      return next;
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'save this connection'));
      return null;
    } finally {
      setBusy(false);
    }
  }

  /** Goes to the next step after the checks of the current one. */
  async function next() {
    setFailure(null);
    if (step === 'type') {
      if (card) setStep('details');
    } else if (step === 'details') {
      setShowProblems(true);
      if (Object.keys(problems).length > 0) return;
      if (await save()) setStep('test');
    } else if (step === 'test') {
      setStep('discover');
    } else if (step === 'discover') {
      const found = validateOperations(operations);
      if (!imported && found.length > 0) {
        setFailure({ kind: 'validation', message: 'Fix these first.', reload: false, problems: found.map((m) => ({ path: '', message: m })) });
        return;
      }
      setStep('review');
    }
  }

  /** Goes to the step before. */
  function back() {
    setFailure(null);
    const prev = WIZARD_STEPS[index - 1];
    if (prev) setStep(prev.id);
  }

  /** Saves the final choices, and submits when asked. */
  async function finish(submit: boolean) {
    const result = await save();
    if (!result) return;
    if (!submit) {
      setOutcome('saved');
      return;
    }
    setBusy(true);
    try {
      await connectionWizardClient.submit(result.connectionId);
      setOutcome('submitted');
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'submit this connection'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label="Add connection" className="flex flex-col gap-4" data-testid="connection-wizard">
      <header className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-display text-xl font-semibold text-ink">Add connection</h2>
        <Button variant="ghost" size="sm" onClick={onClose}>
          Cancel
        </Button>
      </header>
      <ol aria-label="Steps" className="flex flex-wrap gap-2">
        {WIZARD_STEPS.map((s, i) => {
          const visited = i <= reached && (i === 0 || card !== null) && (i < 2 || saved !== null);
          return (
            <li key={s.id}>
              <button
                type="button"
                aria-current={step === s.id ? 'step' : undefined}
                disabled={!visited}
                onClick={() => setStep(s.id)}
                className={`rounded-md border px-3 py-1 text-sm ${step === s.id ? 'border-accent bg-accent-tint font-semibold text-ink' : 'border-control-border bg-surface text-ink-soft'} disabled:cursor-not-allowed disabled:border-dashed disabled:border-disabled-line disabled:bg-disabled-bg disabled:text-disabled-ink`}
              >
                {`${i + 1}. ${s.label}`}
              </button>
            </li>
          );
        })}
      </ol>
      <HubLoadNotice loading={types.state.status === 'loading'} error={types.state.status === 'error' ? types.state.error : null} noun="the connection types" onRetry={types.reload} />
      {failure && <FailureAlert failure={failure} />}
      {types.state.status === 'ready' && (
        <div className="rounded-lg border border-line bg-surface p-4 shadow-sm">
          {step === 'type' && <TypeStep cards={types.state.data} chosen={card?.typeKey ?? null} locked={saved !== null} onChoose={choose} />}
          {step === 'details' && card && <DetailsStep card={card} values={values} auth={auth} problems={showProblems ? problems : {}} onValues={changeValues} onAuth={setAuth} />}
          {step === 'test' && card && saved && <TestStep card={card} values={values} connectionId={saved.connectionId} revisionId={saved.revisionId} pollMs={pollMs} />}
          {step === 'discover' && card && saved && (
            <DiscoverStep card={card} values={values} connectionId={saved.connectionId} revisionId={saved.revisionId} operations={operations} imported={imported} onOperations={setOperations} onImported={setImported} tables={tables} onTables={setTables} pollMs={pollMs} />
          )}
          {step === 'review' && card && (
            <ReviewStep
              card={card}
              values={values}
              auth={auth}
              operations={operations}
              imported={imported}
              tables={tables}
              busy={busy}
              outcome={outcome}
              onSave={() => void finish(false)}
              onSubmit={() => void finish(true)}
              onOpen={() => saved && onOpenConnection(saved.connectionId)}
            />
          )}
        </div>
      )}
      {saved && step !== 'review' && step !== 'type' && (
        <Alert tone="info">A draft of this connection is saved. It is not usable until you submit it and a second person approves it.</Alert>
      )}
      {outcome !== 'submitted' && (
        <StickyActionBar label="Wizard navigation" note={`Step ${index + 1} of ${WIZARD_STEPS.length}: ${WIZARD_STEPS[index].label}`}>
          <Button disabled={index === 0 || busy} onClick={back}>
            Back
          </Button>
          {step !== 'review' && (
            <Button variant="primary" disabled={busy || (step === 'type' && !card)} onClick={() => void next()}>
              {step === 'details' ? (busy ? 'Saving...' : 'Save and continue') : 'Next'}
            </Button>
          )}
        </StickyActionBar>
      )}
    </section>
  );
}
