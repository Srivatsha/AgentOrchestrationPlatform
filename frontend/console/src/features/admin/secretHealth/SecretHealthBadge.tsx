/**
 * File: SecretHealthBadge.tsx
 * Added 2026-11-18 (build-vault-secrets). An Admin-only badge in the Models page header: "Key rotation needed (n)"
 * (warning) when a secret key ring needs rotating, "Key refresh refused (n)" (danger, takes precedence) when a refreshed
 * key set was refused. Selecting it lists the affected secret names with a plain reason. Nothing renders when all is
 * Ok. Non-Admins (no `personas.manage`) never make the request; an error or 403 hides the badge silently.
 * The rotation procedure is in docs/secrets.md.
 * Updated 2026-11-18 (owner: "make it stand out more"): a solid fill (dark text on amber or red in dark mode, light text
 * on dark amber or red in light mode, from the theme tokens), a key icon, a count and slightly larger text; the data
 * now comes from the shared useSecretHealth hook, which also drives the left-nav dot on Configure > Models. The list
 * links to the in-app guide /help/key-rotation.
 */
import { useState } from 'react';
import { Link } from 'react-router-dom';
import type { SecretHealthReason } from '@/shared/api/ISecretHealthClient';
import { IconKey } from '@/shared/ui/icons';
import { useSecretHealth } from './useSecretHealth';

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

/** Solid fills from the theme tokens: `text-surface` is the page surface colour, so it contrasts in both themes. */
const SOLID = {
  warning: 'bg-warning text-surface hover:opacity-90',
  danger: 'bg-danger text-surface hover:opacity-90',
} as const;

/**
 * The badge.
 * @remarks
 * Steps:
 * 1. Read the shared Admin-only summary (empty for non-Admins and on error).
 * 2. Render nothing when nothing is affected; refused beats rotation-needed.
 * 3. A toggle button with a key icon and count reveals the affected names and reasons.
 */
export function SecretHealthBadge() {
  const { affected, refused } = useSecretHealth();
  const [open, setOpen] = useState(false);
  if (affected.length === 0) return null;
  const label = `${refused ? 'Key refresh refused' : 'Key rotation needed'} (${affected.length})`;

  return (
    <div className="relative">
      <button
        type="button"
        aria-expanded={open}
        aria-controls="secret-health-list"
        onClick={() => setOpen((o) => !o)}
        className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1 text-sm font-semibold shadow-sm focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 ${
          SOLID[refused ? 'danger' : 'warning']
        }`}
      >
        <IconKey size={16} aria-hidden="true" />
        {label}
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
          <li>
            <Link to="/help/key-rotation" className="font-medium text-accent hover:underline">
              How to rotate, step by step
            </Link>
          </li>
        </ul>
      )}
    </div>
  );
}
