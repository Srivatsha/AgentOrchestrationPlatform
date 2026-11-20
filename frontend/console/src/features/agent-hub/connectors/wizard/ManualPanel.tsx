/**
 * File: ManualPanel.tsx
 * Added 2026-11-19 (build-connection-wizard). Discover option "Add manually": the user describes one read operation
 * (key, name, GET or HEAD, path under the base URL) and adds it. Only reads exist, so there is no control for any
 * other method. The checks are the server's key and path rules, run here first so the user is told before saving.
 */
import { useState } from 'react';
import { Button } from '@/shared/ui';
import { validateOperations, type ChosenOperation } from './wizardModel';

/**
 * The manual panel.
 * @param props The callback that receives a finished operation.
 * @returns Four fields and an Add button.
 * @remarks Steps: collect key, name, method and path; check them with the shared operation rules; on success pass the operation up and clear the fields.
 */
export function ManualPanel({ onAdd }: { onAdd(op: ChosenOperation): void }) {
  const [key, setKey] = useState('');
  const [name, setName] = useState('');
  const [method, setMethod] = useState('GET');
  const [path, setPath] = useState('/');
  const [problems, setProblems] = useState<string[]>([]);

  /** Adds the operation when it passes the rules. */
  function add() {
    const op: ChosenOperation = { key: key.trim(), displayName: name.trim(), category: 'General', description: name.trim(), method, path: path.trim(), recordsPath: '', source: 'manual' };
    const found = validateOperations([op]);
    setProblems(found);
    if (found.length > 0) return;
    onAdd(op);
    setKey('');
    setName('');
    setPath('/');
  }

  return (
    <div className="flex flex-col gap-3" data-testid="manual-panel">
      <p className="text-sm text-ink-soft">Describe one thing this API can read. You can add as many as you need.</p>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <div>
          <label className="field-label" htmlFor="manual-key">
            Key
          </label>
          <input id="manual-key" className="field-input font-mono" value={key} placeholder="list_orders" onChange={(e) => setKey(e.target.value)} />
          <p className="mt-1 text-xs text-ink-muted">Lowercase letters, digits and underscores.</p>
        </div>
        <div>
          <label className="field-label" htmlFor="manual-name">
            Name
          </label>
          <input id="manual-name" className="field-input" value={name} placeholder="List orders" onChange={(e) => setName(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor="manual-method">
            Method
          </label>
          <select id="manual-method" className="field-input" value={method} onChange={(e) => setMethod(e.target.value)}>
            <option value="GET">GET</option>
            <option value="HEAD">HEAD</option>
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor="manual-path">
            Path
          </label>
          <input id="manual-path" className="field-input font-mono" value={path} placeholder="/orders/{id}" onChange={(e) => setPath(e.target.value)} />
        </div>
      </div>
      {problems.length > 0 && (
        <ul role="alert" className="list-disc pl-5 text-xs text-danger">
          {problems.map((p) => (
            <li key={p}>{p}</li>
          ))}
        </ul>
      )}
      <div>
        <Button variant="primary" onClick={add}>
          Add operation
        </Button>
      </div>
    </div>
  );
}
