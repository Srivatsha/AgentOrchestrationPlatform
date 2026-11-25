/**
 * File: PersonaPermissionGrid.tsx
 * The Personas page's "Personas and permissions" grid, transposed: permissions are rows grouped by area (each group a collapsible
 * header row with its count), personas are columns. A "Level" column (Tenant or Project) follows the permission name; a Level
 * filter and a search box narrow the rows. A check (or a dash) marks whether a persona grants the permission. Read-only by design.
 * Fixed layout with compact persona headers, a sticky header row and a sticky first column in case a narrow screen scrolls.
 * Presentational; tokens only.
 * Transposed 2026-11-25 (owner feedback).
 */
import { useState } from 'react';
import type { Persona } from '@/shared/api/IPersonaClient';
import { IconCheck, IconChevronDown, IconChevronRight, IconSearch } from '@/shared/ui/icons';
import { groupPermissions, permissionLabel, permissionLevel } from './permissionGroups';

/** Props of {@link PersonaPermissionGrid}. */
export interface PersonaPermissionGridProps {
  /** The personas to show as columns. */
  readonly personas: readonly Persona[];
}

/** The level filter choices. */
type LevelFilter = 'All' | 'Tenant' | 'Project';

/**
 * Renders the permissions-by-personas grid.
 * @param props See {@link PersonaPermissionGridProps}.
 * @returns A filter bar, two explanatory lines and a read-only table.
 * @remarks
 * Steps:
 * 1. Collect every code any persona grants, filter by level and by the search text (label or code), and group by area.
 * 2. Per group draw a header-row button (aria-expanded) with its name and count of shown permissions; collapsing hides its rows.
 * 3. Per permission draw label + muted code, its level, then a check or dash per persona with an accessible name.
 */
export function PersonaPermissionGrid({ personas }: PersonaPermissionGridProps) {
  const [level, setLevel] = useState<LevelFilter>('All');
  const [search, setSearch] = useState('');
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const q = search.trim().toLowerCase();
  const codes = personas
    .flatMap((p) => p.permissionCodes)
    .filter((c) => (level === 'All' || permissionLevel(c) === level) && (!q || c.toLowerCase().includes(q) || permissionLabel(c).toLowerCase().includes(q)));
  const groups = groupPermissions(codes);

  /** Flips one group between open and collapsed. */
  function toggle(title: string): void {
    const next = new Set(collapsed);
    if (next.has(title)) next.delete(title);
    else next.add(title);
    setCollapsed(next);
  }

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-end gap-4">
        <div className="w-full max-w-sm">
          <label className="field-label" htmlFor="persona-permission-search">
            Search permissions
          </label>
          <div className="relative">
            <IconSearch size={14} aria-hidden="true" className="pointer-events-none absolute left-2 top-1/2 -translate-y-1/2 text-ink-muted" />
            <input id="persona-permission-search" type="search" className="field-input pl-7" placeholder="Label or code" value={search} onChange={(e) => setSearch(e.target.value)} />
          </div>
        </div>
        <div>
          <label className="field-label" htmlFor="persona-permission-level">
            Level
          </label>
          <select id="persona-permission-level" className="field-input" value={level} onChange={(e) => setLevel(e.target.value as LevelFilter)}>
            <option value="All">All</option>
            <option value="Tenant">Tenant</option>
            <option value="Project">Project</option>
          </select>
        </div>
      </div>
      <div className="text-sm text-ink-soft">
        <p>Built-in personas; changing permissions comes later.</p>
        <p>Levels follow today&apos;s rules; separate Tenant Admin and Project Admin permissions come later.</p>
      </div>
      <div className="table-card overflow-x-auto">
        <table className="data-table table-fixed" data-testid="persona-permission-grid">
          <caption className="sr-only">Which permissions each persona grants</caption>
          <colgroup>
            <col className="w-[38%]" />
            <col className="w-24" />
            {personas.map((p) => (
              <col key={p.roleId} />
            ))}
          </colgroup>
          <thead>
            <tr>
              <th scope="col" className="sticky left-0 z-10">
                Permission
              </th>
              <th scope="col">Level</th>
              {personas.map((p) => (
                <th key={p.roleId} scope="col" className="truncate px-1 text-center" title={p.name}>
                  {p.name}
                </th>
              ))}
            </tr>
          </thead>
          {groups.length === 0 && (
            <tbody>
              <tr>
                <td colSpan={personas.length + 2} className="text-sm text-ink-soft" role="status">
                  No permissions match.
                </td>
              </tr>
            </tbody>
          )}
          {groups.map((g) => {
            const open = !collapsed.has(g.title);
            return (
              <tbody key={g.title} data-testid={`group-${g.title}`}>
                <tr className="bg-surface-2">
                  <td colSpan={personas.length + 2} className="py-1">
                    <button
                      type="button"
                      aria-expanded={open}
                      onClick={() => toggle(g.title)}
                      className="flex items-center gap-1 text-sm font-semibold text-ink focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent"
                    >
                      {open ? <IconChevronDown size={14} aria-hidden="true" /> : <IconChevronRight size={14} aria-hidden="true" />}
                      {g.title}
                      <span className="font-normal text-ink-muted">({g.codes.length})</span>
                    </button>
                  </td>
                </tr>
                {open &&
                  g.codes.map((code) => (
                    <tr key={code} data-testid={`permission-row-${code}`} className="h-10">
                      <td className="sticky left-0 z-10 truncate bg-surface py-1">
                        <span className="text-ink">{permissionLabel(code)}</span>
                        <span className="block truncate text-xs text-ink-muted">{code}</span>
                      </td>
                      <td className="py-1 text-sm text-ink-soft">{permissionLevel(code)}</td>
                      {personas.map((p) => {
                        const has = p.permissionCodes.includes(code);
                        return (
                          <td key={p.roleId} className="py-1 text-center">
                            {has ? (
                              <span role="img" aria-label="has permission" data-granted="true" title={`${p.name}: ${code}`} className="inline-flex text-success">
                                <IconCheck size={14} aria-hidden="true" />
                              </span>
                            ) : (
                              <span role="img" aria-label="no permission" data-granted="false" title={`${p.name}: ${code}`} className="text-ink-muted">
                                –
                              </span>
                            )}
                          </td>
                        );
                      })}
                    </tr>
                  ))}
              </tbody>
            );
          })}
        </table>
      </div>
    </div>
  );
}
