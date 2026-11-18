/**
 * File: RouteDialog.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The dialog for creating a route or editing a route's
 * ordered fallback chain on the Models page. Saving sends the WHOLE chain (the server's PUT replaces it), so
 * switching the model behind an alias such as `standard` is: edit the first entry's model id, Save.
 * Numeric fields are held as text while typing and converted on save; blank means "not set".
 */
import { useState } from 'react';
import { Dialog } from '@/shared/ui/Dialog';
import { Button } from '@/shared/ui';
import { IconPlus, IconTrash } from '@/shared/ui/icons';
import type { LlmRoute, RouteChainEntryInput, RouteKind } from '@/shared/api/ILlmSettingsClient';

/** One editable chain row; numbers are strings while typing. */
interface DraftEntry {
  providerId: string;
  modelId: string;
  contextWindow: string;
  inputPrice: string;
  outputPrice: string;
  enabled: boolean;
}

/** The route key shape the server accepts. */
export const ROUTE_KEY_PATTERN = /^[A-Za-z0-9._-]{1,100}$/;
const MAX_CHAIN = 10;

/** Starts a row for `providerId`. */
function blankEntry(providerId: string): DraftEntry {
  return { providerId, modelId: '', contextWindow: '', inputPrice: '', outputPrice: '', enabled: true };
}

/**
 * Validates and converts the draft into the request chain.
 * @param draft The rows as typed.
 * @returns The chain, or an error message.
 * @remarks
 * Steps:
 * 1. Require 1 to 10 rows, each with a model id.
 * 2. Require at least one enabled row.
 * 3. Parse the optional numbers; a context window must be a positive whole number and prices 0 to 1000.
 */
export function buildChain(draft: readonly DraftEntry[]): { chain: RouteChainEntryInput[] } | { error: string } {
  if (draft.length < 1 || draft.length > MAX_CHAIN) return { error: `A chain has between 1 and ${MAX_CHAIN} entries.` };
  if (draft.some((d) => !d.modelId.trim())) return { error: 'Every entry needs a model id.' };
  if (!draft.some((d) => d.enabled)) return { error: 'At least one entry must be enabled.' };
  const chain: RouteChainEntryInput[] = [];
  for (const d of draft) {
    const ctx = d.contextWindow.trim() === '' ? null : Number(d.contextWindow);
    const inP = d.inputPrice.trim() === '' ? null : Number(d.inputPrice);
    const outP = d.outputPrice.trim() === '' ? null : Number(d.outputPrice);
    if (ctx !== null && (!Number.isInteger(ctx) || ctx <= 0)) return { error: 'A context window must be a positive whole number.' };
    for (const p of [inP, outP]) if (p !== null && (Number.isNaN(p) || p < 0 || p > 1000)) return { error: 'A price must be a number from 0 to 1000.' };
    chain.push({
      providerId: d.providerId,
      modelId: d.modelId.trim(),
      contextWindowTokens: ctx,
      inputPricePer1KUsd: inP,
      outputPricePer1KUsd: outP,
      enabled: d.enabled,
    });
  }
  return { chain };
}

/**
 * The create / edit route dialog.
 * @param props `route` set means edit that route; unset means create. `onSave` performs the request and rejects with a message to show.
 * @remarks
 * Steps:
 * 1. Seed the draft from the route's chain (edit) or one blank row (create).
 * 2. Add, remove and reorder rows locally; the array order is the fallback order.
 * 3. On Save validate (key shape for create, then `buildChain`), call `onSave`, and show its failure message in the dialog.
 */
