/**
 * File: ForbiddenPage.tsx
 * Rendered by `RouteGuard` when the signed-in session's role doesn't cover the requested route.
 * Purely a UX nicety -- the real authority is the server's own policy check on every write call.
 */
export function ForbiddenPage() {
  return (
    <div className="p-6">
      <h1 className="text-xl font-display font-semibold text-ink mb-2">Not authorized</h1>
      <p className="text-sm text-ink-soft">Your current role doesn't have access to this page.</p>
    </div>
  );
}
