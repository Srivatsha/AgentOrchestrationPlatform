// File: PromotionPanel.tsx
// Promotion for one workflow: which version is live in each environment, "Promote vN to <env>",
// rollback, and the audit history (who, when, from/to). The panel surfaces the Registry's rules and
// never works around them: the approver is whoever is signed in (the server reads it from the
// token), maker-checker refusals are shown with the server's own message, and the buttons stay
// clickable even when the UI predicts a refusal so the authoritative answer always comes from the
// server. Every promote/rollback needs an explicit second click because it changes what runs.
// Which environments need a separate approver comes from the server's configuration, so this panel
// names no environment itself and follows a change to that configuration. It also shows, for the
// selected version, what would block promoting it and which credential scopes promoting it would
// grant, because an approver shouldn't have to read the graph to learn what they are authorizing.
//
// Moved from Studio's Versions drawer to the workflow release page (build-release-console). It gained
// one input, `canPromote`: when false (the signed-in role may not promote) the Promote/Rollback buttons
// are not rendered and the panel says it is read-only. That is advisory UX only; the server still
// refuses every promote/rollback it does not allow, and those refusals are shown verbatim.
// Updated 2026-11-08 (build-console-design-system): Confirm rollback is the solid danger button.
// Updated 2026-11-08 (build-console-design-system review): buttons use the shared btn-sm size.

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { IPromotionClient, PromotionResult } from '@/features/studio/api/promotionClient';
import type { EnvironmentName, IVersionsClient, PromotionCheck, PromotionOverview, VersionSummary } from '@/features/studio/api/versionsClient';
import { authorLabel, formatWhen } from './versionFormat';

/** Props for {@link PromotionPanel}. */
export interface PromotionPanelProps {
  readonly versionsClient: IVersionsClient;
  readonly promotionClient: IPromotionClient;
  readonly workflowId: string;
  /** The signed-in user's id, only used to warn that maker-checker will probably refuse. */
  readonly currentUserId: string | undefined;
  /** A version to preselect (from the history tab's "Promote…"), or null for the latest. */
  readonly preselectedVersionId: string | null;
  /** Changes whenever the editor saved a new version, so the lists refresh. */
  readonly refreshKey: string | null;
  /** False renders the panel read-only (no Promote/Rollback buttons). Defaults to true. UX only: the server decides. */
  readonly canPromote?: boolean;
}

type Pending = { readonly kind: 'promote' | 'rollback'; readonly environment: EnvironmentName };
type Outcome = { readonly tone: 'success' | 'error'; readonly text: string };

/** Turns a PromotionResult into the message shown to the author. */
function outcomeOf(result: PromotionResult, successText: string): Outcome {
  switch (result.kind) {
    case 'done':
      return { tone: 'success', text: successText };
    case 'maker-checker-rejected':
      return { tone: 'error', text: `Refused by maker-checker: ${result.message}` };
    case 'not-found':
      return { tone: 'error', text: result.message };
    default:
      return { tone: 'error', text: `Refused: ${result.message}` };
  }
}