export function RouteDialog({
  route,
  knownProviders,
  onSave,
  onClose,
}: {
  route: LlmRoute | null;
  knownProviders: readonly string[];
  onSave(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<void>;
  onClose(): void;
}) {
  const providers = knownProviders.length > 0 ? knownProviders : ['anthropic', 'openai'];
  const [kind, setKind] = useState<RouteKind>(route?.routeKind ?? 'Alias');
  const [key, setKey] = useState(route?.routeKey ?? '');
  const [draft, setDraft] = useState<DraftEntry[]>(
    route
      ? route.chain.map((c) => ({
          providerId: c.providerId,
          modelId: c.modelId,
          contextWindow: c.contextWindowTokens?.toString() ?? '',
          inputPrice: c.inputPricePer1KUsd?.toString() ?? '',
          outputPrice: c.outputPricePer1KUsd?.toString() ?? '',
          enabled: c.enabled,
        }))
      : [blankEntry(providers[0])],
  );
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  /** Changes one field of one row. */
  const patch = (i: number, change: Partial<DraftEntry>) => setDraft((d) => d.map((e, j) => (j === i ? { ...e, ...change } : e)));
  /** Moves a row by `delta` places (-1 earlier, +1 later). */
  const move = (i: number, delta: number) =>
    setDraft((d) => {
      const j = i + delta;
      if (j < 0 || j >= d.length) return d;
      const next = [...d];
      [next[i], next[j]] = [next[j], next[i]];
      return next;
    });

  /** Validates and saves. */
  async function handleSave() {
    setError(null);
    if (!route && !ROUTE_KEY_PATTERN.test(key)) {
      setError('A route name uses letters, digits, dots, dashes and underscores, up to 100 characters.');
      return;
    }
    const built = buildChain(draft);
    if ('error' in built) {
      setError(built.error);
      return;
    }
    setSaving(true);
    try {
      await onSave(kind, key, built.chain);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not save the route.');
      setSaving(false);
    }
  }

  return (
    <Dialog title={route ? `Edit route ${route.routeKey}` : 'New route'} onClose={onClose}>
      <div className="flex flex-col gap-3">
        {!route && (
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor="route-kind">
                Route type
              </label>
              <select id="route-kind" className="field-input" value={kind} onChange={(e) => setKind(e.target.value as RouteKind)}>
                <option value="Alias">Alias</option>
                <option value="ComplexityHint">Complexity hint</option>
              </select>
            </div>
            <div>
              <label className="field-label" htmlFor="route-key">
                Name
              </label>
              <input id="route-key" className="field-input" value={key} onChange={(e) => setKey(e.target.value)} autoFocus />
            </div>
          </div>
        )}
        <p className="text-sm text-ink-soft">The first enabled entry is tried first; the next is used only if it fails.</p>
        <ol className="flex flex-col gap-2">
          {draft.map((d, i) => (
            <li key={i} className="rounded-md border border-line bg-surface-2 p-2">
              <fieldset className="flex flex-col gap-2">
                <legend className="text-xs font-medium text-ink-soft">{`Entry ${i + 1}`}</legend>
                <div className="grid grid-cols-1 gap-2 sm:grid-cols-4">
                  <div>
                    <label className="field-label" htmlFor={`prov-${i}`}>
                      Provider
                    </label>
                    <select id={`prov-${i}`} className="field-input" value={d.providerId} onChange={(e) => patch(i, { providerId: e.target.value })}>
                      {providers.map((p) => (
                        <option key={p} value={p}>
                          {p}
                        </option>
                      ))}
                    </select>
                  </div>
                  <div className="sm:col-span-3">
                    <label className="field-label" htmlFor={`model-${i}`}>
                      Model id
                    </label>
                    <input id={`model-${i}`} className="field-input" value={d.modelId} onChange={(e) => patch(i, { modelId: e.target.value })} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`ctx-${i}`}>
                      Context window
                    </label>
                    <input id={`ctx-${i}`} className="field-input" inputMode="numeric" value={d.contextWindow} onChange={(e) => patch(i, { contextWindow: e.target.value })} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`in-${i}`}>
                      Price in / 1K
                    </label>
                    <input id={`in-${i}`} className="field-input" inputMode="decimal" value={d.inputPrice} onChange={(e) => patch(i, { inputPrice: e.target.value })} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`out-${i}`}>
                      Price out / 1K
                    </label>
                    <input id={`out-${i}`} className="field-input" inputMode="decimal" value={d.outputPrice} onChange={(e) => patch(i, { outputPrice: e.target.value })} />
                  </div>
                  <div className="flex items-end gap-1">
                    <label className="flex items-center gap-1.5 pb-2 text-sm text-ink">
                      <input type="checkbox" checked={d.enabled} onChange={(e) => patch(i, { enabled: e.target.checked })} />
                      Enabled
                    </label>
                  </div>
                </div>
                <div className="flex gap-1">
                  <Button size="sm" aria-label={`Move entry ${i + 1} up`} disabled={i === 0} onClick={() => move(i, -1)}>
                    Up
                  </Button>
                  <Button size="sm" aria-label={`Move entry ${i + 1} down`} disabled={i === draft.length - 1} onClick={() => move(i, 1)}>
                    Down
                  </Button>
                  <Button
                    size="sm"
                    variant="danger-text"
                    aria-label={`Remove entry ${i + 1}`}
                    disabled={draft.length === 1}
                    onClick={() => setDraft((rows) => rows.filter((_, j) => j !== i))}
                  >
                    <IconTrash size={14} />
                    Remove
                  </Button>
                </div>
              </fieldset>
            </li>
          ))}
        </ol>
        <div>
          <Button size="sm" disabled={draft.length >= MAX_CHAIN} onClick={() => setDraft((d) => [...d, blankEntry(providers[0])])}>
            <IconPlus size={14} />
            Add entry
          </Button>
        </div>
        {error && (
          <p className="text-sm text-danger" role="alert">
            {error}
          </p>
        )}
        <div className="flex justify-end gap-2 pt-1">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={saving} onClick={handleSave}>
            {saving ? 'Saving…' : route ? 'Save route' : 'Create route'}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
