/**
 * File: CreateConnectionDialog.tsx
 * Added 2026-11-18 (build-connector-framework). The dialog that creates a connection: pick a PUBLISHED definition, name
 * the connection and fill its first Draft revision (base URL, the parameters that definition asks for, a credential target
 * and scope by name, and the record cap). A new connection is not usable by tools until a second person activates its
 * revision, and the dialog says so. The parameter fields come from the definition's connection-parameters schema, read
 * from the latest published version's manifest.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { EMPTY_REVISION, toRevisionInput, validateRevision, type RevisionFormValues } from './connectionForm';
import { readConnectionParameters } from './manifestForm';
import { RevisionFields } from './RevisionFields';

/**
 * The create dialog.
 * @param props `onCreated` receives the new connection id; `onClose` closes without creating.
 * @returns A modal form.
 * @remarks
 * Steps:
 * 1. Load the definitions and offer those with a published version (a definition with none cannot be bound).
 * 2. When one is chosen, read its latest published manifest for the parameter fields.
 * 3. Create checks the form in the browser, then posts the definition id, name, description and the revision content. No tenant or author is sent.
 */
export function CreateConnectionDialog({ onCreated, onClose }: { onCreated(connectionId: string): void; onClose(): void }) {
  const { connectorDefinitionsClient, connectionsClient } = useClients();
  const base = useId();
  const defs = useHubLoad(() => connectorDefinitionsClient.listDefinitions(), [connectorDefinitionsClient]);
  const [definitionId, setDefinitionId] = useState('');
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [values, setValues] = useState<RevisionFormValues>(EMPTY_REVISION);
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);

  const usable = defs.state.status === 'ready' ? defs.state.data.filter((d) => !d.isArchived && d.latestPublishedVersionId) : [];
  const chosen = usable.find((d) => d.definitionId === definitionId);
  const manifest = useHubLoad(
    () => (chosen?.latestPublishedVersionId ? connectorDefinitionsClient.getVersion(chosen.latestPublishedVersionId) : Promise.resolve(null)),
    [connectorDefinitionsClient, chosen?.latestPublishedVersionId],
  );
  const fields = manifest.state.status === 'ready' && manifest.state.data ? readConnectionParameters(manifest.state.data.manifestJson) : [];
  const problems = [...(definitionId === '' ? ['Choose a definition.'] : []), ...(name.trim() === '' ? ['Enter a name.'] : []), ...validateRevision(values, fields)];

  /** Checks, then creates the connection. */
  async function create() {
    setShowProblems(true);
    if (problems.length > 0) return;
    setBusy(true);
    setFailure(null);
    try {
      const created = await connectionsClient.createConnection({ definitionId, name: name.trim(), description: description.trim(), ...toRevisionInput(values, fields) });
      onCreated(created.connectionId);
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'create this connection'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog title="New connection" onClose={onClose} widthClass="max-w-2xl">
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          void create();
        }}
      >
        <HubLoadNotice loading={defs.state.status === 'loading'} error={defs.state.status === 'error' ? defs.state.error : null} noun="connector definitions" onRetry={defs.reload} />
        {defs.state.status === 'ready' && usable.length === 0 && <Alert tone="info">No definition has a published version yet. Publish one first: a connection binds a published definition.</Alert>}
        <div>
          <label className="field-label" htmlFor={`${base}-def`}>
            Definition
          </label>
          <select id={`${base}-def`} className="field-input" value={definitionId} onChange={(e) => setDefinitionId(e.target.value)}>
            <option value="">Choose a definition</option>
            {usable.map((d) => (
              <option key={d.definitionId} value={d.definitionId}>{`${d.displayName} (${d.key})`}</option>
            ))}
          </select>
        </div>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div>
            <label className="field-label" htmlFor={`${base}-name`}>
              Name
            </label>
            <input id={`${base}-name`} className="field-input" maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
          </div>
          <div>
            <label className="field-label" htmlFor={`${base}-desc`}>
              Description
            </label>
            <input id={`${base}-desc`} className="field-input" maxLength={2000} value={description} onChange={(e) => setDescription(e.target.value)} />
          </div>
        </div>
        {definitionId !== '' && <HubLoadNotice loading={manifest.state.status === 'loading'} error={manifest.state.status === 'error' ? manifest.state.error : null} noun="the definition's parameters" onRetry={manifest.reload} />}
        <RevisionFields values={values} schemaFields={fields} onChange={setValues} />
        <p className="text-xs text-ink-muted">The first revision is a Draft. Tools can use it only after a different person with publish rights activates it.</p>
        {showProblems && problems.length > 0 && (
          <Alert tone="warning" title="Fix these first">
            <ul className="list-disc pl-5">
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          </Alert>
        )}
        {failure && <FailureAlert failure={failure} />}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Creating…' : 'Create connection'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