/** The promotion tab. */
export function PromotionPanel({ versionsClient, promotionClient, workflowId, currentUserId, preselectedVersionId, refreshKey, canPromote = true }: PromotionPanelProps) {
  const [versions, setVersions] = useState<VersionSummary[] | null>(null);
  const [overview, setOverview] = useState<PromotionOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(preselectedVersionId);
  const [pending, setPending] = useState<Pending | null>(null);
  const [busy, setBusy] = useState(false);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [check, setCheck] = useState<{ versionId: string; result: PromotionCheck } | null>(null);

  const load = useCallback(async () => {
    try {
      const [v, o] = await Promise.all([versionsClient.listVersions(workflowId), versionsClient.getPromotionOverview(workflowId)]);
      setVersions(v);
      setOverview(o);
      setError(null);
    } catch (err) {
      setError(err instanceof ApiError || err instanceof Error ? err.message : 'Could not load promotion state.');
    }
  }, [versionsClient, workflowId]);

  useEffect(() => {
    void load();
  }, [load, refreshKey]);

  useEffect(() => {
    if (preselectedVersionId) setSelectedId(preselectedVersionId);
  }, [preselectedVersionId]);

  const checkedVersionId = versions?.find((v) => v.versionId === selectedId)?.versionId ?? versions?.[0]?.versionId ?? null;
  useEffect(() => {
    if (!checkedVersionId) return;
    let cancelled = false;
    // Advisory only, because promotion enforces this itself, so a failed read just shows nothing.
    versionsClient
      .getPromotionCheck(workflowId, checkedVersionId)
      .then((result) => {
        if (!cancelled) setCheck({ versionId: checkedVersionId, result });
      })
      .catch(() => {
        if (!cancelled) setCheck(null);
      });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowId, checkedVersionId, refreshKey]);

  if (error) {
    return (
      <p role="alert" className="text-xs text-danger">
        {error}
      </p>
    );
  }
  if (!versions || !overview) {
    return <p className="text-xs text-ink-soft">Loading promotion state…</p>;
  }
  if (versions.length === 0) {
    return <p className="text-xs text-ink-muted">Nothing to promote yet. Save a version first.</p>;
  }

  const selected = versions.find((v) => v.versionId === selectedId) ?? versions[0];
  const authoredByMe = currentUserId !== undefined && selected.authorId.toLowerCase() === currentUserId.toLowerCase();
  const reviewedEnvironments = overview.environments.filter((env) => env.requiresSeparateApprover).map((env) => env.environment);

  /** Runs the confirmed action, then refreshes so the page shows the server's resulting state. */
  async function run(action: Pending): Promise<void> {
    setBusy(true);
    setOutcome(null);
    try {
      if (action.kind === 'promote') {
        const result = await promotionClient.promote(selected.versionId, action.environment);
        setOutcome(outcomeOf(result, `v${selected.versionNumber} is now live in ${action.environment}.`));
      } else {
        const result = await promotionClient.rollback(workflowId, action.environment);
        setOutcome(outcomeOf(result, `${action.environment} was rolled back to its previous version.`));
      }
      setPending(null);
      await load();
    } catch (err) {
      setOutcome({ tone: 'error', text: err instanceof Error ? err.message : 'The request failed.' });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="space-y-3 text-xs">
      {reviewedEnvironments.length > 0 && (
        <p className="rounded-sm bg-warning-tint px-2 py-1 text-ink" data-testid="maker-checker-note">
          Promoting to {reviewedEnvironments.join(' or ')} must be approved by someone other than the version's author.
        </p>
      )}

      {!canPromote && (
        <p className="rounded-sm bg-surface px-2 py-1 text-ink-soft" role="status" data-testid="promotions-read-only">
          Read-only: your role cannot promote or roll back. You can see what is live and the promotion history.
        </p>
      )}

      <div className="flex flex-wrap items-center gap-2">
        <label htmlFor="promote-version" className="text-ink-soft">
          Version to promote
        </label>
        <select
          id="promote-version"
          value={selected.versionId}
          onChange={(e) => {
            setSelectedId(e.target.value);
            setPending(null);
          }}
          className="rounded-sm border border-border bg-surface px-1.5 py-0.5 text-ink"
        >
          {versions.map((v) => (
            <option key={v.versionId} value={v.versionId}>
              v{v.versionNumber} ({v.status}) by {authorLabel(v.authorDisplayName, v.authorId)}
            </option>
          ))}
        </select>
      </div>

      {check?.versionId === selected.versionId && (
        <div className="space-y-1" data-testid="promotion-check">
          <p className="text-ink-soft">
            Credentials this version would be granted:{' '}
            <span className="font-medium text-ink">
              {check.result.credentialScopes.length === 0 ? 'none' : check.result.credentialScopes.map((s) => `${s.targetType} / ${s.scopeName}`).join(', ')}
            </span>
          </p>
          {check.result.issues.length > 0 && (
            <div className="rounded-sm bg-danger-tint px-2 py-1 text-danger" data-testid="promotion-blockers">
              <p className="font-semibold">This version can't be promoted yet:</p>
              <ul className="list-disc pl-4">
                {check.result.issues.map((issue) => (
                  <li key={`${issue.code}-${issue.nodeId ?? ''}-${issue.field ?? ''}-${issue.message}`} data-issue-code={issue.code}>
                    {issue.message}
                    {issue.nodeId && (
                      <span className="ml-1 text-xs text-ink-soft" data-testid="promotion-issue-where">
                        (step <span className="font-mono">{issue.nodeId}</span>
                        {issue.field ? (
                          <>
                            , field <span className="font-mono">{issue.field}</span>
                          </>
                        ) : null}
                        )
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
      )}

      {outcome && (
        <p role="alert" className={`rounded-sm px-2 py-1 ${outcome.tone === 'success' ? 'bg-success-tint text-success' : 'bg-danger-tint text-danger'}`}>
          {outcome.text}
        </p>
      )}

      <ul className="space-y-1.5" aria-label="Environments">
        {overview.environments.map((env) => {
          const alreadyLive = env.versionId === selected.versionId;
          const promoteConfirming = pending?.kind === 'promote' && pending.environment === env.environment;
          const rollbackConfirming = pending?.kind === 'rollback' && pending.environment === env.environment;
          return (
            <li key={env.environment} className="rounded-sm border border-line bg-surface p-2" data-testid={`env-${env.environment}`}>
              <div className="flex flex-wrap items-center gap-2">
                <span className="w-16 font-semibold text-ink">{env.environment}</span>
                <span className="text-ink-soft">
                  {env.versionNumber === null ? 'Nothing live' : `Live: v${env.versionNumber} (promoted ${formatWhen(env.promotedAtUtc)})`}
                </span>
                {authoredByMe && env.requiresSeparateApprover && (
                  <span className="text-warning">You authored this version, so someone else needs to promote it here.</span>
                )}
              </div>
              {canPromote && (
              <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
                {promoteConfirming ? (
                  <>
                    <span className="text-ink-soft">
                      Make v{selected.versionNumber} live in {env.environment}?
                    </span>
                    <button type="button" disabled={busy} onClick={() => void run({ kind: 'promote', environment: env.environment })} className="btn-primary btn-sm">
                      Confirm promote
                    </button>
                    <button type="button" disabled={busy} onClick={() => setPending(null)} className="btn-secondary btn-sm">
                      Cancel
                    </button>
                  </>
                ) : rollbackConfirming ? (
                  <>
                    <span className="text-ink-soft">Return {env.environment} to the version live before the current one?</span>
                    <button type="button" disabled={busy} onClick={() => void run({ kind: 'rollback', environment: env.environment })} className="btn-danger btn-sm">
                      Confirm rollback
                    </button>
                    <button type="button" disabled={busy} onClick={() => setPending(null)} className="btn-secondary btn-sm">
                      Cancel
                    </button>
                  </>
                ) : (
                  <>
                    <button
                      type="button"
                      disabled={busy || alreadyLive}
                      title={alreadyLive ? `v${selected.versionNumber} is already live in ${env.environment}.` : undefined}
                      onClick={() => setPending({ kind: 'promote', environment: env.environment })}
                      className="btn-secondary btn-sm"
                    >
                      Promote v{selected.versionNumber} to {env.environment}
                    </button>
                    <button
                      type="button"
                      disabled={busy || env.versionId === null}
                      title={env.versionId === null ? 'Nothing is live here to roll back.' : undefined}
                      onClick={() => setPending({ kind: 'rollback', environment: env.environment })}
                      className="btn-secondary btn-sm"
                    >
                      Rollback {env.environment}
                    </button>
                  </>
                )}
              </div>
              )}
            </li>
          );
        })}
      </ul>

      <section>
        <h4 className="mb-1 font-semibold text-ink">Promotion history</h4>
        {overview.history.length === 0 ? (
          <p className="text-ink-muted">No promotions yet.</p>
        ) : (
          <table className="data-table" aria-label="Promotion history">
            <thead>
              <tr>
                <th>When</th>
                <th>Who</th>
                <th>Action</th>
                <th>Change</th>
              </tr>
            </thead>
            <tbody className="text-ink-soft">
              {overview.history.map((h) => (
                <tr key={`${h.performedAtUtc}-${h.environment}-${h.toVersionNumber}-${h.action}`}>
                  <td className="pr-2">{formatWhen(h.performedAtUtc)}</td>
                  <td className="pr-2">{authorLabel(h.performedByDisplayName, h.performedBy)}</td>
                  <td className="pr-2">{h.action}</td>
                  <td>
                    {h.environment}: {h.fromVersionNumber === null ? 'none' : `v${h.fromVersionNumber}`} {'->'} v{h.toVersionNumber}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  );
}
