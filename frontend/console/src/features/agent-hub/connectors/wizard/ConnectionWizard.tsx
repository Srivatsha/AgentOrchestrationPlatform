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
 * Updated 2026-11-20 (polish part 2b): `resumeId` reopens a saved Draft at the Discover step with its stored name, credential and type details
 * (relational and mailbox from their details routes, REST from the revision), so Edit / Continue setup and "Discover tables and views" need no new route.
 * Updated 2026-11-20 (build-console-polish): the steps keep their order and names; the step buttons use the shared disabled look,
 * the body sits on a raised card, and Back / Next live in the sticky action bar with "Step N of 5" beside them. No logic changed.
 * Updated 2026-11-25 (build-destination-simplification): with a credential picked, the Test and Discover steps offer "Submit for approval to test"
 * (`EarlySubmit`): a credential goes only to the destination of a submitted revision. A SQL Server Draft is submitted with the placeholder
 * and the final submit from Review follows the choice of tables.
 * Updated 2026-11-26 (build-browser-connection-wizard): the steps depend on the type (`stepsFor`). Browser, SQL Server and Mailbox get a Sign-in step after Details (a saved login
 * by name, or Add a login; Browser may also pick No sign-in) and their first save happens when Sign-in is finished, so the Draft carries the login. Browser has no Discover (it
 * resumes at Review) and its Test never submits early (no login is used). REST is unchanged: five steps, its credential picker stays in Details.
 * Updated 2026-11-25 (build-setup-getting-started): the separate button is gone. "Run test" and the Discover buttons call `ensureSubmitted`
 * first (the same submit route), one click each; `EarlySubmitNote` is the one explanatory line. Review's Submit stays the final submit.
 * Updated 2026-12-02 (build-simple-approvals): Review offers an optional "Link to a project" (`WizardLinkSection`); the final submit sends it with the connection so one approval covers both,
 * and the server's link refusal codes are worded in place. The early submits send no link.
 */
import { useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionTypeCard, SubmitLinkInput } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button, StickyActionBar } from '@/shared/ui';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { browserValuesFromRevision } from './browserAdapter';
import { DetailsStep } from './DetailsStep';
import { EarlySubmitNote } from './EarlySubmit';
import { DiscoverStep, type ImportedState } from './DiscoverStep';
import type { RelationalDiscoverState } from './RelationalTablesPanel';
import { ReviewStep } from './ReviewStep';
import { SignInStep } from './SignInStep';
import { TestStep } from './TestStep';
import { TypeStep } from './TypeStep';
import { WizardLinkSection, linkRefusalWords } from './WizardLinkSection';
import { adapterFor } from './typeAdapters';
import { DEFAULT_AUTH, hasRealReadableItem, initialValues, manifestOperationRows, keepManifestOperations, signInProblem, stepsFor, toSaveInput, usesSignIn, validateDetails, validateOperations, type AuthChoice, type ChosenOperation, type DetailsValues, type SignInChoice, type WizardStepId } from './wizardModel';
import type { LoginConnectionType } from '@/shared/api/ICredentialLoginsClient';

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
export function ConnectionWizard({ onClose, onOpenConnection, pollMs, resumeId = null }: { onClose(): void; onOpenConnection(connectionId: string): void; pollMs?: number; resumeId?: string | null }) {
  const { connectionWizardClient, connectionsClient, intakeClient, connectorDefinitionsClient } = useClients();
  const [existingItems, setExistingItems] = useState(false);
  const [resumed, setResumed] = useState(resumeId === null);
  const types = useHubLoad(() => connectionWizardClient.listTypes(), [connectionWizardClient]);
  const [step, setStep] = useState<WizardStepId>('type');
  const [reached, setReached] = useState(0);
  const [card, setCard] = useState<ConnectionTypeCard | null>(null);
  const [values, setValues] = useState<DetailsValues>({});
  const [auth, setAuth] = useState<AuthChoice>(DEFAULT_AUTH);
  const [showProblems, setShowProblems] = useState(false);
  const [signIn, setSignIn] = useState<SignInChoice>('saved');
  const [signInShown, setSignInShown] = useState(false);
  const [saved, setSaved] = useState<Saved | null>(null);
  const [operations, setOperations] = useState<ChosenOperation[]>([]);
  const [imported, setImported] = useState<ImportedState | null>(null);
  const [tables, setTables] = useState<RelationalDiscoverState | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [outcome, setOutcome] = useState<'saved' | 'submitted' | null>(null);
  const [earlySubmitted, setEarlySubmitted] = useState(false);
  // build-simple-approvals: the optional first project link chosen on Review, and whether its picks are unfinished.
  const [link, setLink] = useState<SubmitLinkInput | null>(null);
  const [linkIncomplete, setLinkIncomplete] = useState(false);
  const [submittedWithLink, setSubmittedWithLink] = useState(false);
  // True when the last save said the credential scope is already approved for exactly this destination: Test and Discover then need no early submission.
  const [approvedForDestination, setApprovedForDestination] = useState(false);

  const steps = stepsFor(card);
  const index = steps.findIndex((s) => s.id === step);
  const hasSignIn = usesSignIn(card);
  const fields = card?.formSchema?.fields ?? [];
  const problems = useMemo(() => (card ? validateDetails(fields, values, card) : {}), [card, fields, values]);

  // Keep the focus heading's step announced: move reached forward whenever the user advances.
  useEffect(() => {
    setReached((r) => Math.max(r, index));
  }, [index]);

  // Resume: once the type cards are loaded, reopen the saved Draft of `resumeId` at the Discover step with its stored choices.
  const typeCards = types.state.status === 'ready' ? types.state.data : null;
  useEffect(() => {
    if (!resumeId || resumed || !typeCards) return;
    let cancelled = false;
    void (async () => {
      try {
        const detail = await connectionsClient.getConnection(resumeId);
        const draft = detail.revisions.find((r) => r.status === 'Draft');
        const found = typeCards.find((t) => t.typeKey === detail.connection.typeKey);
        if (!draft || !found) throw new Error('no draft');
        const adapter = adapterFor(found);
        const base: DetailsValues = { ...initialValues(found.formSchema?.fields ?? []), name: detail.connection.name, description: detail.connection.description, scope: draft.credentialScopeName ?? '' };
        let more: DetailsValues;
        if (!adapter) more = { baseUrl: draft.baseUrl };
        else if (found.engine === 'Browser') more = browserValuesFromRevision(draft.baseUrl, draft.parametersJson);
        else if (found.engine === 'Relational') more = adapter.fromDetails(await connectionWizardClient.getRelationalDetails(resumeId, draft.revisionId));
        else more = adapter.fromDetails(await intakeClient.getMailboxDetails(resumeId, draft.revisionId));
        let real = false;
        if (found.engine === 'Relational') {
          const def = await connectorDefinitionsClient.getDefinition(detail.connection.definitionId);
          const newest = def.versions[0];
          if (newest) real = hasRealReadableItem(manifestOperationRows((await connectorDefinitionsClient.getVersion(newest.definitionVersionId)).manifestJson).map((r) => r.key));
        }
        if (cancelled) return;
        setCard(found);
        setValues({ ...base, ...more });
        setSaved({ connectionId: resumeId, revisionId: draft.revisionId });
        setExistingItems(real);
        const resumedSteps = stepsFor(found);
        setReached(resumedSteps.length - 1);
        setSignIn(draft.credentialScopeName || found.engine !== 'Browser' ? 'saved' : 'none');
        // Browser has no Discover: it reopens at Review.
        setStep(found.engine === 'Browser' ? 'review' : 'discover');
        setResumed(true);
      } catch (e) {
        if (!cancelled) {
          setFailure(describeFrameworkFailure(e, 'reopen this draft'));
          setResumed(true);
        }
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [resumeId, resumed, typeCards, connectionsClient, connectionWizardClient, intakeClient, connectorDefinitionsClient]);

  /** Chooses an available type. */
  function choose(c: ConnectionTypeCard) {
    setCard(c);
    setValues(initialValues(c.formSchema?.fields ?? []));
    setAuth(DEFAULT_AUTH);
    setTables(null);
    setSignIn('saved');
    setSignInShown(false);
  }

  /**
   * Takes the Sign-in step's choice of login.
   * @param choice saved, add or none. None clears the scope (Browser only); the others keep it.
   */
  function changeSignIn(choice: SignInChoice) {
    setSignIn(choice);
    if (choice === 'none' && (values.scope ?? '') !== '') changeValues({ ...values, scope: '' });
  }

  /** Takes edited Details values; a discovery made for the old details no longer applies, so it is cleared. */
  function changeValues(next: DetailsValues) {
    setValues(next);
    setEarlySubmitted(false);
    setApprovedForDestination(false);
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
      setEarlySubmitted(false);
      setApprovedForDestination(result.credentialApprovedForDestination === true);
      return next;
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'save this connection'));
      return null;
    } finally {
      setBusy(false);
    }
  }

  /**
   * Records the early submission before a Test or Discover that uses the login.
   * @returns null when the job may run (no login, already submitted, or the submit worked); the refusal when the submit failed.
   * @remarks Steps: no login or already submitted means nothing to do; otherwise submit the saved Draft (the same call as the final submit, which marks it "still setting up"); on success remember it; on failure return the worded error.
   */
  async function ensureSubmitted(): Promise<FrameworkFailure | null> {
    // A Browser test opens the start page without any login, so it never needs an early submission.
    if (!saved || card?.engine === 'Browser' || (values.scope ?? '').trim() === '' || earlySubmitted || approvedForDestination) return null;
    try {
      await connectionWizardClient.submit(saved.connectionId);
      setEarlySubmitted(true);
      return null;
    } catch (e) {
      return describeFrameworkFailure(e, 'submit this connection');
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
      // A type with a Sign-in step saves once the login is chosen, so the first Draft already carries it.
      if (hasSignIn) setStep('signin');
      else if (await save()) setStep('test');
    } else if (step === 'signin') {
      setSignInShown(true);
      if (card && signInProblem(card, signIn, (values.scope ?? '').trim()) !== null) return;
      if (await save()) setStep('test');
    } else if (step === 'test') {
      setStep(steps.some((s) => s.id === 'discover') ? 'discover' : 'review');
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
    const prev = steps[index - 1];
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
      if (link) await connectionWizardClient.submit(result.connectionId, link);
      else await connectionWizardClient.submit(result.connectionId);
      setSubmittedWithLink(link !== null);
      setOutcome('submitted');
    } catch (e) {
      const linkWords = link ? linkRefusalWords(e) : null;
      setFailure(linkWords ? { kind: 'validation', message: linkWords, reload: false, problems: [] } : describeFrameworkFailure(e, 'submit this connection'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label={resumeId ? 'Continue setup' : 'Add connection'} className="flex flex-col gap-4" data-testid="connection-wizard">
      <header className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-display text-xl font-semibold text-ink">{resumeId ? 'Continue setup' : 'Add connection'}</h2>
        <Button variant="ghost" size="sm" onClick={onClose}>
          Cancel
        </Button>
      </header>
      <ol aria-label="Steps" className="flex flex-wrap gap-2">
        {steps.map((s, i) => {
          const visited = i <= reached && (i === 0 || card !== null) && (s.id === 'type' || s.id === 'details' || s.id === 'signin' || saved !== null);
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
      {types.state.status === 'ready' && !resumed && <p className="text-sm text-ink-soft">Loading the draft...</p>}
      {types.state.status === 'ready' && resumed && (
        <div className="rounded-lg border border-line bg-surface p-4 shadow-sm">
          {step === 'type' && <TypeStep cards={types.state.data} chosen={card?.typeKey ?? null} locked={saved !== null} onChoose={choose} />}
          {step === 'details' && card && <DetailsStep card={card} values={values} auth={auth} problems={showProblems ? problems : {}} onValues={changeValues} onAuth={setAuth} />}
          {step === 'signin' && card && (
            <SignInStep
              connectionType={card.typeKey as LoginConnectionType}
              connectionName={values.name ?? ''}
              mailboxProtocol={card.engine === 'Mailbox' ? values.protocol ?? '' : undefined}
              scope={(values.scope ?? '').trim()}
              choice={signIn}
              problem={signInShown ? signInProblem(card, signIn, (values.scope ?? '').trim()) : null}
              onChoice={changeSignIn}
              onScope={(scopeName) => changeValues({ ...values, scope: scopeName })}
            />
          )}
          {(step === 'test' || step === 'discover') && card && card.engine !== 'Browser' && saved && (values.scope ?? '').trim() !== '' && !approvedForDestination && (
            <div className="mb-4">
              <EarlySubmitNote scope={(values.scope ?? '').trim()} action={step === 'test' ? 'Testing' : 'Discovering'} />
            </div>
          )}
          {step === 'test' && card && saved && <TestStep card={card} values={values} connectionId={saved.connectionId} revisionId={saved.revisionId} pollMs={pollMs} beforeRun={ensureSubmitted} />}
          {step === 'discover' && card && saved && (
            <DiscoverStep card={card} values={values} connectionId={saved.connectionId} revisionId={saved.revisionId} operations={operations} imported={imported} onOperations={setOperations} onImported={setImported} tables={tables} onTables={setTables} pollMs={pollMs} beforeRun={ensureSubmitted} />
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
              existingItems={existingItems}
              linkSection={
                saved ? (
                  <WizardLinkSection
                    connectionId={saved.connectionId}
                    onChange={(next, incomplete) => {
                      setLink(next);
                      setLinkIncomplete(incomplete);
                    }}
                  />
                ) : null
              }
              linkIncomplete={linkIncomplete}
              linked={submittedWithLink}
              onDiscover={() => setStep('discover')}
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
        <StickyActionBar label="Wizard navigation" note={`Step ${index + 1} of ${steps.length}: ${steps[index].label}`}>
          <Button disabled={index === 0 || busy} onClick={back}>
            Back
          </Button>
          {step !== 'review' && (
            <Button variant="primary" disabled={busy || (step === 'type' && !card)} onClick={() => void next()}>
              {step === 'signin' || (step === 'details' && !hasSignIn) ? (busy ? 'Saving...' : 'Save and continue') : 'Next'}
            </Button>
          )}
        </StickyActionBar>
      )}
    </section>
  );
}
