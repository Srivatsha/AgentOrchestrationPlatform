/**
 * File: ApprovalSummaryCards.tsx
 * The four summary cards above the Approvals tabs: Inbox, Overdue (past SLA), Due in 24 h and Completed this week (with the average time from request to decision).
 * Each card is a button that opens the matching tab with its filter (the page applies it and shows a removable chip). Numbers come from one read of the
 * summary route, so each equals the list it opens. Overdue turns red when above zero and says so in words ("needs attention"), never by colour alone;
 * every card has an accessible name that carries its number and what clicking does.
 */
import type { ReactNode } from 'react';
import type { ApprovalSummary } from '@/shared/api/types';
import { formatDecisionTime } from './weekWindow';

/** The card filters the page understands (held in the URL as `?filter=`). */
export type SummaryFilter = 'overdue' | 'due24h' | 'week';

/** Props of {@link ApprovalSummaryCards}. */
export interface ApprovalSummaryCardsProps {
  /** The numbers, or null while they load (cards show an en dash). */
  summary: ApprovalSummary | null;
  /** The active card (its filter), or null when the tab has none; marks the card pressed. */
  active: SummaryFilter | 'inbox' | null;
  /** Called when a card is chosen: 'inbox' for the Inbox card, otherwise the card's filter. */
  onChoose(choice: SummaryFilter | 'inbox'): void;
}

/** One card: a button with a small heading, the number and a sub line. */
function Card({ testId, label, value, sub, pressed, tone, accessibleName, onClick }: { testId: string; label: string; value: ReactNode; sub?: ReactNode; pressed: boolean; tone?: 'danger'; accessibleName: string; onClick(): void }) {
  return (
    <button
      type="button"
      data-testid={testId}
      aria-pressed={pressed}
      aria-label={accessibleName}
      onClick={onClick}
      className={`card flex min-w-[10rem] flex-1 flex-col items-start gap-0.5 text-left transition-colors hover:bg-surface-2 ${pressed ? 'ring-2 ring-accent' : ''} ${tone === 'danger' ? 'border-danger' : ''}`}
    >
      <span className="text-xs font-medium uppercase tracking-wide text-ink-muted">{label}</span>
      <span className={`font-display text-2xl font-semibold ${tone === 'danger' ? 'text-danger' : 'text-ink'}`}>{value}</span>
      {sub && <span className={`text-xs ${tone === 'danger' ? 'font-medium text-danger' : 'text-ink-soft'}`}>{sub}</span>}
    </button>
  );
}

/**
 * Renders the four summary cards.
 * @param props See {@link ApprovalSummaryCardsProps}.
 * @returns The card row.
 * @remarks
 * Steps:
 * 1. Show each number (an en dash while loading).
 * 2. Overdue is red and adds the words "needs attention" when above zero.
 * 3. Completed this week shows the count and "avg 2 h 10 min" (or "no decisions yet" with zero).
 * 4. Each card is a button; its accessible name carries the number and the action.
 */
export function ApprovalSummaryCards({ summary, active, onChoose }: ApprovalSummaryCardsProps) {
  const n = (v: number | undefined) => (v === undefined ? '–' : String(v));
  const overdueHot = (summary?.overdue ?? 0) > 0;
  return (
    <div className="mb-3 flex flex-wrap gap-3" role="group" aria-label="Approvals summary">
      <Card testId="summary-inbox" label="Inbox" value={n(summary?.inbox)} pressed={active === 'inbox'} accessibleName={`Inbox, ${n(summary?.inbox)} waiting. Open the Inbox.`} onClick={() => onChoose('inbox')} />
      <Card
        testId="summary-overdue"
        label="Overdue (past SLA)"
        value={n(summary?.overdue)}
        sub={overdueHot ? 'Needs attention' : undefined}
        tone={overdueHot ? 'danger' : undefined}
        pressed={active === 'overdue'}
        accessibleName={`Overdue, past SLA, ${n(summary?.overdue)}${overdueHot ? ', needs attention' : ''}. Show only overdue items in the Inbox.`}
        onClick={() => onChoose('overdue')}
      />
      <Card testId="summary-due" label="Due in 24 h" value={n(summary?.dueSoon)} pressed={active === 'due24h'} accessibleName={`Due in 24 hours, ${n(summary?.dueSoon)}. Show only items due soon in the Inbox.`} onClick={() => onChoose('due24h')} />
      <Card
        testId="summary-completed"
        label="Completed this week"
        value={n(summary?.completedCount)}
        sub={summary ? (summary.completedCount === 0 ? 'No decisions yet' : `avg ${formatDecisionTime(summary.averageDecisionSeconds)}`) : undefined}
        pressed={active === 'week'}
        accessibleName={`Completed this week, ${n(summary?.completedCount)}${summary && summary.completedCount > 0 ? `, average ${formatDecisionTime(summary.averageDecisionSeconds)} from request to decision` : ''}. Show this week's completed items.`}
        onClick={() => onChoose('week')}
      />
    </div>
  );
}
