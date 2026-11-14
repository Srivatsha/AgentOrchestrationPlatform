/**
 * File: NodeTypesTab.tsx
 * Added 2026-11-13 (build-library-console). The Agent Hub's Node types tab: a read-only table of the node types
 * Workflow Studio can place on a canvas. There is no server endpoint for node types, so the Console's own Studio
 * registry is the only source; the table is built from it and nothing is invented. Because the registry is
 * compiled into the Console there is no loading, error or 403 state here (the connector list that seeds
 * toolkit.http is empty in this view, which does not change the type list). The registry can be injected for tests.
 */
import { useMemo } from 'react';
import { buildNodeTypeRegistry, type NodeTypeRegistry } from '../../studio/domain/nodeTypes/registry';
import { EmptyState, ReadOnlyNote } from '../ui';
import { IconStudio } from '../icons';

/**
 * The Node types tab.
 * @param props An optional registry (tests inject one); the Studio registry by default.
 * @returns A table of type id, name, group, category and property count, or an empty state.
 * @remarks Steps: build the registry once; list each definition's type id, display name, palette group (or category), sub-label and number of properties.
 */
export function NodeTypesTab({ registry }: { registry?: NodeTypeRegistry } = {}) {
  const types = useMemo(() => Array.from((registry ?? buildNodeTypeRegistry([])).values()), [registry]);
  return (
    <section aria-label="Node types" className="flex flex-col gap-3">
      <ReadOnlyNote>These are the steps Workflow Studio can place on a canvas. They come from Studio itself and cannot be edited here.</ReadOnlyNote>
      {types.length === 0 ? (
        <EmptyState icon={<IconStudio size={28} />} title="No node types" description="Studio has no node types registered." />
      ) : (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Node types available in Workflow Studio</caption>
            <thead>
              <tr>
                <th scope="col">Type</th>
                <th scope="col">Name</th>
                <th scope="col">Group</th>
                <th scope="col">Category</th>
                <th scope="col">Description</th>
                <th scope="col" className="text-right">
                  Properties
                </th>
              </tr>
            </thead>
            <tbody>
              {types.map((t) => (
                <tr key={t.typeId}>
                  <td className="font-mono">{t.typeId}</td>
                  <td>{t.displayName}</td>
                  <td>{t.paletteGroup ?? '—'}</td>
                  <td>{t.category}</td>
                  <td className="text-ink-soft">{t.subLabel ?? '—'}</td>
                  <td className="text-right tabular-nums">{Object.keys(t.getPropertySchema()).length}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
