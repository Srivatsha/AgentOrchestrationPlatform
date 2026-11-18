/**
 * File: HubParts.tsx
 * Added 2026-11-13 (build-library-console). The small shared pieces of the Agent Hub tabs: the status pill
 * (Draft, Published, Archived: the state is also a word, never colour alone), the loading/error/forbidden notice
 * every tab shows the same way, and the owning-project cell. Colours come from the shared tone classes.
 */
import type { ReactNode } from 'react';
import { ApiError } from '@/shared/api/errors';
import { TONE_CLASSES, type BadgeTone } from '@/shared/ui/StatusBadgeRegistry';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';

/** The lifecycle label of an agent or a tool as the list shows it. */
export type HubStatus = 'Draft' | 'Published' | 'Archived';

const STATUS_TONE: Record<HubStatus, BadgeTone> = { Draft: 'warning', Published: 'success', Archived: 'neutral' };

/**
 * Derives the list status of an agent or a tool.
 * @param item The summary's archive flag and whether any version is published.
 * @returns Archived when archived, Published when a version is published, else Draft.
 */
export function hubStatusOf(item: { isArchived: boolean; latestPublishedVersionId: string | null }): HubStatus {
  if (item.isArchived) return 'Archived';
  return item.latestPublishedVersionId ? 'Published' : 'Draft';
}

/**
 * A status pill.
 * @param props The status to show.
 * @returns A small labelled pill whose tone matches the status.
 */
export function StatusPill({ status }: { status: HubStatus }) {
  return <span className={`inline-flex items-center rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[STATUS_TONE[status]]}`}>{status}</span>;
}

/**
 * Formats the "latest version" cell.
 * @param item The version numbers of the summary.
 * @returns For example `v3` (published), `v4 draft` (a draft exists beyond the published one) or `Draft v1`.
 */
export function latestVersionLabel(item: { latestPublishedVersionNumber: number | null; latestVersionNumber: number | null; draftVersionId: string | null }): string {
  if (item.latestPublishedVersionNumber !== null) {
    return item.draftVersionId && item.latestVersionNumber !== null && item.latestVersionNumber > item.latestPublishedVersionNumber
      ? `v${item.latestPublishedVersionNumber} (v${item.latestVersionNumber} draft)`
      : `v${item.latestPublishedVersionNumber}`;
  }
  return item.latestVersionNumber !== null ? `Draft v${item.latestVersionNumber}` : '—';
}

/**
 * Shows the notice for a read that is loading or failed, and nothing when it is fine.
 * @param props The load flags, the noun for messages, and an optional retry.
 * @returns A status line while loading; a read-only note for a 403; an alert with Retry for any other failure; null otherwise.
 * @remarks Steps: loading wins; then a forbidden error (no Retry, it would only repeat); then any other error with Retry.
 */
export function HubLoadNotice({ loading, error, noun, onRetry }: { loading: boolean; error: ApiError | null; noun: string; onRetry?: () => void }): ReactNode {
  if (loading) {
    return (
      <p role="status" className="text-sm text-ink-soft">
        {`Loading ${noun}…`}
      </p>
    );
  }
  if (!error) return null;
  if (error.kind === 'forbidden') {
    return <ReadOnlyNote>{`You do not have permission to view ${noun}. Ask an Admin to give you access.`}</ReadOnlyNote>;
  }
  return (
    <Alert tone="danger" title={`Could not load ${noun}`}>
      <span>{error.message}</span>
      {onRetry && (
        <Button size="sm" className="ml-2" onClick={onRetry}>
          Retry
        </Button>
      )}
    </Alert>
  );
}

/**
 * The owning-project cell.
 * @param props The project's name and id. The server withholds the name of a project the caller cannot reach, so a project id
 *   with no name is "A project you are not in", and no project id at all is tenant-wide.
 * @returns The name, a muted "A project you are not in", or a muted "Tenant-wide".
 */
export function ProjectCell({ name, projectId }: { name: string | null; projectId?: string | null }) {
  if (name) return <span>{name}</span>;
  return <span className="text-ink-muted">{projectId ? 'A project you are not in' : 'Tenant-wide'}</span>;
}
