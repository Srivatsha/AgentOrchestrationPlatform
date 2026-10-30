/**
 * File: LoginPage.tsx
 * Stands in for a real IdP login screen against this environment's dev-only token issuer (see
 * `AuthContext.tsx`'s own header). Clearly labelled as dev-only in the UI itself, not just in a
 * code comment -- an operator should never mistake this for a production sign-in flow.
 */
import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { ApiError } from '../api/errors';

const ROLES = ['Operator', 'Viewer', 'Approver', 'Admin'] as const;

/** Known-good dev tenant seeded with real `execution.RunHistory` rows, pre-filled as a default. */
const DEV_TENANT_ID = '11111111-1111-1111-1111-111111111111';

/** Renders the dev sign-in form and hands the resulting session to `AuthContext`. */
export function LoginPage() {
  const { signIn } = useAuth();
  const navigate = useNavigate();
  const [userId, setUserId] = useState('22222222-2222-2222-2222-222222222222');
  const [tenantId, setTenantId] = useState(DEV_TENANT_ID);
  const [role, setRole] = useState<(typeof ROLES)[number]>('Admin');
  const [error, setError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  /**
   * Submits the dev sign-in form and, on success, guarantees the caller lands on `/dashboard` with
   * a session already installed in `AuthContext` -- never a redirect racing ahead of the session.
   * @param e The form submit event; always prevented so the browser never performs a full navigation.
   * @remarks
   * Steps:
   * 1. Prevent the default form submission and clear any previous error.
   * 2. Set `isSubmitting` so the submit button disables and shows "Signing in…" for the duration.
   * 3. Call `signIn` with the entered `userId`/`tenantId`/`role`, awaiting the real dev token issuer.
   * 4. On success, navigate to `/dashboard`, replacing the login entry so back-navigation doesn't
   *    return the user to the sign-in form.
   * 5. On failure, set a user-facing error message -- the server's own message for an `ApiError`,
   *    or a generic fallback for anything else -- without navigating.
   * 6. Regardless of outcome, clear `isSubmitting` in a `finally` so the button never stays disabled.
   */
  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setIsSubmitting(true);
    try {
      await signIn({ userId, tenantId, role });
      navigate('/dashboard', { replace: true });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Sign-in failed.');
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center bg-bg px-4">
      <form onSubmit={handleSubmit} className="w-full max-w-sm rounded-lg border border-line bg-surface p-6 shadow-sm">
        <h1 className="text-xl font-display font-semibold text-ink mb-1">Sign in</h1>
        <p className="text-xs text-warning mb-4">
          Dev-only sign-in: issues a real JWT from the gateway's dev token issuer. No credential check -- never use
          this flow in a real deployment.
        </p>

        <label className="block text-xs font-medium uppercase tracking-wide text-ink-soft mb-1" htmlFor="userId">
          User ID
        </label>
        <input
          id="userId"
          className="w-full rounded-sm border border-border bg-surface px-2 py-1.5 text-sm text-ink mb-3 font-mono"
          value={userId}
          onChange={(e) => setUserId(e.target.value)}
          required
        />

        <label className="block text-xs font-medium uppercase tracking-wide text-ink-soft mb-1" htmlFor="tenantId">
          Tenant ID
        </label>
        <input
          id="tenantId"
          className="w-full rounded-sm border border-border bg-surface px-2 py-1.5 text-sm text-ink mb-3 font-mono"
          value={tenantId}
          onChange={(e) => setTenantId(e.target.value)}
          required
        />

        <label className="block text-xs font-medium uppercase tracking-wide text-ink-soft mb-1" htmlFor="role">
          Role
        </label>
        <select
          id="role"
          className="w-full rounded-sm border border-border bg-surface px-2 py-1.5 text-sm text-ink mb-4"
          value={role}
          onChange={(e) => setRole(e.target.value as (typeof ROLES)[number])}
        >
          {ROLES.map((r) => (
            <option key={r} value={r}>
              {r}
            </option>
          ))}
        </select>

        {error && (
          <p className="text-sm text-danger mb-3" role="alert">
            {error}
          </p>
        )}

        <button
          type="submit"
          disabled={isSubmitting}
          className="w-full rounded-sm bg-accent px-3 py-2 text-sm font-medium text-accent-ink disabled:opacity-50"
        >
          {isSubmitting ? 'Signing in…' : 'Sign in'}
        </button>
      </form>
    </div>
  );
}
