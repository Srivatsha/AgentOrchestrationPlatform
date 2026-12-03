/**
 * File: RouterDecisionBox.tsx
 * The "Took: <line>" box of a Router step on the run page (queue step 17.1a, build-router-step). It says in plain words which line the run took and why, which other
 * lines there were (with their descriptions), and whether the fallback was used: a fallback reads "Took: <line> (fallback)" with the plain cause. Token and cost totals are
 * not repeated here: a Router step is an agent step, so the Agent block beside this box already shows model calls, tokens and cost.
 * The reason is the agent's own words (untrusted model text), so it is drawn only as plain text through React, never as HTML or markup; the server has already cleaned and cut it.
 * Only words and tokens from the design system are used; the fallback is told by words and a "Fallback" chip, never by colour alone. The sub-steps tree is 17.1b, not here.
 */
import type { RunStepRouterDto } from '@/shared/api/IRunStepsClient';
import { StepChip } from './StepChip';

/** The word the server records as the reason when the fallback was taken; it is not a model reason, so it is never shown as one. */
const FALLBACK_REASON = 'fallback';

/**
 * The box that shows what a Router step decided.
 * @param props The router part of a step item.
 * @returns A labelled group: the line taken, why, the other lines and the status.
 * @remarks
 * Steps:
 * 1. The heading reads "Took: <line>", with " (fallback)" and a Fallback chip when the fallback was used; a needs-review answer gets a Needs review chip and a sentence.
 * 2. A normal choice shows "Why:" and the agent's reason as plain text. A fallback instead says the agent could not decide and shows the cause ("Cause: ..."), never the word "fallback" as a reason.
 * 3. The other lines (those not taken) are listed with their descriptions; the fallback line is marked as such.
 */
export function RouterDecisionBox({ router }: { router: RunStepRouterDto }) {
  const fallbackUsed = router.fallbackUsed || router.status === 'fallback';
  const others = router.lines.filter((l) => !l.taken);
  const reason = (router.reason ?? '').trim();
  const showReason = !fallbackUsed && reason !== '' && reason.toLowerCase() !== FALLBACK_REASON;
  return (
    <div className="flex flex-col gap-2 rounded-md border border-border bg-surface-2 px-3 py-2" role="group" aria-label="Router decision" data-testid="router-decision">
      <div className="flex flex-wrap items-center gap-2">
        <p className="m-0 text-sm font-semibold text-ink" data-testid="router-took">
          Took: {router.line}
          {fallbackUsed ? ' (fallback)' : ''}
        </p>
        {fallbackUsed && <StepChip label="Fallback" tone="warning" />}
        {router.status === 'needs_review' && <StepChip label="Needs review" tone="info" />}
      </div>

      {fallbackUsed ? (
        <p className="m-0 text-sm text-ink" data-testid="router-cause">
          The agent could not decide, so the fallback line was taken. Cause: {router.cause && router.cause.trim() !== '' ? router.cause : 'not recorded'}.
        </p>
      ) : (
        showReason && (
          <p className="m-0 whitespace-pre-wrap break-words text-sm text-ink" data-testid="router-reason">
            <span className="font-medium">Why: </span>
            {reason}
          </p>
        )
      )}
      {!fallbackUsed && router.status === 'needs_review' && (
        <p className="m-0 text-xs text-ink-soft" data-testid="router-needs-review">
          The agent chose this line but said a person should look at it.
        </p>
      )}

      {others.length > 0 && (
        <div data-testid="router-other-lines">
          <p className="m-0 text-xs uppercase tracking-wide text-ink-soft">Other lines</p>
          <ul className="m-0 flex list-none flex-col gap-0.5 p-0">
            {others.map((l) => (
              <li key={l.name} className="text-sm text-ink" data-testid="router-other-line">
                <span className="font-medium">{l.name}</span>
                {router.fallbackLine === l.name && <span className="text-xs text-ink-soft"> (fallback line)</span>}
                {l.description && <span className="text-ink-soft">: {l.description}</span>}
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}
