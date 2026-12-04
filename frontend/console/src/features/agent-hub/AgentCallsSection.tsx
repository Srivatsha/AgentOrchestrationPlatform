/**
 * File: AgentCallsSection.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The "Agents this agent may call" section on the agent editor's Tools tab. It lists the agent versions the working
 * version pins as delegates (name, version chip, kind chip, "Reads ... · returns ..." read from the callee's own contract, never editable here, and Remove),
 * one note line about shared limits and depth, and "+ Add an agent", which opens a panel fed by `GET agents/callable`: callable agents with Add, and the ones the route
 * refused greyed with a short chip and the server's one-line reason. Adding and removing go straight to the server (`PUT` and `DELETE` on the draft's delegate route), because a
 * pin is checked there (read-only rule, loops, depth); the draft save never sends pins, so Save draft cannot wipe them. A published version, a read-only person or an archived
 * agent sees the list only. Kind names and the depth come from the server; nothing is listed in this file except the refusal-chip words (delegateWords.ts, with a generic fallback).
 */
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentDelegate, AgentKind } from '@/shared/api/IAgentCatalogClient';
import { Alert, Button, Section } from '@/shared/ui';
import { KindChip } from './agentKinds';
import { contractLine, refusalChip, suggestedMinTurns } from './delegateWords';
import { ApiError } from '@/shared/api/errors';
import { describeCatalogFailure } from './publishErrors';

/** The platform's hard maximum of delegation levels, shown when the tenant's own limit cannot be read (only tenant administrators may read the setting). */
export const DELEGATION_HARD_MAXIMUM = 3;

/**
 * Words a failed pin change.
 * @param e What the client rejected with.
 * @param action A short verb phrase for the generic sentence.
 * @returns The server's own sentence for a coded refusal (a pin rule such as a loop, depth or write refusal, status 400 or 409), else the shared catalog wording.
 */
function pinFailure(e: unknown, action: string): string {
  if (e instanceof ApiError && e.code && (e.status === 400 || e.status === 409) && e.message.trim() !== '') return e.message;
  return describeCatalogFailure(e, action).message;
}

/** Props of {@link AgentCallsSection}. */
export interface AgentCallsSectionProps {
  /** The agent being edited (its project scopes the picker). */
  agentId: string;
  /** The version the editor shows (the draft, or the latest published one); null when the agent has no version yet. */
  versionId: string | null;
  /** True when that version is a Draft, the only status whose pins may change. */
  isDraft: boolean;
  /** True when the person may not edit (no permission, or the agent is archived). */
  readOnly: boolean;
  /** The kinds from the server, for the kind chips. */
  kinds: readonly AgentKind[];
  /** The tenant's depth limit when it could be read; null or absent shows the hard maximum. */
  maxDepth?: number | null;
  /** The lead's Max iterations as typed in the form (null or absent when not a number); drives the turns hint only. */
  maxIterations?: number | null;
}

/**
 * The section.
 * @param props See {@link AgentCallsSectionProps}.
 * @returns A card with the pinned agents, the shared-limits note and the add panel.
 * @remarks
 * Steps:
 * 1. Read the version's pins from `GET versions/{id}/delegates` (nothing is read for an agent with no version; a failed read shows no rows and a short notice).
 * 2. One row per pin: name, version chip, kind chip, the contract line, and Remove when the version is an editable draft. Remove calls DELETE, then drops the row.
 * 3. "+ Add an agent" (editable draft only) opens the panel and reads `GET agents/callable?forAgentId=` once. A search box narrows by name. Callable rows have Add; refused ones are greyed with a chip and the server's reason.
 * 4. Add calls PUT; the answer is the new pin list. A refusal shows the server's sentence in an alert and changes nothing.
 * 5. Without a draft the Add button is replaced by one short line telling the person to save a draft first.
 */
