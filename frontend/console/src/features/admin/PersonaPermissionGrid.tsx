/**
 * File: PersonaPermissionGrid.tsx
 * The Personas page's "Personas and permissions" grid: one row per persona, one column per permission (grouped under a heading
 * per area), a check where the persona's permission list includes the code. Read-only by design: the platform has no way to
 * change a persona's permissions yet. The first column stays in view while the wide grid scrolls sideways. Presentational.
 */
import type { Persona } from '@/shared/api/IPersonaClient';
import { IconCheck } from '@/shared/ui/icons';
import { codeLabel, groupPermissions } from './permissionGroups';

/** Props of {@link PersonaPermissionGrid}. */
export interface PersonaPermissionGridProps {
  /** The personas to show as rows. */
  readonly personas: readonly Persona[];
}

/**
 * Renders the personas-by-permissions grid.
 * @param props See {@link PersonaPermissionGridProps}.
 * @returns A scrollable, read-only table with a two-row header (area, then permission) and a sticky first column.
 * @remarks
 * Steps:
 * 1. Collect every code any persona grants and group them by area.
 * 2. Header row one: the area titles, each spanning its codes; row two: the code's label (full code as its tooltip).
 * 3. Body: one row per persona; a check where the persona grants the code, otherwise a dash. Each cell has an accessible name.
 */
export function PersonaPermissionGrid({ personas }: PersonaPermissionGridProps) {
  const groups = groupPermissions(personas.flatMap((p) => p.permissionCodes));
  return (
    <div className="table-card overflow-x-auto">
      <table className="data-table" data-testid="persona-permission-grid">
        <caption className="sr-only">Which permissions each persona grants</caption>
        <thead>
          <tr>
            <th scope="col" rowSpan={2} className="sticky left-0 z-10 bg-surface-2">
              Persona
            </th>
            {groups.map((g) => (
              <th key={g.title} scope="colgroup" colSpan={g.codes.length} className="border-l border-line text-center" data-testid={`group-${g.title}`}>
                {g.title}
              </th>
            ))}
          </tr>
          <tr>
            {groups.flatMap((g) =>
              g.codes.map((code, i) => (
                <th key={code} scope="col" title={code} className={`whitespace-nowrap text-center text-xs font-normal ${i === 0 ? 'border-l border-line' : ''}`}>
                  {codeLabel(code)}
                </th>
              )),
            )}
          </tr>
        </thead>
        <tbody>
          {personas.map((p) => (
            <tr key={p.roleId} data-testid={`permission-row-${p.roleId}`}>
              <th scope="row" className="sticky left-0 z-10 whitespace-nowrap bg-surface text-left font-medium text-ink">
                {p.name}
              </th>
              {groups.flatMap((g) =>
                g.codes.map((code, i) => {
                  const has = p.permissionCodes.includes(code);
                  return (
                    <td key={code} className={`text-center ${i === 0 ? 'border-l border-line' : ''}`}>
                      <span role="img" aria-label={`${p.name}: ${code}, ${has ? 'granted' : 'not granted'}`} data-granted={has} className={has ? 'text-success' : 'text-ink-muted'}>
                        {has ? <IconCheck size={14} aria-hidden="true" /> : <span aria-hidden="true">–</span>}
                      </span>
                    </td>
                  );
                }),
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
