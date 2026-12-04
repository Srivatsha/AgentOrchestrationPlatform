/**
 * File: KindChoiceDialog.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The first step of "New agent" when more than one kind is available: a card per available kind with the
 * server's full label and description. Choosing a card hands the kind to the page, which then shows the name form. The cards come from the kinds
 * the server lists as available; nothing here names a kind, and a kind code is never shown.
 */
import type { AgentKind } from '@/shared/api/IAgentCatalogClient';
import { Dialog } from '@/shared/ui/Dialog';

/**
 * The kind choice.
 * @param props The available kinds, the choice callback and the close callback.
 * @returns A modal with one card button per kind.
 * @remarks Steps: 1. One button per available kind (the parent only opens this when there are at least two). 2. A click calls `onChoose` with that kind. 3. Cancel and Escape close it.
 */
export function KindChoiceDialog({ kinds, onChoose, onClose }: { kinds: readonly AgentKind[]; onChoose(kind: AgentKind): void; onClose(): void }) {
  return (
    <Dialog title="New agent" onClose={onClose}>
      <div role="group" aria-label="Kind of agent" className="flex flex-col gap-2">
        {kinds.map((k) => (
          <button
            key={k.code}
            type="button"
            data-testid="kind-card"
            className="flex flex-col items-start gap-0.5 rounded-lg border border-line px-3 py-2 text-left hover:bg-surface-2 focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent"
            onClick={() => onChoose(k)}
          >
            <span className="text-sm font-medium text-ink">{k.label}</span>
            {k.description && <span className="text-xs text-ink-muted">{k.description}</span>}
          </button>
        ))}
      </div>
    </Dialog>
  );
}
