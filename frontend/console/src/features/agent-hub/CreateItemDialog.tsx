/**
 * File: CreateItemDialog.tsx
 * Added 2026-11-13 (build-library-console). The dialog for creating an agent or a tool: a name, a description and
 * the owning project (or tenant-wide). Owner and tenant are never sent: the server takes them from the session.
 * Saving hands the values to `onCreate`; a failure (for example a duplicate tool name, 409) is shown in the dialog.
 */
import { useId, useState } from 'react';
import { useProjects } from '@/shared/hooks/useProjects';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { describeCatalogFailure } from './publishErrors';

/** What the dialog asks for. */
export interface NewItemValues {
  readonly name: string;
  readonly description: string;
  readonly projectId: string | null;
}

/**
 * The create dialog.
 * @param props Which kind is created, the default project, and the callbacks.
 * @returns A modal form.
 * @remarks
 * Steps:
 * 1. Load the tenant's projects for the project choice (Active ones only; "Tenant-wide" is the first choice).
 * 2. Require a name before Create is enabled.
 * 3. On Create call `onCreate`; show a failure in the dialog and keep it open, otherwise the caller closes it.
 */
export function CreateItemDialog({
  kind,
  defaultProjectId,
  onCreate,
  onClose,
}: {
  kind: 'agent' | 'tool';
  defaultProjectId: string | null;
  onCreate(values: NewItemValues): Promise<void>;
  onClose(): void;
}) {
  const id = useId();
  const { projects } = useProjects();
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [projectId, setProjectId] = useState<string>(defaultProjectId ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  /** Sends the values; keeps the dialog open with the reason when the server refuses. */
  async function submit() {
    setBusy(true);
    setError(null);
    try {
      await onCreate({ name: name.trim(), description: description.trim(), projectId: projectId || null });
    } catch (e) {
      setError(describeCatalogFailure(e, `create the ${kind}`).message);
      setBusy(false);
    }
  }

  return (
    <Dialog title={kind === 'agent' ? 'New agent' : 'New tool'} onClose={onClose}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (name.trim() !== '') void submit();
        }}
      >
        <div>
          <label className="field-label" htmlFor={`${id}-name`}>
            Name
          </label>
          <input id={`${id}-name`} className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
          {kind === 'tool' && <p className="mt-1 text-xs text-ink-muted">The name the model sees. It must be unique in your tenant.</p>}
        </div>
        <div>
          <label className="field-label" htmlFor={`${id}-desc`}>
            Description
          </label>
          <textarea id={`${id}-desc`} className="field-input" rows={3} value={description} onChange={(e) => setDescription(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor={`${id}-project`}>
            Project
          </label>
          <select id={`${id}-project`} className="field-input" value={projectId} onChange={(e) => setProjectId(e.target.value)}>
            <option value="">Tenant-wide (no project)</option>
            {projects
              .filter((p) => p.statusCode === 'Active')
              .map((p) => (
                <option key={p.projectId} value={p.projectId}>
                  {p.name}
                </option>
              ))}
          </select>
        </div>
        {error && <Alert tone="danger">{error}</Alert>}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose} disabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" disabled={busy || name.trim() === ''}>
            {busy ? 'Creating…' : kind === 'agent' ? 'Create agent' : 'Create tool'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
