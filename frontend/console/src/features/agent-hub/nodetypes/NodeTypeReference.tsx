/**
 * File: NodeTypeReference.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). The node type reference: a table of every node type the
 * platform can run (key, display name, category, a one-line description, whether a retry policy applies) with category
 * chips and a search box on top. A row's Details button opens a drawer with that type's properties (name, type,
 * required, bindable, role, default, allowed values, and whether Studio edits it yet), outputs, retry and failure
 * behaviour, limits and a worked example. A link points to the developer guide on extending node types. It reads the
 * server's descriptor list through `INodeTypeReferenceClient` (`GET /api/v1/node-types`), the one source Agent Hub's
 * Node types tab and Workflow Studio share, never the Studio registry. Read only: node types are extended by code, not
 * here. Loading, empty, error and 403 states follow the other Agent Hub tabs.
 * Updated 2026-11-15 (owner feedback: hard to read): the list-and-detail split became a table, chips and a drawer built
 * from the shared catalog components. The Agent Hub tab holds its filters in the URL (`urlState`); the Studio palette's
 * modal keeps them in state so the page behind is not disturbed.
 */
import { useMemo, useState } from 'react';
import { Pager, usePaging } from '@/shared/ui/Pager';
import { Link } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { NodeTypeDescriptor } from '@/shared/api/INodeTypeReferenceClient';
import { Button, CodeBlock, EmptyState } from '@/shared/ui';
import { IconStudio } from '@/shared/ui/icons';
import { ChipFilterBar, ALL_CHIPS, type ChipOption } from '../catalog/ChipFilterBar';
import { DetailsButton, DetailsDrawer } from '../catalog/DetailsDrawer';
import { TruncatedText } from '../catalog/TruncatedText';
import { useCatalogFilters } from '../catalog/useCatalogFilters';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';

/** The help page that explains how to add a node type or a connector operation. */
export const EXTENDING_GUIDE_PATH = '/help/extending-node-types-and-connectors';

/**
 * Tells whether a descriptor matches the search text.
 * @param d The descriptor.
 * @param query The search text; every word must appear (case-insensitive).
 * @returns True when each word appears in the key, name, group, category, description or a property name.
 */
export function nodeTypeMatches(d: NodeTypeDescriptor, query: string): boolean {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return true;
  const haystack = [d.key, d.displayName, d.group, d.category, d.description, ...d.properties.map((p) => p.name)].join(' ').toLowerCase();
  return words.every((w) => haystack.includes(w));
}

/**
 * Words a category for display.
 * @param category The descriptor's category (action, decision, human or control).
 * @returns The category with a capital first letter.
 */
export function categoryLabel(category: string): string {
  return category.charAt(0).toUpperCase() + category.slice(1);
}

/**
 * Builds the category chips of a descriptor list.
 * @param all Every descriptor.
 * @returns One chip per category in first-seen (palette) order with its count.
 */
export function nodeTypeChips(all: readonly NodeTypeDescriptor[]): ChipOption[] {
  const counts = new Map<string, number>();
  for (const d of all) counts.set(d.category, (counts.get(d.category) ?? 0) + 1);
  return [...counts.entries()].map(([category, count]) => ({ id: category, label: categoryLabel(category), count }));
}

/**
 * The reference.
 * @param props `initialKey` opens that node type's details when the reference opens (for example from the palette); `urlState` keeps the filters in the URL (Agent Hub) instead of in state (modals).
 * @returns The chips, the search box and the type table, with the drawer of the opened type, or a loading, empty, error or forbidden state.
 * @remarks
 * Steps:
 * 1. Load the descriptors once through the narrow client.
 * 2. Filter by the category chip and the search text.
 * 3. A row's Details button (or `initialKey`) opens the drawer for that type; nothing is editable.
 */
