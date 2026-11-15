/**
 * File: NodeTypeReference.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). The node type reference: a searchable list of every node type
 * the platform can run and, for the one selected, its properties (name, type, required, bindable, role, default,
 * allowed values, and whether Studio edits it yet), its outputs, retry and failure behaviour, limits and a worked
 * example, with a link to the developer guide on extending node types. It reads the server's descriptor list through
 * `INodeTypeReferenceClient` (`GET /api/v1/node-types`), the one source Agent Hub's Node types tab and Workflow Studio
 * share, never the Studio registry. Read only: node types are extended by code, not here. Loading, empty, error and
 * 403 states follow the other Agent Hub tabs.
 */
import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useClients } from '../../clients/ClientProvider';
import type { NodeTypeDescriptor } from '../../api/INodeTypeReferenceClient';
import { CodeBlock, EmptyState } from '../ui';
import { IconStudio } from '../icons';
import { HubLoadNotice } from '../agenthub/HubParts';
import { useHubLoad } from '../agenthub/useHubLoad';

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
 * The reference.
 * @param props `initialKey` selects a node type when the reference opens (for example from the palette); `heading` is the optional visible title.
 * @returns The search box, the type list and the selected type's detail, or a loading, empty, error or forbidden state.
 * @remarks
 * Steps:
 * 1. Load the descriptors once through the narrow client.
 * 2. Filter by the search text. The selected type is the chosen key when it is still listed, else the first match.
 * 3. Render the detail of the selected type; nothing is editable.
 */
export function NodeTypeReference({ initialKey = null }: { initialKey?: string | null }) {
  const { nodeTypeReferenceClient } = useClients();
  const { state, reload } = useHubLoad(() => nodeTypeReferenceClient.listNodeTypes(), [nodeTypeReferenceClient]);
  const [query, setQuery] = useState('');
  const [chosen, setChosen] = useState<string | null>(initialKey);

  const matches = useMemo(() => (state.status === 'ready' ? state.data.filter((d) => nodeTypeMatches(d, query)) : []), [state, query]);
  const selected = matches.find((d) => d.key === chosen) ?? matches[0];

  return (
    <section aria-label="Node type reference" className="flex flex-col gap-3">
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="node types" onRetry={reload} />
      {state.status === 'ready' && state.data.length === 0 && (
        <EmptyState icon={<IconStudio size={28} />} title="No node types" description="The platform has no node types registered." />
      )}
      {state.status === 'ready' && state.data.length > 0 && (
        <>
          <div className="flex flex-wrap items-end justify-between gap-3">
            <div>
              <label className="field-label" htmlFor="node-type-search">
                Search node types
              </label>
              <input id="node-type-search" type="search" className="field-input" value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Name, key or property" />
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
            <EmptyState icon={<IconStudio size={28} />} title="No node types match" description="Nothing matches that search. Clear it to see every node type." />
          ) : (
            <div className="grid grid-cols-1 gap-4 md:grid-cols-[14rem_1fr]">
              <nav aria-label="Node type list" className="flex flex-col gap-1">
                {matches.map((d) => (
                  <button
                    key={d.key}
                    type="button"
                    aria-current={selected?.key === d.key ? 'true' : undefined}
                    onClick={() => setChosen(d.key)}
                    className={`rounded-md border px-2 py-1.5 text-left text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus ${selected?.key === d.key ? 'border-accent bg-accent-tint text-ink' : 'border-line bg-surface text-ink hover:bg-surface-2'}`}
                  >
                    <span className="block font-medium">{d.displayName}</span>
                    <span className="block font-mono text-xs text-ink-soft">{d.key}</span>
                  </button>
                ))}
              </nav>
              {selected && <NodeTypeDetail descriptor={selected} />}
            </div>
          )}
        </>
      )}
    </section>
  );
}

/**
 * The detail of one node type.
 * @param props The descriptor.
 * @returns Header, properties, outputs, behaviour, limits and the example.
 * @remarks Steps: header with key, group, category and execution model; a properties table where a property Studio does not edit yet says so; outputs (or "No outputs"); retry and failure text; limits; the example as read-only JSON.
 */
function NodeTypeDetail({ descriptor: d }: { descriptor: NodeTypeDescriptor }) {
  return (
    <article aria-label={`${d.displayName} node type`} className="flex min-w-0 flex-col gap-4">
      <header>
        <h3 className="font-display text-lg font-semibold text-ink">{d.displayName}</h3>
        <p className="text-sm text-ink-soft">
          <span className="font-mono">{d.key}</span>
          {` · ${d.group} · ${d.category} · ${d.executionModel === 'Activity' ? 'runs as an activity' : 'run by the orchestrator'}`}
        </p>
        <p className="mt-1 text-sm text-ink">{d.description}</p>
      </header>

      <section aria-label="Properties" className="flex flex-col gap-1">
        <h4 className="text-sm font-semibold text-ink">Properties</h4>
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
        <h4 className="text-sm font-semibold text-ink">Outputs</h4>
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
        <h4 className="text-sm font-semibold text-ink">Retry and failure</h4>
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
        <h4 className="text-sm font-semibold text-ink">Limits</h4>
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
        <h4 className="text-sm font-semibold text-ink">Example</h4>
        <p className="text-sm text-ink-soft">{d.example.title}</p>
        <CodeBlock code={JSON.stringify(d.example.properties, null, 2)} language="json" label={`Example properties of ${d.displayName}`} testId={`node-example-${d.key}`} maxLines={30} />
      </section>
    </article>
  );
}
