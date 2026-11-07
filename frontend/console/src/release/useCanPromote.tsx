/**
 * File: useCanPromote.tsx
 * The ONE seam through which the release console decides whether the signed-in user is offered
 * Promote / Roll back. There is no `workflows.promote` permission yet and the Registry does no persona
 * checks (`build-permission-enforcement` adds both), so for now the answer is derived from the session's
 * role, using the same role pattern as the route guards: every role except Viewer may attempt a
 * promotion. Whatever this says is advisory UX only. The server still refuses what it does not allow
 * (maker-checker and separate-approver rules), and those refusals are shown verbatim by the
 * promotion panel. When a real permission exists, only `defaultPromoteRule` changes (or a provider
 * supplies a rule backed by it); no page or panel does.
 */
import { createContext, useContext, type ReactNode } from 'react';
import { useAuth, type Session } from '../auth/AuthContext';

/** Decides, from the current session (null when signed out), whether to offer promotion. */
export type PromoteRule = (session: Session | null) => boolean;

/**
 * The default rule: a signed-in session whose role is not Viewer may attempt to promote.
 * @param session The current session, or null.
 * @returns True when Promote / Roll back should be offered.
 */
export const defaultPromoteRule: PromoteRule = (session) => session !== null && session.role !== 'Viewer';

const PromoteRuleContext = createContext<PromoteRule>(defaultPromoteRule);

/**
 * Overrides the promote rule for a subtree (tests, or a future permission-backed rule).
 * @param rule The rule to apply below this provider.
 * @param children The subtree.
 */
export function PromoteRuleProvider({ rule, children }: { rule: PromoteRule; children: ReactNode }) {
  return <PromoteRuleContext.Provider value={rule}>{children}</PromoteRuleContext.Provider>;
}

/**
 * Whether the signed-in user should be offered Promote / Roll back.
 * @returns The current rule applied to the current session.
 */
export function useCanPromote(): boolean {
  const { session } = useAuth();
  return useContext(PromoteRuleContext)(session);
}