export function NodeTypeReference({ initialKey = null, urlState = false }: { initialKey?: string | null; urlState?: boolean }) {
  const { nodeTypeReferenceClient } = useClients();
  const { state, reload } = useHubLoad(() => nodeTypeReferenceClient.listNodeTypes(), [nodeTypeReferenceClient]);
  const { values, set, clear } = useCatalogFilters(['cat', 'q'], urlState);
  const [openKey, setOpenKey] = useState<string | null>(initialKey);

  const all = state.status === 'ready' ? state.data : [];
  const chips = useMemo(() => nodeTypeChips(all), [all]);
  const chip = chips.some((c) => c.id === values.cat) ? values.cat : ALL_CHIPS;
  const query = values.q ?? '';
  const matches = useMemo(() => all.filter((d) => (chip === ALL_CHIPS || d.category === chip) && nodeTypeMatches(d, query)), [all, chip, query]);
  const paging = usePaging(matches.length, { resetKey: `${chip}|${query}` });
  const opened = openKey ? all.find((d) => d.key === openKey) : undefined;
  const filtered = chip !== ALL_CHIPS || query.trim() !== '';

  return (
    <section aria-label="Node type reference" className="flex flex-col gap-3">
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="node types" onRetry={reload} />
      {state.status === 'ready' && state.data.length === 0 && (
        <EmptyState icon={<IconStudio size={28} />} title="No node types" description="The platform has no node types registered." />
      )}
      {state.status === 'ready' && state.data.length > 0 && (
        <>
          <ChipFilterBar label="Filter node types by category" total={all.length} options={chips} value={chip} onChange={(id) => set('cat', id === ALL_CHIPS ? '' : id)} />
          <div className="flex flex-wrap items-end justify-between gap-3">
            <div className="flex items-end gap-3">
              <div>
                <label className="field-label" htmlFor="node-type-search">
                  Search node types
                </label>
                <input id="node-type-search" type="search" className="field-input" value={query} onChange={(e) => set('q', e.target.value)} placeholder="Name, key or property" />
              </div>
              <p className="text-sm text-ink-soft" aria-live="polite">{`Showing ${matches.length} of ${all.length}`}</p>
            </div>
            <p className="text-sm text-ink-soft">
              Node types are added by code, not here.{' '}
              <Link className="text-accent underline" to={EXTENDING_GUIDE_PATH}>
                Read the developer guide
              </Link>
              .
            </p>
          </div>
          {matches.length === 0 ? (
            <EmptyState
              icon={<IconStudio size={28} />}
              title="No node types match"
              description="Nothing matches the category and search you chose."
              action={
                filtered ? (
                  <Button variant="secondary" size="sm" onClick={clear}>
                    Clear filters
                  </Button>
                ) : undefined
              }
            />
          ) : (
            <div className="overflow-x-auto rounded-md border border-line bg-surface">
              <table className="data-table">
                <caption className="sr-only">Node types</caption>
                <thead>
                  <tr>
                    <th scope="col">Type</th>
                    <th scope="col">Display name</th>
                    <th scope="col">Category</th>
                    <th scope="col">Description</th>
                    <th scope="col">Retry</th>
                    <th scope="col">
                      <span className="sr-only">Details</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {paging.slice(matches).map((d) => (
                    <tr key={d.key} data-testid={`node-type-${d.key}`}>
                      <td className="font-mono text-xs">{d.key}</td>
                      <td className="font-medium text-ink">{d.displayName}</td>
                      <td className="text-ink-soft">{categoryLabel(d.category)}</td>
                      <td>
                        <TruncatedText text={d.description} maxWidthClass="max-w-xs" />
                      </td>
                      <td>{d.behaviour.retrySupported ? 'Yes' : 'No'}</td>
                      <td className="text-right">
                        <DetailsButton verb="Details" itemName={d.displayName} onOpen={() => setOpenKey(d.key)} />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <Pager paging={paging} label="Node types pages" className="border-t border-line px-3" />
            </div>
          )}
        </>
      )}
      {opened && (
        <DetailsDrawer title={`${opened.displayName} details`} onClose={() => setOpenKey(null)}>
          <NodeTypeDetail descriptor={opened} />
        </DetailsDrawer>
      )}
    </section>
  );
}

/**
 * The detail of one node type, shown in the drawer.
 * @param props The descriptor.
 * @returns Header, properties, outputs, behaviour, limits and the example.
 * @remarks Steps: header with key, group, category and execution model; a properties table where a property Studio does not edit yet says so; outputs (or "No outputs"); retry and failure text; limits; the example as read-only JSON.
 */
function NodeTypeDetail({ descriptor: d }: { descriptor: NodeTypeDescriptor }) {
  return (
    <article aria-label={`${d.displayName} node type`} className="flex min-w-0 flex-col gap-4">
      <header>
        <p className="text-sm text-ink-soft">
          <span className="font-mono">{d.key}</span>
          {` · ${d.group} · ${d.category} · ${d.executionModel === 'Activity' ? 'runs as an activity' : 'run by the orchestrator'}`}
        </p>
        <p className="mt-1 text-sm text-ink">{d.description}</p>
      </header>

      <section aria-label="Properties" className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold text-ink">Properties</h3>
        {d.properties.length === 0 ? (
          <p className="text-sm text-ink-muted">This node type reads no properties.</p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table">
              <caption className="sr-only">{`Properties of ${d.displayName}`}</caption>
              <thead>
                <tr>
                  <th scope="col">Name</th>
                  <th scope="col">Type</th>
                  <th scope="col">Required</th>
                  <th scope="col">Bindable</th>
                  <th scope="col">Role</th>
                  <th scope="col">Default</th>
                  <th scope="col">Description</th>
                </tr>
              </thead>
              <tbody>
                {d.properties.map((p) => (
                  <tr key={p.name}>
                    <td className="font-mono">{p.name}</td>
                    <td>{p.type}</td>
                    <td>{p.required ? 'Yes' : 'No'}</td>
                    <td>{p.bindable ? 'Yes' : 'No'}</td>
                    <td>{p.role}</td>
                    <td className="font-mono">{p.defaultValue ?? <span className="text-ink-muted">None</span>}</td>
                    <td className="text-ink-soft">
                      {p.description}
                      {p.allowedValues && p.allowedValues.length > 0 && <span className="block text-xs">{`Allowed: ${p.allowedValues.join(', ')}`}</span>}
                      {!p.editableInStudio && <span className="block text-xs text-ink-muted">Read by the Runner; Studio does not edit this yet.</span>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section aria-label="Outputs" className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold text-ink">Outputs</h3>
        {d.outputs.length === 0 ? (
          <p className="text-sm text-ink-muted">No outputs: a later node cannot reference anything this node produces.</p>
        ) : (
          <ul className="flex flex-col gap-1 text-sm">
            {d.outputs.map((o) => (
              <li key={o.name}>
                <span className="font-mono text-ink">{o.name}</span> <span className="text-ink-muted">({o.type})</span> <span className="text-ink-soft">{o.description}</span>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section aria-label="Retry and failure" className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold text-ink">Retry and failure</h3>
        <p className="text-sm text-ink-soft">
          <span className="font-medium text-ink">{d.behaviour.retrySupported ? 'Retry policy applies. ' : 'No retry policy. '}</span>
          {d.behaviour.retry}
        </p>
        <p className="text-sm text-ink-soft">
          <span className="font-medium text-ink">On failure. </span>
          {d.behaviour.failure}
        </p>
      </section>

      <section aria-label="Limits" className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold text-ink">Limits</h3>
        {d.limits.length === 0 ? (
          <p className="text-sm text-ink-muted">No limits beyond the run's own.</p>
        ) : (
          <ul className="flex flex-col gap-1 text-sm">
            {d.limits.map((l) => (
              <li key={l.name}>
                <span className="font-medium text-ink">{l.name}</span>: <span className="text-ink">{l.value}</span> <span className="text-ink-soft">{l.description}</span>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section aria-label="Example" className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold text-ink">Example</h3>
        <p className="text-sm text-ink-soft">{d.example.title}</p>
        <CodeBlock code={JSON.stringify(d.example.properties, null, 2)} language="json" label={`Example properties of ${d.displayName}`} testId={`node-example-${d.key}`} maxLines={30} />
      </section>
    </article>
  );
}
