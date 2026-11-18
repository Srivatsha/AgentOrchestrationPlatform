/**
 * File: ToolArchiveControls.tsx
 * Added 2026-11-13 (build-library-console). The Archive and Unarchive buttons for one tool, used in the Tools
 * table and the tool editor. Rendered only for holders of `tools.archive` (Admin only); everyone
 * else sees no button (the server refuses them anyway). Archiving is confirmed in a danger dialog; unarchive
 * restores the tool at once because nothing is lost by it.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconArchive } from '@/shared/ui/icons';
import { describeCatalogFailure } from './publishErrors';
import { useAgentHubAccess } from './useAgentHubAccess';

/**
 * The archive controls of one tool.
 * @param props The tool and a callback for after a change.
 * @returns A button (Archive or Unarchive), its confirmation and any failure; null without `tools.archive`.
 * @remarks
 * Steps:
 * 1. Hide everything unless the caller holds `tools.archive`.
 * 2. Archive opens a danger confirmation naming the effect; confirming calls `archiveTool`.
 * 3. Unarchive calls `unarchiveTool` directly.
 * 4. Success calls `onChanged` so the list or editor reloads; failure shows the reason beside the button.
 */
export function ToolArchiveControls({ tool, onChanged }: { tool: { toolId: string; name: string; isArchived: boolean }; onChanged(): void }) {
  const { toolCatalogClient } = useClients();
  const { canArchiveTool } = useAgentHubAccess();
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!canArchiveTool) return null;

  /** Runs the archive or unarchive call and reports the outcome. */
  async function run(archive: boolean) {
    setBusy(true);
    setError(null);
    try {
      if (archive) await toolCatalogClient.archiveTool(tool.toolId);
      else await toolCatalogClient.unarchiveTool(tool.toolId);
      setConfirming(false);
      onChanged();
    } catch (e) {
      setConfirming(false);
      setError(describeCatalogFailure(e, archive ? 'archive this tool' : 'unarchive this tool').message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <span className="inline-flex flex-col items-start gap-1">
      {tool.isArchived ? (
        <Button size="sm" aria-label={`Unarchive ${tool.name}`} disabled={busy} onClick={() => void run(false)}>
          <IconArchive size={14} />
          Unarchive
        </Button>
      ) : (
        <Button size="sm" variant="danger-text" aria-label={`Archive ${tool.name}`} disabled={busy} onClick={() => setConfirming(true)}>
          <IconArchive size={14} />
          Archive
        </Button>
      )}
      {error && <Alert tone="danger">{error}</Alert>}
      {confirming && (
        <ConfirmDialog title="Archive tool" confirmLabel="Archive" tone="danger" busy={busy} onConfirm={() => void run(true)} onCancel={() => setConfirming(false)}>
          Archive <strong className="text-ink">{tool.name}</strong>? It disappears from lists and cannot be added to an agent. An agent version that already pins it is refused at publish, at promotion and at run time until the tool is unarchived. Nothing is deleted.
        </ConfirmDialog>
      )}
    </span>
  );
}
