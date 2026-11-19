/**
 * File: SecretHealthBadge.tsx
 * Added 2026-11-18 (build-vault-secrets). A small Admin-only badge in the Models page header: "Rotation needed"
 * (warning) when a secret key ring needs rotating, "Key refresh refused" (danger, takes precedence) when a refreshed
 * key set was refused. Selecting it lists the affected secret names with a plain reason. Nothing renders when all is
 * Ok. Non-Admins (no `personas.manage`) never make the request; an error or 403 hides the badge silently.
 * The rotation procedure is in docs/secrets.md.
 */
import { useEffect, useState } from 'react';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { useClients } from '@/shared/api/ClientProvider';
import type { SecretHealthItem, SecretHealthReason } from '@/shared/api/ISecretHealthClient';
import { TONE_CLASSES } from '@/shared/ui/StatusBadgeRegistry';

/** Plain sentence for each reason. */
export const SECRET_REASON_TEXT: Record<SecretHealthReason, string> = {
  None: 'No problem.',
  KeyTooOld: 'Key is older than the maximum age.',
  SingleKeyOnly: 'Only one key is left; add a second.',
  InvalidRing: 'The key set is not valid.',
  GenerationRegressed: 'A refreshed key set was refused; the host kept the last good keys (it went back to an older generation).',
  UnannouncedActivation: 'A refreshed key set was refused; the host kept the last good keys (a new key was activated without notice).',
  DroppedKeyInUse: 'A refreshed key set was refused; the host kept the last good keys (it dropped a key still in use).',
  KeyMaterialChanged: 'A refreshed key set was refused; the host kept the last good keys (key material changed).',
  UnlistedActivation: 'A refreshed key set was refused; the host kept the last good keys (a key was added and made active in the same step).',
  ActiveKeyRetired: 'A refreshed key set was refused; the host kept the last good keys (the active key is also listed as retired).',
  RetiredKeyReturned: 'A refreshed key set was refused; the host kept the last good keys (a retired key came back).',
  GenerationOutOfRange: 'A refreshed key set was refused; the host kept the last good keys (the generation number jumped too far).',
};

/**
 * The badge.
 * @remarks
 * Steps:
 * 1. Admin check; skip the request entirely for anyone else.
 * 2. Fetch once; on any failure keep nothing to show.
 * 3. Refused beats rotation-needed; render nothing if every item is Ok.
 * 4. A toggle button reveals the affected names and reasons.
 */
export function SecretHealthBadge() {
  const isAdmin = useHasPermission(PERMISSIONS.personasManage);
  const { secretHealthClient } = useClients();
  const [items, setItems] = useState<SecretHealthItem[]>([]);
  const [open, setOpen] = useState(false);

  useEffect(() => {
    if (!isAdmin) return;
    let live = true;
    secretHealthClient
      .getSecretHealth()
      .then((r) => live && setItems(r))
      .catch(() => live && setItems([]));
    return () => {
      live = false;
    };
  }, [isAdmin, secretHealthClient]);

  if (!isAdmin) return null;
  const affected = items.filter((i) => i.state !== 'Ok');
  if (affected.length === 0) return null;
  const refused = affected.some((i) => i.state === 'RefusedRefresh');
  const tone = refused ? 'danger' : 'warning';

  return (
    <div className="relative">
      <button
        type="button"
        aria-expanded={open}
        aria-controls="secret-health-list"
        onClick={() => setOpen((o) => !o)}
        className={`inline-flex items-center gap-1.5 rounded-sm px-2 py-0.5 text-xs font-medium focus-visible:outline focus-visible:outline-2 ${TONE_CLASSES[tone]}`}
      >
        <span aria-hidden="true">{refused ? '×' : '!'}</span>
        {refused ? 'Key refresh refused' : 'Rotation needed'}
      </button>
      {open && (
        <ul
          id="secret-health-list"
          aria-label="Affected secrets"
          className="absolute right-0 z-10 mt-1 flex w-80 flex-col gap-2 rounded-md border border-line bg-surface p-3 text-xs shadow-lg"
        >
          {affected.map((i) => (
            <li key={i.name}>
              <span className="font-mono text-ink">{i.name}</span>
              <span className="block text-ink-soft">{SECRET_REASON_TEXT[i.reason]}</span>
            </li>
          ))}
          <li className="text-ink-soft">Rotation procedure: docs/secrets.md</li>
        </ul>
      )}
    </div>
  );
}
