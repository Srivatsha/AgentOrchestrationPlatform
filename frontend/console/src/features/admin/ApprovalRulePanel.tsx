/**
 * File: ApprovalRulePanel.tsx
 * Added 2026-12-02 (build-simple-approvals). The "Require a second person" setting, shown on the Personas page (tab "Approval rule"):
 * one tenant-wide switch for who may approve an item. On (the default): the person who made a connection, link, tool, agent version
 * or promotion cannot approve it; any one other person with the right can. Off: the maker may approve their own item, and every
 * such approval is audited as self-approved. Only a tenant Admin may change it (the server sends `canChange`; it re-checks).
 * Turning it ON happens at once; turning it OFF asks first, because it removes the second pair of eyes.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalSettings } from '@/shared/api/IApprovalSettingsClient';
import { Alert, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';

/**
 * The Approval rule panel.
 * @returns The switch with its plain explanation, a read-only note for non-admins, and the confirmation dialog for turning it off.
 * @remarks
 * Steps:
 * 1. Read the rule; a failed read shows a plain sentence and no switch.
 * 2. Turning the switch ON sends the change at once. Turning it OFF opens a confirmation first; only its confirm button sends the change.
 * 3. On success show the server's new state; on a refusal keep the old state and say why (a non-Admin gets a plain sentence).
 */
export function ApprovalRulePanel() {
  const { approvalSettingsClient } = useClients();
  const [settings, setSettings] = useState<ApprovalSettings | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      setSettings(await approvalSettingsClient.get());
      setLoadError(null);
    } catch {
      setLoadError('The approval rule could not be read. Try again later.');
    }
  }, [approvalSettingsClient]);

  useEffect(() => {
    void load();
  }, [load]);

  /** Sends the new value and shows the result. */
  async function apply(next: boolean) {
    setBusy(true);
    setProblem(null);
    try {
      setSettings(await approvalSettingsClient.put(next));
    } catch (e) {
      setProblem(e instanceof ApiError && e.kind === 'forbidden' ? 'Only a tenant Admin can change this rule.' : 'The rule could not be changed. Nothing was changed.');
    } finally {
      setBusy(false);
      setAsking(false);
    }
  }

  /** A click on the switch: on goes straight through, off asks first. */
  function toggle(next: boolean) {
    if (next) void apply(true);
    else setAsking(true);
  }

  if (loadError) return <Alert tone="warning">{loadError}</Alert>;
  if (!settings) return <p className="text-sm text-ink-soft">Loading the approval rule…</p>;

  return (
    <section aria-label="Approval rule" className="flex max-w-3xl flex-col gap-3" data-testid="approval-rule">
      <h2 className="font-display text-lg font-semibold text-ink">Require a second person</h2>
      {!settings.canChange && <ReadOnlyNote>You can see this rule, but only a tenant Admin can change it.</ReadOnlyNote>}
      <label className="flex items-center gap-2 text-sm font-medium text-ink">
        <input type="checkbox" checked={settings.requireSecondPerson} disabled={!settings.canChange || busy} onChange={(e) => toggle(e.target.checked)} />
        Require a second person to approve
      </label>
      <p className="text-sm text-ink-soft">
        When this is on, the person who made a connection, a project link, a tool, an agent version or a promotion cannot approve or publish it. Any one other person who holds the right to approve can.
      </p>
      <p className="text-sm text-ink-soft">
        When this is off, the person who made an item may approve it themselves. Each such approval is recorded in the audit trail as self-approved, and the item says "Approved by you".
      </p>
      <p className="text-xs text-ink-muted" data-testid="approval-rule-state">
        {settings.requireSecondPerson ? 'Now: a second person is required.' : 'Now: a second person is not required. Makers can approve their own items.'}
        {settings.updatedAt ? ` Last changed ${new Date(settings.updatedAt).toLocaleString()}.` : ''}
      </p>
      {problem && <Alert tone="danger">{problem}</Alert>}
      {asking && (
        <ConfirmDialog title="Stop requiring a second person" confirmLabel="Turn off" tone="danger" busy={busy} onCancel={() => setAsking(false)} onConfirm={() => void apply(false)}>
          Anyone who makes a connection, link, tool, agent version or promotion will be able to approve it themselves, with no one else checking. Each self-approval is recorded in the audit trail. Turn this off only if your team is too small for a second person.
        </ConfirmDialog>
      )}
    </section>
  );
}
