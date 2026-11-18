/**
 * File: CreateDefinitionDialog.tsx
 * Added 2026-11-18 (build-connector-framework). The dialog that creates a connector definition: a key, a display name, a
 * description and an icon from the fixed list. The engine and provider are the only ones registered today (HttpApi,
 * generic) and are shown as text, not typed. The server makes a starter manifest with one example read operation, which
 * the draft editor then opens. A failure (for example a key already used) is shown in the dialog.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { FailureAlert, ICON_KEYS, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { KEY_PATTERN } from './ImportDialog';

/**
 * The create dialog.
 * @param props `onCreated` receives the new definition id; `onClose` closes without creating.
 * @returns A modal form.
 * @remarks Steps: require a valid key and a name; Create posts the identity fields only (no tenant, no author); a failure stays in the dialog.
 */
export function CreateDefinitionDialog({ onCreated, onClose }: { onCreated(definitionId: string): void; onClose(): void }) {
  const { connectorDefinitionsClient } = useClients();
  const base = useId();
  const [key, setKey] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [description, setDescription] = useState('');
  const [iconKey, setIconKey] = useState('generic');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const keyOk = KEY_PATTERN.test(key);
  const canCreate = keyOk && displayName.trim() !== '' && !busy;

  /** Sends the create request. */
  async function create() {
    setBusy(true);
    setFailure(null);
    try {
      const created = await connectorDefinitionsClient.createDefinition({ key, engine: 'HttpApi', provider: 'generic', displayName: displayName.trim(), description: description.trim(), iconKey });
      onCreated(created.definitionId);
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'create this definition'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog title="New connector definition" onClose={onClose} widthClass="max-w-lg">
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (canCreate) void create();
        }}
      >
        <div>
          <label className="field-label" htmlFor={`${base}-key`}>
            Key
          </label>
          <input id={`${base}-key`} className="field-input font-mono" value={key} onChange={(e) => setKey(e.target.value)} />
          {key !== '' && !keyOk ? <p className="mt-1 text-xs text-danger">Start with a lowercase letter; use lowercase letters, digits, . _ - (2 to 64 characters).</p> : <p className="mt-1 text-xs text-ink-muted">Unique in your tenant. It cannot be changed later.</p>}
        </div>
        <div>
          <label className="field-label" htmlFor={`${base}-name`}>
            Display name
          </label>
          <input id={`${base}-name`} className="field-input" maxLength={200} value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor={`${base}-desc`}>
            Description
          </label>
          <textarea id={`${base}-desc`} className="field-input" rows={3} maxLength={2000} value={description} onChange={(e) => setDescription(e.target.value)} />
          <p className="mt-1 text-xs text-ink-muted">Plain text. Markdown and HTML are shown as typed.</p>
        </div>
        <div>
          <label className="field-label" htmlFor={`${base}-icon`}>
            Icon
          </label>
          <select id={`${base}-icon`} className="field-input" value={iconKey} onChange={(e) => setIconKey(e.target.value)}>
            {ICON_KEYS.map((k) => (
              <option key={k} value={k}>
                {k}
              </option>
            ))}
          </select>
        </div>
        <p className="text-xs text-ink-muted">Engine HttpApi, provider generic: the only ones registered today.</p>
        {failure && <FailureAlert failure={failure} />}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={!canCreate}>
            {busy ? 'Creating…' : 'Create'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
