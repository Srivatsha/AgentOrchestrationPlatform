/**
 * File: VaultStatus.tsx
 * Added 2026-11-26 (build-project-connections revision 3, R3-B7). A login's vault status: a chip ("In the vault", "Not in the vault yet",
 * "Not checked yet", "Checking...", "Could not check") and a "Check the vault now" action. The status is read once when the component
 * appears (so a picker asks only for the login on screen, never for a whole list). Checking posts the request and then reads the answer a
 * few times, gently, and stops as soon as the check is Done or Failed; a 429 shows the server's own sentence. The Console never learns
 * more than the status: no value, no path.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { VaultCheckState } from '@/shared/api/ICredentialLoginsClient';
import { Button, StatusChip } from '@/shared/ui';
import { describeVaultCheckFailure, vaultChip } from './vaultWords';

/** How the status is polled after a check was requested. Exported so tests can shorten it. */
export const vaultPolling = { intervalMs: 2000, attempts: 5 };

/**
 * Reads and refreshes one login's vault status.
 * @param assetId The Credential asset, or null for none.
 * @returns The latest state (null while reading), whether a check is running, the refusal sentence, and `check` to request one.
 * @remarks
 * Steps:
 * 1. Read the latest check once when the asset appears; a Pending one is followed.
 * 2. `check` posts the request (a refusal such as 429 is worded and nothing is polled), then reads the answer up to a few times with a pause between, stopping at Done or Failed.
 * 3. A read that fails leaves the last state and says the vault could not be checked.
 */
export function useVaultStatus(assetId: string | null) {
  const { credentialLoginsClient } = useClients();
  const [state, setState] = useState<VaultCheckState | null>(null);
  const [running, setRunning] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  /** Reads the answer up to the allowed number of times, stopping at Done or Failed. */
  const follow = useCallback(
    async (id: string, attempts: number) => {
      for (let i = 0; i < attempts; i++) {
        if (i > 0) await new Promise((r) => setTimeout(r, vaultPolling.intervalMs));
        if (!alive.current) return;
        const next = await credentialLoginsClient.getVaultCheck(id);
        if (!alive.current) return;
        setState(next);
        if (next.status !== 'Pending') return;
      }
    },
    [credentialLoginsClient],
  );

  useEffect(() => {
    if (!assetId) return;
    setState(null);
    setProblem(null);
    setRunning(false);
    void (async () => {
      try {
        const first = await credentialLoginsClient.getVaultCheck(assetId);
        if (!alive.current) return;
        setState(first);
        if (first.status === 'Pending') {
          setRunning(true);
          await follow(assetId, vaultPolling.attempts);
        }
      } catch (e) {
        if (alive.current) setProblem(describeVaultCheckFailure(e));
      } finally {
        if (alive.current) setRunning(false);
      }
    })();
  }, [assetId, credentialLoginsClient, follow]);

  /** Requests a check and follows it. */
  const check = useCallback(async () => {
    if (!assetId) return;
    setRunning(true);
    setProblem(null);
    try {
      await credentialLoginsClient.requestVaultCheck(assetId);
      await follow(assetId, vaultPolling.attempts);
    } catch (e) {
      if (alive.current) setProblem(describeVaultCheckFailure(e));
    } finally {
      if (alive.current) setRunning(false);
    }
  }, [assetId, credentialLoginsClient, follow]);

  return { state, running, problem, check };
}

/**
 * The vault status of one login: the chip and the Check the vault now button.
 * @param props The asset id (the status is shown only when there is one).
 * @returns The chip, the action and any refusal sentence.
 */
export function VaultStatus({ assetId }: { assetId: string | null }) {
  const { state, running, problem, check } = useVaultStatus(assetId);
  if (!assetId) return null;
  const chip = vaultChip(running && state?.status !== 'Done' ? { status: 'Pending', result: null, checkedAt: null, checkId: null } : state);
  return (
    <div className="flex flex-col gap-1" data-testid="vault-status">
      <div className="flex flex-wrap items-center gap-2">
        <StatusChip label={chip.label} tone={chip.tone} />
        <Button size="sm" variant="ghost" disabled={running} onClick={() => void check()}>
          Check the vault now
        </Button>
      </div>
      {problem && (
        <p role="alert" className="text-xs text-danger" data-testid="vault-check-problem">
          {problem}
        </p>
      )}
    </div>
  );
}
