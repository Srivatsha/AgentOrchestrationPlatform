/**
 * File: SampleRequestPanel.tsx
 * Added 2026-11-19 (build-connection-wizard). Discover option "From a sample request" (REST): paste a URL under the
 * base URL; the Runner calls it ONCE through the outbound rules (no redirects) and proposes the method, the path with
 * its parameters and the shape of the answer. The proposal is names and types only, never a value. The user ticks the
 * proposed operation (and may rename its key and name) and adds it. The same credential sentence as the Test step is
 * shown when the sample ran without the credential.
 */
import { useState } from 'react';
import { Button } from '@/shared/ui';
import { FailureAlert } from '../connectorDisplay';
import { isTerminal } from '../connectionTestMessages';
import { DraftTestResult } from './DraftTestResult';
import { isUnderBase, parseProposal, proposalToOperation, type ChosenOperation } from './wizardModel';
import { useTestJob } from './useTestJob';

/**
 * The sample-request panel.
 * @param props The saved connection and Draft revision ids, the base URL, the credential scope name, the callback that adds a ticked operation and the poll interval.
 * @returns The URL box, the result, and the proposal with a tick box.
 * @remarks
 * Steps:
 * 1. Check the pasted URL sits under the base URL (the server checks too) and request a `sampleRequest` test.
 * 2. When it finishes, read the proposal. With one, show it ticked with editable key and name; without one, say why (the call failed or the answer was not JSON) and suggest adding by hand.
 * 3. Add selected operation passes the operation up; it never changes anything on the server.
 */
export function SampleRequestPanel({
  connectionId,
  revisionId,
  baseUrl,
  scope,
  onAdd,
  pollMs,
}: {
  connectionId: string;
  revisionId: string;
  baseUrl: string;
  scope: string | null;
  onAdd(op: ChosenOperation): void;
  pollMs?: number;
}) {
  const job = useTestJob(pollMs);
  const [url, setUrl] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const [op, setOp] = useState<ChosenOperation | null>(null);
  const [ticked, setTicked] = useState(true);
  const [handled, setHandled] = useState<string | null>(null);

  const finished = job.test && isTerminal(job.test) ? job.test : null;
  const proposal = finished ? parseProposal(finished.proposalJson) : null;
  if (finished && handled !== finished.testId) {
    setHandled(finished.testId);
    setOp(proposal ? proposalToOperation(proposal) : null);
    setTicked(true);
  }

  /** Requests the sample after the local check. */
  function run() {
    setProblem(null);
    if (!isUnderBase(baseUrl, url.trim())) {
      setProblem('The sample URL must start with the base URL of this connection (same address and port).');
      return;
    }
    setOp(null);
    void job.start(connectionId, { revisionId, kind: 'sampleRequest', method: 'GET', url: url.trim() });
  }

  return (
    <div className="flex flex-col gap-3" data-testid="sample-panel">
      <p className="text-sm text-ink-soft">Paste the address of one call that works. The platform calls it once from its test runner and proposes the operation. Do not put keys or tokens in the address: pick a credential in Details instead.</p>
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-64 flex-1">
          <label className="field-label" htmlFor="sample-url">
            Sample URL
          </label>
          <input id="sample-url" className="field-input" type="url" value={url} placeholder={`${baseUrl.replace(/\/+$/, '')}/orders`} onChange={(e) => setUrl(e.target.value)} />
        </div>
        <Button variant="primary" disabled={job.running || url.trim() === ''} onClick={run}>
          {job.running ? 'Fetching...' : 'Fetch sample'}
        </Button>
      </div>
      {problem && (
        <p role="alert" className="text-xs text-danger">
          {problem}
        </p>
      )}
      {job.failure && <FailureAlert failure={job.failure} />}
      <DraftTestResult test={job.test} scope={scope} />
      {finished && !proposal && <p className="text-sm text-ink-soft">The call did not give the platform a shape to propose (it failed, or the answer was not JSON). You can add the operation by hand instead.</p>}
      {op && proposal && (
        <fieldset className="flex flex-col gap-2 rounded-md border border-line p-3" data-testid="sample-proposal">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">Proposed operation</legend>
          <label className="flex items-center gap-2 text-sm text-ink">
            <input type="checkbox" checked={ticked} onChange={(e) => setTicked(e.target.checked)} />
            {`${op.method} ${op.path}`}
          </label>
          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor="proposal-key">
                Key
              </label>
              <input id="proposal-key" className="field-input font-mono" value={op.key} onChange={(e) => setOp({ ...op, key: e.target.value })} />
            </div>
            <div>
              <label className="field-label" htmlFor="proposal-name">
                Name
              </label>
              <input id="proposal-name" className="field-input" value={op.displayName} onChange={(e) => setOp({ ...op, displayName: e.target.value })} />
            </div>
          </div>
          {(proposal.pathParameters.length > 0 || proposal.queryParameters.length > 0) && (
            <p className="text-xs text-ink-muted">
              {`Parameters: ${[...proposal.pathParameters.map((p) => `${p.name} (${p.type}, in the path)`), ...proposal.queryParameters.map((p) => `${p.name} (${p.type}, in the query)`)].join(', ')}.`}
            </p>
          )}
          <p className="text-xs text-ink-muted">{proposal.hasResponseShape ? 'The shape of the answer was read. Only names and types are kept, never values.' : 'No answer shape could be read.'}</p>
          <div>
            <Button variant="primary" disabled={!ticked} onClick={() => onAdd(op)}>
              Add selected operation
            </Button>
          </div>
        </fieldset>
      )}
    </div>
  );
}