export function AgentCallsSection({ agentId, versionId, isDraft, readOnly, kinds, maxDepth, maxIterations }:AgentCallsSectionProps) {
  const { agentAuthoringClient } = useClients();
  const [pins, setPins] = useState<AgentDelegate[]>([]);
  const [loadFailed, setLoadFailed] = useState(false);
  const [adding, setAdding] = useState(false);
  const [candidates, setCandidates] = useState<AgentDelegate[] | null>(null);
  const [search, setSearch] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const editable = isDraft && !readOnly && versionId !== null;

  useEffect(() => {
    if (!versionId) {
      setPins([]);
      return undefined;
    }
    let cancelled = false;
    setLoadFailed(false);
    agentAuthoringClient
      .getVersionDelegates(versionId)
      .then((list) => {
        if (!cancelled) setPins(list);
      })
      .catch(() => {
        if (!cancelled) {
          setPins([]);
          setLoadFailed(true);
        }
      });
    return () => {
      cancelled = true;
    };
  }, [agentAuthoringClient, versionId]);

  /** Opens the add panel and reads the callable list the first time. */
  const openPanel = useCallback(() => {
    setAdding(true);
    setError(null);
    if (candidates !== null) return;
    agentAuthoringClient
      .listCallableAgents(agentId)
      .then(setCandidates)
      .catch((e: unknown) => {
        setCandidates([]);
        setError(describeCatalogFailure(e, 'list the agents that can be called').message);
      });
  }, [agentAuthoringClient, agentId, candidates]);

  /** Pins an agent version; shows the server's refusal when it says no. */
  async function add(callee: AgentDelegate) {
    if (!versionId) return;
    setBusy(true);
    setError(null);
    try {
      setPins(await agentAuthoringClient.addDelegate(versionId, callee.agentVersionId));
    } catch (e) {
      setError(pinFailure(e, 'add this agent'));
    } finally {
      setBusy(false);
    }
  }

  /** Unpins an agent version. */
  async function remove(callee: AgentDelegate) {
    if (!versionId) return;
    setBusy(true);
    setError(null);
    try {
      await agentAuthoringClient.removeDelegate(versionId, callee.agentVersionId);
      setPins((p) => p.filter((x) => x.agentVersionId !== callee.agentVersionId));
    } catch (e) {
      setError(pinFailure(e, 'remove this agent'));
    } finally {
      setBusy(false);
    }
  }

  const floor = suggestedMinTurns(pins.length);
  const pinned = useMemo(() => new Set(pins.map((p) => p.agentVersionId.toLowerCase())), [pins]);
  const shown = (candidates ?? []).filter((c) => !pinned.has(c.agentVersionId.toLowerCase()) && c.agentName.toLowerCase().includes(search.trim().toLowerCase()));

  return (
    <Section
      title="Agents this agent may call"
      actions={
        editable ? (
          <Button size="sm" aria-expanded={adding} onClick={() => (adding ? setAdding(false) : openPanel())}>
            + Add an agent
          </Button>
        ) : undefined
      }
    >
      {error && <Alert tone="danger">{error}</Alert>}
      {loadFailed && <p className="text-sm text-ink-muted">The list could not be read.</p>}
      {!loadFailed && pins.length === 0 && <p className="text-sm text-ink-muted">None yet.</p>}
      {pins.length > 0 && (
        <ul aria-label="Agents this agent may call" className="flex flex-col divide-y divide-line">
          {pins.map((p) => (
            <li key={p.agentVersionId} data-testid="pinned-agent" className="flex flex-wrap items-center justify-between gap-2 py-2">
              <div className="flex min-w-0 flex-col gap-0.5">
                <div className="flex items-center gap-2">
                  <span className="text-sm font-medium text-ink">{p.agentName}</span>
                  <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs tabular-nums text-ink-muted">{`v${p.versionNumber}`}</span>
                  <KindChip kinds={kinds} code={p.kind} />
                </div>
                {contractLine(p.inputSchemaJson, p.outputSchemaJson) && <span className="text-xs text-ink-muted">{contractLine(p.inputSchemaJson, p.outputSchemaJson)}</span>}
              </div>
              {editable && (
                <Button size="sm" variant="ghost" disabled={busy} aria-label={`Remove ${p.agentName}`} onClick={() => void remove(p)}>
                  Remove
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      <p className="text-xs text-ink-muted">{`Shares this step's limits · at most ${maxDepth ?? DELEGATION_HARD_MAXIMUM} levels deep`}</p>
      <p className="text-xs text-ink-muted" data-testid="shared-limit-note">
        This agent's model turns and tool calls are shared by every agent it calls.
      </p>
      {floor !== null && maxIterations !== null && maxIterations !== undefined && maxIterations < floor && (
        <p role="note" className="text-xs text-warning" data-testid="turns-hint">{`With ${pins.length} agent${pins.length === 1 ? '' : 's'} to call, consider setting Max iterations to at least ${floor}.`}</p>
      )}
      {!editable && !readOnly && versionId === null && <p className="text-xs text-ink-muted">Save a draft first, then add agents.</p>}
      {!editable && !readOnly && versionId !== null && !isDraft && <p className="text-xs text-ink-muted">This version is published. Change the agent to start a new draft.</p>}
      {editable && adding && (
        <div className="flex flex-col gap-2 rounded-lg border border-line p-3" data-testid="add-agent-panel">
          <input className="field-input" type="search" aria-label="Search agents" placeholder="Search agents" value={search} onChange={(e) => setSearch(e.target.value)} />
          {candidates === null && (
            <p role="status" className="text-sm text-ink-soft">
              Loading agents…
            </p>
          )}
          {candidates !== null && shown.length === 0 && <p className="text-sm text-ink-muted">No agents to show.</p>}
          <ul aria-label="Agents that can be called" className="flex flex-col divide-y divide-line">
            {shown.map((c) => (
              <li key={c.agentVersionId} data-testid="callable-agent" data-callable={c.isCallable} className={`flex flex-wrap items-center justify-between gap-2 py-2 ${c.isCallable ? '' : 'opacity-60'}`}>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <div className="flex items-center gap-2">
                    <span className="text-sm font-medium text-ink">{c.agentName}</span>
                    <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs tabular-nums text-ink-muted">{`v${c.versionNumber}`}</span>
                    <KindChip kinds={kinds} code={c.kind} />
                    {!c.isCallable && <span className="rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs font-medium text-warning">{refusalChip(c.refusalCode)}</span>}
                  </div>
                  {c.isCallable ? (
                    contractLine(c.inputSchemaJson, c.outputSchemaJson) && <span className="text-xs text-ink-muted">{contractLine(c.inputSchemaJson, c.outputSchemaJson)}</span>
                  ) : (
                    c.refusalMessage && <span className="text-xs text-ink-muted">{c.refusalMessage}</span>
                  )}
                </div>
                {c.isCallable && (
                  <Button size="sm" disabled={busy} aria-label={`Add ${c.agentName} v${c.versionNumber}`} onClick={() => void add(c)}>
                    Add
                  </Button>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
    </Section>
  );
}
