/**
 * File: AgentSettingsTab.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The Agent Hub "Settings" tab, shown only to a tenant administrator (the server re-checks: `GET agents/settings` and
 * `PUT agents/settings/delegation` are administrator-only). It holds the tenant-wide agent settings that already have a screen: today one row, "How deep agents may call each
 * other", a 1 / 2 / 3 segmented control with the hint "A lead calling an agent is 1 level. Maximum 3." The value is read from `GET agents/settings` (`maxDelegationDepth`, 3 when absent);
 * choosing a segment saves it at once and shows the server's stored value. A refusal keeps the old value and says so. The tool-call limits have no screen of their own today, so they are not drawn here.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { Alert, Segmented } from '@/shared/ui';
import { DELEGATION_HARD_MAXIMUM } from './AgentCallsSection';
import { useAgentHubAccess } from './useAgentHubAccess';

/** The depths offered: 1 up to the platform's hard maximum, built from that one constant (not a typed-out list). */
const DEPTHS = Array.from({ length: DELEGATION_HARD_MAXIMUM }, (_, i) => ({ value: i + 1, label: String(i + 1) }));

/**
 * The Settings tab.
 * @returns The depth row for a tenant administrator, or nothing for anyone else.
 * @remarks
 * Steps:
 * 1. Do nothing (and send no request) unless the caller is a tenant administrator.
 * 2. Read the settings once; a failed read shows one plain sentence and no control.
 * 3. A click on a segment sends it (ignoring the segment already chosen), then shows the stored value the server returned; a failure keeps the old value and says so.
 */
export function AgentSettingsTab() {
  const { agentAuthoringClient } = useClients();
  const { isTenantAdmin } = useAgentHubAccess();
  const [depth, setDepth] = useState<number | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    if (!isTenantAdmin) return undefined;
    let cancelled = false;
    agentAuthoringClient
      .getToolCallSettings()
      .then((s) => {
        if (!cancelled) setDepth(s.maxDelegationDepth ?? DELEGATION_HARD_MAXIMUM);
      })
      .catch(() => {
        if (!cancelled) setLoadFailed(true);
      });
    return () => {
      cancelled = true;
    };
  }, [isTenantAdmin, agentAuthoringClient]);

  if (!isTenantAdmin) return null;

  /** Saves the chosen depth. */
  async function choose(next: number) {
    if (next === depth) return;
    setBusy(true);
    setProblem(null);
    setSaved(false);
    try {
      const stored = await agentAuthoringClient.setDelegationDepth(next);
      setDepth(stored.maxDelegationDepth ?? next);
      setSaved(true);
    } catch (e) {
      setProblem(e instanceof ApiError && e.kind === 'forbidden' ? 'Only a tenant Admin can change this.' : 'It could not be changed. Nothing was changed.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label="Agent settings" className="flex max-w-3xl flex-col gap-3" data-testid="agent-settings">
      {loadFailed && <Alert tone="warning">The settings could not be read. Try again later.</Alert>}
      {!loadFailed && depth === null && <p className="text-sm text-ink-soft">Loading…</p>}
      {depth !== null && (
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-line bg-surface p-4" data-testid="delegation-depth-row">
          <div>
            <p className="m-0 text-sm font-medium text-ink">How deep agents may call each other</p>
            <p className="m-0 text-xs text-ink-muted">{`A lead calling an agent is 1 level. Maximum ${DELEGATION_HARD_MAXIMUM}.`}</p>
          </div>
          <Segmented label="How deep agents may call each other" options={DEPTHS} value={depth} disabled={busy} onChange={(v) => void choose(Number(v))} />
        </div>
      )}
      {saved && (
        <p role="status" className="m-0 text-xs text-success">
          Saved.
        </p>
      )}
      {problem && <Alert tone="danger">{problem}</Alert>}
    </section>
  );
}
