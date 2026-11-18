/**
 * File: TenantMenu.tsx
 * The header's tenant badge. With two or more memberships it is a menu button listing the caller's
 * tenants (the current one marked and non-switching); with one, it is the plain name badge and no
 * menu. Presentational: it receives the memberships and an `onSwitch` callback, so it knows nothing
 * about how a switch is performed (that is the auth seam's job). Follows the WAI-ARIA menu button
 * pattern like `UserMenu`: Escape closes and returns focus, Up/Down/Home/End move, outside click closes.
 * Updated 2026-11-11 (build-console-brand): the trigger is styled for the red header band (header ink, darker-red hover, white focus ring).
 */
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import type { TenantMembership } from '@/shared/api/types';
import { IconCheck, IconChevronDown } from '@/shared/ui/icons';

/** Props of {@link TenantMenu}. */
export interface TenantMenuProps {
  /** The current tenant's display label (name, or the id as a fallback while names load). */
  label: string;
  /** Full tenant id for the badge tooltip. */
  tenantId?: string;
  /** The caller's memberships; fewer than two means no menu. */
  memberships: readonly TenantMembership[];
  /** Called with the chosen tenant id (never for the current tenant). */
  onSwitch(tenantId: string): void;
  /** True while a switch is in flight; the menu button is disabled. */
  switching?: boolean;
}

/**
 * Renders the tenant badge or the tenant menu.
 * @param props See {@link TenantMenuProps}.
 * @remarks
 * Steps:
 * 1. With fewer than two memberships render the static badge, exactly as before.
 * 2. Otherwise render a button that toggles a menu; opening focuses the current tenant's item.
 * 3. Choosing a non-current tenant closes the menu and calls `onSwitch`; choosing the current one only closes it.
 * 4. Escape, arrow keys and an outside pointer-down behave as in the user menu.
 */
export function TenantMenu({ label, tenantId, memberships, onSwitch, switching }: TenantMenuProps) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuId = useId();

  useEffect(() => {
    if (!open) return;
    const items = rootRef.current?.querySelectorAll<HTMLElement>('[role="menuitemradio"]');
    const current = rootRef.current?.querySelector<HTMLElement>('[role="menuitemradio"][aria-checked="true"]');
    (current ?? items?.[0])?.focus();
    /** Closes the menu when the pointer goes down anywhere outside it. */
    function onPointerDown(e: PointerEvent) {
      if (!rootRef.current?.contains(e.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  const badgeClass =
    'inline-flex min-w-0 items-center gap-1.5 rounded-full border border-header-divider bg-header-hover px-2.5 py-1 text-xs text-header-ink';
  const dot = <span className="h-1.5 w-1.5 flex-none rounded-full bg-header-mark" aria-hidden="true" />;

  if (memberships.length < 2) {
    return (
      <span className={badgeClass} title={tenantId ? `Current tenant (${tenantId})` : 'Current tenant'}>
        {dot}
        <span className="truncate">{label}</span>
      </span>
    );
  }

  /** Handles Escape and arrow navigation while the menu is open. */
  function onMenuKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === 'Escape') {
      e.preventDefault();
      setOpen(false);
      buttonRef.current?.focus();
      return;
    }
    if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) return;
    const items = Array.from(e.currentTarget.querySelectorAll<HTMLElement>('[role="menuitemradio"]'));
    const index = items.indexOf(document.activeElement as HTMLElement);
    let next = index;
    if (e.key === 'ArrowDown') next = (index + 1) % items.length;
    else if (e.key === 'ArrowUp') next = (index - 1 + items.length) % items.length;
    else if (e.key === 'Home') next = 0;
    else next = items.length - 1;
    e.preventDefault();
    items[next]?.focus();
  }

  return (
    <div ref={rootRef} className="relative min-w-0">
      <button
        ref={buttonRef}
        type="button"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        aria-label={`Tenant: ${label}. Switch tenant`}
        disabled={switching}
        title="Switch tenant"
        onClick={() => setOpen((o) => !o)}
        className={`${badgeClass} header-control rounded-full hover:bg-header-active disabled:opacity-60`}
      >
        {dot}
        <span className="truncate">{label}</span>
        <IconChevronDown size={12} aria-hidden="true" />
      </button>
      {open && (
        <div
          id={menuId}
          role="menu"
          aria-label="Switch tenant"
          onKeyDown={onMenuKeyDown}
          className="absolute left-0 z-40 mt-1 w-64 rounded-md border border-line bg-surface-raised p-1 shadow-md"
        >
          {memberships.map((m) => (
            <button
              key={m.tenantId}
              type="button"
              role="menuitemradio"
              aria-checked={m.isCurrent}
              onClick={() => {
                setOpen(false);
                if (m.isCurrent) buttonRef.current?.focus();
                else onSwitch(m.tenantId);
              }}
              className="flex w-full items-start gap-2 rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
            >
              <span className="mt-0.5 w-3.5 flex-none text-accent" aria-hidden="true">
                {m.isCurrent && <IconCheck size={14} />}
              </span>
              <span className="min-w-0">
                <span className="block truncate font-medium">{m.tenantName}</span>
                <span className="block truncate text-xs text-ink-muted">
                  {m.personas.length > 0 ? m.personas.join(', ') : 'No personas'}
                  {m.isCurrent ? ' (current)' : ''}
                </span>
              </span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
