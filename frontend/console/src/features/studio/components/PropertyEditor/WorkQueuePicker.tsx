// File: WorkQueuePicker.tsx
// The "Work queue" chooser of the two work queue steps (build-queue-dispatch). It lists ONLY the work queues of the workflow's own project, by name, and saves the
// queue's id (QueueId is pinned configuration, never bindable, so a value in a row can never send work to another queue). Tenant-wide queues without a project are not
// listed. When the saved id is not one of this project's queues (a workflow whose JSON was pasted from another project, say) it shows the warning "The saved work queue isn't
// in this project. Choose a work queue of this project before promoting." and keeps the saved value visible until it is changed. These are the work queues of a workflow's
// data, never the machine or runner queues. Promotion refuses a queue outside the project too; this is the authoring-time view of the same rule.

import { useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';
import { QUEUE_ID_KEY, WORK_QUEUE_HELP } from '../../domain/nodeTypes/queueStepNodeTypes';
import type { GraphNode } from '../../domain/types';

/** Props for the work queue picker. */
export interface WorkQueuePickerProps {
  readonly node: GraphNode;
  /** The workflow's own project; null or undefined when none is selected (nothing can be chosen then). */
  readonly projectId: string | null | undefined;
  readonly queueClient: IQueueClient;
  readonly onPropertyChange: (key: string, value: string) => void;
}

/** A load in flight, finished, or failed. */
type Load = { readonly status: 'loading' } | { readonly status: 'ready'; readonly queues: readonly WorkQueueSummary[] } | { readonly status: 'error'; readonly message: string };

const SELECT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/** The warning shown when the saved id is not one of the project's queues. */
export const NOT_IN_PROJECT_WARNING = "The saved work queue isn't in this project. Choose a work queue of this project before promoting.";

/**
 * Renders the work queue chooser.
 * @param props See {@link WorkQueuePickerProps}.
 * @remarks
 * Steps:
 * 1. With a project, load its queues (`GET /api/v1/queues?projectId=`) and keep only rows whose ProjectId equals it, so a queue of another project or a tenant-wide one never appears.
 * 2. Render a select of names whose value is the queue id. An empty choice shows "Choose a queue.".
 * 3. A saved id that is not in the loaded list is kept as its own option (shown as the id) and the warning box is shown; it clears once a listed queue is chosen.
 * 4. Show the helper text. While loading no warning is shown; a failed load says so and the saved value stays.
 */
export function WorkQueuePicker({ node, projectId, queueClient, onPropertyChange }: WorkQueuePickerProps) {
  const saved = (node.properties[QUEUE_ID_KEY] ?? '').trim();
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const inputId = `prop-${node.nodeId}-${QUEUE_ID_KEY}`;

  useEffect(() => {
    if (!projectId) return;
    let cancelled = false;
    setLoad({ status: 'loading' });
    queueClient
      .listQueues(projectId)
      .then((all) => {
        if (!cancelled) setLoad({ status: 'ready', queues: all.filter((q) => q.projectId === projectId) });
      })
      .catch((e: unknown) => {
        if (!cancelled) setLoad({ status: 'error', message: e instanceof ApiError && e.kind === 'forbidden' ? 'You do not have permission to list work queues.' : 'The work queues could not be loaded.' });
      });
    return () => {
      cancelled = true;
    };
  }, [queueClient, projectId]);

  const queues = load.status === 'ready' ? load.queues : [];
  const savedListed = saved !== '' && queues.some((q) => q.queueId.toLowerCase() === saved.toLowerCase());
  const showWarning = saved !== '' && load.status === 'ready' && !savedListed;

  return (
    <div className="flex flex-col gap-1" data-testid="work-queue-picker">
      <label htmlFor={inputId} className="text-xs text-ink-soft">
        Work queue (required)
      </label>
      {!projectId ? (
        <p className="text-xs text-ink-muted">Select a project to choose one of its work queues.</p>
      ) : (
        <select id={inputId} className={SELECT_CLASS} value={saved} disabled={load.status === 'loading' && saved === ''} onChange={(e) => onPropertyChange(QUEUE_ID_KEY, e.target.value)}>
          <option value="">{load.status === 'loading' ? 'Loading work queues…' : '— choose a work queue —'}</option>
          {saved !== '' && !savedListed && <option value={saved}>{`Saved work queue (${saved})`}</option>}
          {queues.map((q) => (
            <option key={q.queueId} value={q.queueId}>
              {q.name}
            </option>
          ))}
        </select>
      )}
      {saved === '' && load.status !== 'loading' && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="work-queue-required">
          Choose a queue.
        </p>
      )}
      {showWarning && (
        <p className="text-xs px-2 py-1 rounded-sm bg-warning-tint text-warning" role="alert" data-testid="work-queue-not-in-project">
          {NOT_IN_PROJECT_WARNING}
        </p>
      )}
      {load.status === 'error' && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert">
          {load.message}
        </p>
      )}
      {projectId && load.status === 'ready' && queues.length === 0 && <p className="text-xs text-ink-muted">This project has no work queues yet. Create one in Runs, Work queues.</p>}
      <p className="text-xs text-ink-muted">{WORK_QUEUE_HELP}</p>
    </div>
  );
}
