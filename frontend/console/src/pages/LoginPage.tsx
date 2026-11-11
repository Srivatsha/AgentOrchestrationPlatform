/**
 * File: LoginPage.tsx
 * Stands in for a real IdP login screen against this environment's dev-only token issuer (see
 * `AuthContext.tsx`'s own header). Clearly labelled as dev-only in the UI itself, not just in a
 * code comment -- an operator should never mistake this for a production sign-in flow.
 *
 * Updated 2026-11-11 (build-tenant-switcher): the ID text fields are gone. The page lists the dev users
 * (display name and email) from the dev-only listing endpoint, then the chosen user's tenants by name;
 * no GUID is shown anywhere (option values are list positions, never ids). The ids are posted to the
 * unchanged dev token endpoint from the chosen list entries.
 * Updated 2026-11-11 (build-console-brand): the card opens with the Swyft band (logo, divider, name) on the same header tokens, and the heading names the product.
 * Updated 2026-11-08 (build-console-design-system review): sign-in uses the shared primary button.
 */
import { useEffect, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { listDevUsers } from '../api/devAuthClient';
import { ApiError } from '../api/errors';
import type { DevUser } from '../api/types';
import { Alert, Button } from '../components/ui';
import { BrandLockup } from '../components/chrome/BrandLockup';
import { readAppInfo } from '../components/chrome/appInfo';

/** Renders the dev sign-in form (user picker, then tenant picker by name) and hands the resulting session to `AuthContext`. */
export function LoginPage() {
  const { signIn } = useAuth();
  const navigate = useNavigate();
  const [users, setUsers] = useState<DevUser[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [userIndex, setUserIndex] = useState('');
  const [tenantIndex, setTenantIndex] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  // Load the dev users once; a 404 means the dev endpoints are off in this environment.
  useEffect(() => {
    let cancelled = false;
    listDevUsers()
      .then((list) => {
        if (!cancelled) setUsers(list);
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setUsers([]);
        setLoadError(
          err instanceof ApiError && err.status === 404
            ? 'The dev sign-in is not available in this environment.'
            : 'Could not load the list of dev users.',
        );
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const user = users && userIndex !== '' ? users[Number(userIndex)] : undefined;
  const tenant = user && tenantIndex !== '' ? user.tenants[Number(tenantIndex)] : undefined;

  /**
   * Picks a user and, when they belong to exactly one tenant, selects it too.
   * @param value The chosen list position, or empty for none.
   */
  function chooseUser(value: string) {
    setUserIndex(value);
    const chosen = users && value !== '' ? users[Number(value)] : undefined;
    setTenantIndex(chosen && chosen.tenants.length === 1 ? '0' : '');
  }

  /**
   * Submits the dev sign-in form and, on success, guarantees the caller lands on `/dashboard` with
   * a session already installed in `AuthContext` -- never a redirect racing ahead of the session.
   * @param e The form submit event; always prevented so the browser never performs a full navigation.
   * @remarks
   * Steps:
   * 1. Prevent the default form submission and clear any previous error; do nothing without a user and tenant.
   * 2. Set `isSubmitting` so the submit button disables and shows "Signing in..." for the duration.
   * 3. Call `signIn` with the chosen entries' ids, awaiting the real dev token issuer.
   * 4. On success, navigate to `/dashboard`, replacing the login entry so back-navigation doesn't
   *    return the user to the sign-in form.
   * 5. On failure, set a user-facing error message -- the server's own message for an `ApiError`,
   *    or a generic fallback for anything else -- without navigating.
   * 6. Regardless of outcome, clear `isSubmitting` in a `finally` so the button never stays disabled.
   */
  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    if (!user || !tenant) return;
    setIsSubmitting(true);
    try {
      await signIn({ userId: user.userId, tenantId: tenant.tenantId });
      navigate('/dashboard', { replace: true });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Sign-in failed.');
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center bg-bg px-4">
      <div className="w-full max-w-sm overflow-hidden rounded-lg border border-line bg-surface shadow-sm">
      <div className="flex h-header items-center border-b-[3px] border-header-rule bg-header-bg px-5 text-header-ink">
        <BrandLockup info={readAppInfo()} headingLevel={1} />
      </div>
      <form onSubmit={handleSubmit} className="p-6">
        <h2 className="text-xl font-display font-semibold text-ink mb-1">Sign in</h2>
        <p className="text-xs text-warning mb-4">
          Dev-only sign-in: issues a real JWT from the gateway's dev token issuer. No credential check -- never use
          this flow in a real deployment.
        </p>

        {loadError && (
          <Alert tone="danger" className="mb-3">
            {loadError}
          </Alert>
        )}

        <label className="field-label" htmlFor="devUser">
          User
        </label>
        <select
          id="devUser"
          className="field-input mb-3"
          value={userIndex}
          onChange={(e) => chooseUser(e.target.value)}
          disabled={users === null || users.length === 0}
          required
        >
          <option value="">{users === null ? 'Loading users...' : 'Choose a user'}</option>
          {(users ?? []).map((u, i) => (
            <option key={u.userId} value={String(i)}>
              {u.displayName} ({u.email})
            </option>
          ))}
        </select>

        <label className="field-label" htmlFor="devTenant">
          Tenant
        </label>
        <select
          id="devTenant"
          className="field-input mb-3"
          value={tenantIndex}
          onChange={(e) => setTenantIndex(e.target.value)}
          disabled={!user}
          required
        >
          <option value="">{user ? 'Choose a tenant' : 'Choose a user first'}</option>
          {(user?.tenants ?? []).map((t, i) => (
            <option key={t.tenantId} value={String(i)}>
              {t.tenantName}
            </option>
          ))}
        </select>

        <p className="text-xs text-ink-soft mb-4">
          What you can do comes from the personas assigned to this user in the database, not from this form.
        </p>

        {error && (
          <p className="text-sm text-danger mb-3" role="alert">
            {error}
          </p>
        )}

        <Button type="submit" variant="primary" className="w-full" disabled={isSubmitting || !user || !tenant}>
          {isSubmitting ? 'Signing in…' : 'Sign in'}
        </Button>
      </form>
      </div>
    </div>
  );
}
