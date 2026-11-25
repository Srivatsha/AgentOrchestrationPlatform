/**
 * File: TypeStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 1 of the wizard: the connection type cards, grouped as Databases,
 * Files and storage and Services, each with its local icon and its name as text. A type whose engine is not registered
 * ("coming soon") is visible but cannot be chosen: the card is `aria-disabled`, its handler does nothing, and it says
 * "Coming soon" in words, so a keyboard or screen-reader user cannot pick it by accident (it stays focusable so it is
 * announced, unlike a natively disabled button). Once the connection has been saved as a draft the type is fixed, and
 * the other cards say so. Updated 2026-11-20 (build-console-polish): an unavailable card uses the shared disabled look (grey, dashed
 * edge) instead of faded opacity, and says why in words as before.
 */
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { TypeIcon } from '@/shared/ui/typeIcons/typeIcons';

/** The groups in display order. */
const GROUP_ORDER = ['Databases', 'Files and storage', 'Services'];

/**
 * The Type step.
 * @param props The cards, the chosen type key, whether the type is locked (a draft is saved) and the choose callback.
 * @returns One fieldset per group with a card per type.
 * @remarks Steps: group the cards (unknown groups last); an available card calls `onChoose`; a coming-soon card, or any other card once locked, only explains itself; the chosen card is `aria-pressed`.
 */
export function TypeStep({ cards, chosen, locked, onChoose }: { cards: readonly ConnectionTypeCard[]; chosen: string | null; locked: boolean; onChoose(card: ConnectionTypeCard): void }) {
  const groups = [...new Set([...GROUP_ORDER, ...cards.map((c) => c.group)])].filter((g) => cards.some((c) => c.group === g));
  return (
    <div className="flex flex-col gap-5" data-testid="type-step">
      <p className="text-sm text-ink-soft">What do you want to connect to? Pick one. The next steps ask only what it needs.</p>
      {locked && <p className="text-xs text-ink-muted">The type cannot change once a draft is saved. To use another type, start a new connection.</p>}
      {groups.map((group) => (
        <fieldset key={group} className="flex flex-col gap-2">
          <legend className="mb-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">{group}</legend>
          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-3">
            {cards
              .filter((c) => c.group === group)
              .map((c) => {
                const soon = c.status !== 'available';
                const blocked = soon || (locked && c.typeKey !== chosen);
                const note = soon ? 'Coming soon' : locked && c.typeKey !== chosen ? 'Not available for this connection' : null;
                return (
                  <button
                    key={c.typeKey}
                    type="button"
                    aria-pressed={chosen === c.typeKey}
                    aria-disabled={blocked || undefined}
                    aria-describedby={note ? `type-note-${c.typeKey}` : undefined}
                    data-testid={`type-card-${c.typeKey}`}
                    onClick={() => {
                      if (!blocked) onChoose(c);
                    }}
                    className={`flex items-center gap-3 rounded-md border p-3 text-left ${
                      chosen === c.typeKey ? 'border-accent bg-accent-tint' : 'border-control-border bg-surface'
                    } ${blocked ? 'cursor-not-allowed border-dashed border-disabled-line bg-disabled-bg text-disabled-ink' : 'shadow-sm hover:border-accent'}`}
                  >
                    <TypeIcon iconKey={c.iconKey} size={26} />
                    <span className="flex flex-col">
                      <span className="text-sm font-medium text-ink">{c.displayName}</span>
                      {note && (
                        <span id={`type-note-${c.typeKey}`} className="text-xs text-ink-muted">
                          {note}
                        </span>
                      )}
                    </span>
                  </button>
                );
              })}
          </div>
        </fieldset>
      ))}
    </div>
  );
}
