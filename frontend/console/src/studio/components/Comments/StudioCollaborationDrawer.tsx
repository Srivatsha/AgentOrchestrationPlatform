// File: StudioCollaborationDrawer.tsx
// The bottom drawer hosting two tabs for one workflow: "Comments" (threaded, per node or whole
// workflow) and "Activity" (the who-changed-what feed). It sits under the canvas like the Versions
// drawer. Node comment indicators live HERE rather than as badges on the canvas (Canvas/* is owned by
// another change): the "Nodes with comments" strip lists each commented node with its open-thread count,
// and clicking one selects that node on the canvas.
//
// Comment text is always rendered as a React text node, never as HTML. Edit/Delete are offered only
// on the viewer's own comments, but that is a convenience - the server enforces author-only.

import { useCallback, useEffect, useMemo, useState } from 'react';
import { ApiError } from '../../../api/errors';
import type { ICollaborationClient, WorkflowAuditEvent, WorkflowComment } from '../../api/collaborationClient';
import type { WorkflowGraph } from '../../domain/types';

/** Which tab is showing. */
export type CollaborationTab = 'comments' | 'activity';

/** Props for {@link StudioCollaborationDrawer}. */
export interface StudioCollaborationDrawerProps {
  readonly tab: CollaborationTab;
  readonly onTabChange: (tab: CollaborationTab) => void;
  readonly onClose: () => void;
  readonly client: ICollaborationClient;
  readonly workflowId: string;
  readonly currentUserId: string | undefined;
  readonly graph: WorkflowGraph;
  readonly selectedNodeId: string | null;
  /** Selects a node on the canvas (used by the node-comment strip and thread headers). */
  readonly onSelectNode: (nodeId: string) => void;
  /** Reports the number of open (unresolved) threads so the toolbar can show a count. */
  readonly onOpenThreadCount?: (count: number) => void;
}

const WHOLE_WORKFLOW = '';

/** Turns a failure into text a person can read. */
function messageOf(err: unknown): string {
  return err instanceof ApiError ? err.message : 'Something went wrong. Try again.';
}

/** Formats a timestamp in the viewer's locale. */
function formatWhen(iso: string): string {
  const date = new Date(iso.endsWith('Z') ? iso : `${iso}Z`);
  return Number.isNaN(date.getTime()) ? iso : date.toLocaleString();
}

/** Comments and activity for the open workflow. */
export function StudioCollaborationDrawer(props: StudioCollaborationDrawerProps) {
  const { tab, onTabChange, onClose, workflowId } = props;
  const tabClass = (active: boolean) => `px-2.5 py-1 text-xs rounded-sm border ${active ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`;

  return (
    <section className="max-h-[50%] overflow-y-auto border-t border-line bg-surface-2 p-3" aria-label="Comments and activity" data-testid="collaboration-drawer">
      <div className="mb-3 flex items-center gap-2" role="tablist" aria-label="Comments and activity views">
        <button type="button" role="tab" aria-selected={tab === 'comments'} onClick={() => onTabChange('comments')} className={tabClass(tab === 'comments')}>
          Comments
        </button>
        <button type="button" role="tab" aria-selected={tab === 'activity'} onClick={() => onTabChange('activity')} className={tabClass(tab === 'activity')}>
          Activity
        </button>
        <div className="flex-1" />
        <button type="button" onClick={onClose} aria-label="Close comments panel" className="text-xs text-ink-soft underline">
          Close
        </button>
      </div>
      {!workflowId ? (
        <p className="text-sm text-ink-soft">Open a workflow to see its comments and activity.</p>
      ) : tab === 'comments' ? (
        <CommentsTab {...props} />
      ) : (
        <ActivityTab client={props.client} workflowId={workflowId} />
      )}
    </section>
  );
}

/** The comments tab: open threads, a new-comment box, and an option to show resolved threads. */
function CommentsTab({ client, workflowId, currentUserId, graph, selectedNodeId, onSelectNode, onOpenThreadCount }: StudioCollaborationDrawerProps) {
  const [comments, setComments] = useState<WorkflowComment[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState('');
  const [target, setTarget] = useState<string>(WHOLE_WORKFLOW);
  const [busy, setBusy] = useState(false);
  const [showResolved, setShowResolved] = useState(false);

  const reload = useCallback(async () => {
    try {
      setComments(await client.listComments(workflowId));
      setError(null);
    } catch (err) {
      setError(messageOf(err));
    }
  }, [client, workflowId]);

  useEffect(() => {
    setComments(null);
    void reload();
  }, [reload]);

  // Following the canvas selection makes "comment on this node" the natural default.
  useEffect(() => {
    setTarget(selectedNodeId ?? WHOLE_WORKFLOW);
  }, [selectedNodeId]);

  const roots = useMemo(() => (comments ?? []).filter((c) => c.parentCommentId === null), [comments]);
  const repliesByRoot = useMemo(() => {
    const map = new Map<string, WorkflowComment[]>();
    for (const c of comments ?? []) {
      if (c.parentCommentId) map.set(c.parentCommentId, [...(map.get(c.parentCommentId) ?? []), c]);
    }
    return map;
  }, [comments]);
  const openRoots = roots.filter((r) => r.resolvedAt === null);
  const nodeNames = useMemo(() => new Map(graph.nodes.map((n) => [n.nodeId, n.displayName || n.nodeId])), [graph.nodes]);

  useEffect(() => {
    onOpenThreadCount?.(openRoots.length);
  }, [openRoots.length, onOpenThreadCount]);

  // Open-thread counts per node, for the "Nodes with comments" strip.
  const nodeCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const r of openRoots) if (r.nodeId) counts.set(r.nodeId, (counts.get(r.nodeId) ?? 0) + 1);
    return counts;
  }, [openRoots]);

  /** Runs one comment action and reloads, keeping a failure on screen. Returns whether it worked, so a form only clears on success. */
  async function run(action: () => Promise<unknown>): Promise<boolean> {
    setBusy(true);
    try {
      await action();
      await reload();
      return true;
    } catch (err) {
      setError(messageOf(err));
      return false;
    } finally {
      setBusy(false);
    }
  }

  /** Posts the new comment, keeping the draft if the post fails. */
  async function submit(): Promise<void> {
    const body = draft.trim();
    if (!body) return;
    if (await run(() => client.addComment(workflowId, body, target === WHOLE_WORKFLOW ? null : target, null))) setDraft('');
  }

  const visibleRoots = roots.filter((r) => showResolved || r.resolvedAt === null);

  return (
    <div className="flex flex-col gap-3">
      {error && (
        <p role="alert" className="text-sm text-danger">
          {error}
        </p>
      )}

      {nodeCounts.size > 0 && (
        <div aria-label="Nodes with comments" className="flex flex-wrap items-center gap-1.5">
          <span className="text-[11px] uppercase tracking-wide text-ink-muted">Nodes with comments</span>
          {[...nodeCounts].map(([nodeId, count]) => (
            <button
              key={nodeId}
              type="button"
              onClick={() => onSelectNode(nodeId)}
              title="Select this node on the canvas"
              className="rounded-sm border border-line bg-surface px-2 py-0.5 text-xs text-ink hover:bg-surface-raised"
            >
              {nodeNames.get(nodeId) ?? `${nodeId} (removed)`} · {count}
            </button>
          ))}
        </div>
      )}

      <div className="flex flex-col gap-2 rounded-md border border-line bg-surface p-2">
        <label className="field-label" htmlFor="comment-target">
          Comment on
        </label>
        <select id="comment-target" className="field-input py-1 text-xs" value={target} onChange={(e) => setTarget(e.target.value)}>
          <option value={WHOLE_WORKFLOW}>Whole workflow</option>
          {graph.nodes.map((n) => (
            <option key={n.nodeId} value={n.nodeId}>
              {n.displayName || n.nodeId}
            </option>
          ))}
        </select>
        <textarea
          aria-label="New comment"
          className="field-input min-h-[3.5rem] text-sm"
          maxLength={4000}
          placeholder="Write a comment…"
          value={draft}
          onChange={(e) => setDraft(e.target.value)}
        />
        <div className="flex justify-end">
          <button type="button" className="btn-primary px-3 py-1 text-sm" disabled={busy || draft.trim().length === 0} onClick={() => void submit()}>
            Comment
          </button>
        </div>
      </div>

      <label className="flex items-center gap-1.5 text-xs text-ink-soft">
        <input type="checkbox" checked={showResolved} onChange={(e) => setShowResolved(e.target.checked)} />
        Show resolved threads ({roots.length - openRoots.length})
      </label>

      {comments === null && !error && <p className="text-sm text-ink-soft">Loading comments…</p>}
      {comments !== null && visibleRoots.length === 0 && <p className="text-sm text-ink-soft">No {showResolved ? '' : 'open '}comments yet.</p>}

      {visibleRoots.map((root) => (
        <Thread
          key={root.commentId}
          root={root}
          replies={repliesByRoot.get(root.commentId) ?? []}
          currentUserId={currentUserId}
          nodeLabel={root.nodeId ? (nodeNames.get(root.nodeId) ?? `${root.nodeId} (removed)`) : 'Whole workflow'}
          nodeExists={root.nodeId !== null && nodeNames.has(root.nodeId)}
          busy={busy}
          onSelectNode={onSelectNode}
          onReply={(body) => run(() => client.addComment(workflowId, body, null, root.commentId))}
          onEdit={(id, body) => run(() => client.editComment(id, body))}
          onDelete={(id) => run(() => client.deleteComment(id))}
          onResolve={(resolved) => run(() => client.setResolved(root.commentId, resolved))}
        />
      ))}
    </div>
  );
}

interface ThreadProps {
  readonly root: WorkflowComment;
  readonly replies: readonly WorkflowComment[];
  readonly currentUserId: string | undefined;
  readonly nodeLabel: string;
  readonly nodeExists: boolean;
  readonly busy: boolean;
  readonly onSelectNode: (nodeId: string) => void;
  onReply(body: string): Promise<boolean>;
  onEdit(id: string, body: string): Promise<boolean>;
  onDelete(id: string): Promise<boolean>;
  onResolve(resolved: boolean): Promise<boolean>;
}

/** One comment thread with its replies. A thread on a node that no longer exists stays readable, it just can't jump to that node. */
function Thread({ root, replies, currentUserId, nodeLabel, nodeExists, busy, onSelectNode, onReply, onEdit, onDelete, onResolve }: ThreadProps) {
  const [replyText, setReplyText] = useState('');
  const resolved = root.resolvedAt !== null;

  return (
    <article className={`rounded-md border border-line bg-surface p-2 ${resolved ? 'opacity-70' : ''}`} aria-label={`Thread on ${nodeLabel}`}>
      <header className="mb-1 flex items-center gap-2 text-xs text-ink-muted">
        {root.nodeId && nodeExists ? (
          <button type="button" className="underline hover:text-ink" onClick={() => onSelectNode(root.nodeId as string)}>
            {nodeLabel}
          </button>
        ) : (
          <span>{nodeLabel}</span>
        )}
        {resolved && <span className="rounded-sm bg-surface-2 px-1.5 py-0.5">Resolved</span>}
        <div className="flex-1" />
        <button type="button" className="underline" disabled={busy} onClick={() => void onResolve(!resolved)}>
          {resolved ? 'Reopen' : 'Resolve'}
        </button>
      </header>
      <CommentRow comment={root} currentUserId={currentUserId} busy={busy} onEdit={onEdit} onDelete={onDelete} />
      {replies.map((r) => (
        <div key={r.commentId} className="mt-1.5 ml-4 border-l border-line pl-2">
          <CommentRow comment={r} currentUserId={currentUserId} busy={busy} onEdit={onEdit} onDelete={onDelete} />
        </div>
      ))}
      <div className="mt-2 flex items-center gap-1.5">
        <input
          aria-label={`Reply to thread on ${nodeLabel}`}
          className="field-input flex-1 py-1 text-xs"
          maxLength={4000}
          placeholder="Reply…"
          value={replyText}
          onChange={(e) => setReplyText(e.target.value)}
        />
        <button
          type="button"
          className="btn-secondary px-2 py-1 text-xs"
          disabled={busy || replyText.trim().length === 0}
          onClick={async () => {
            if (await onReply(replyText.trim())) setReplyText('');
          }}
        >
          Reply
        </button>
      </div>
    </article>
  );
}

interface CommentRowProps {
  readonly comment: WorkflowComment;
  readonly currentUserId: string | undefined;
  readonly busy: boolean;
  onEdit(id: string, body: string): Promise<boolean>;
  onDelete(id: string): Promise<boolean>;
}

/** One comment, with edit and delete offered only to its author. The server enforces that too. */
function CommentRow({ comment, currentUserId, busy, onEdit, onDelete }: CommentRowProps) {
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState(comment.body);
  const mine = !!currentUserId && comment.authorId.toLowerCase() === currentUserId.toLowerCase();

  return (
    <div>
      <div className="flex items-baseline gap-2 text-xs">
        <span className="font-semibold text-ink">{mine ? 'You' : comment.authorName}</span>
        <span className="text-ink-muted">{formatWhen(comment.createdAt)}</span>
        {comment.editedAt && <span className="text-ink-muted">(edited)</span>}
        <div className="flex-1" />
        {mine && !editing && (
          <>
            <button type="button" className="underline text-ink-soft" disabled={busy} onClick={() => setEditing(true)}>
              Edit
            </button>
            <button type="button" className="underline text-danger" disabled={busy} onClick={() => void onDelete(comment.commentId)}>
              Delete
            </button>
          </>
        )}
      </div>
      {editing ? (
        <div className="mt-1 flex flex-col gap-1">
          <textarea aria-label="Edit comment" className="field-input text-sm" maxLength={4000} value={text} onChange={(e) => setText(e.target.value)} />
          <div className="flex justify-end gap-1.5">
            <button type="button" className="btn-secondary px-2 py-1 text-xs" onClick={() => { setEditing(false); setText(comment.body); }}>
              Cancel
            </button>
            <button
              type="button"
              className="btn-primary px-2 py-1 text-xs"
              disabled={busy || text.trim().length === 0}
              onClick={async () => {
                if (await onEdit(comment.commentId, text.trim())) setEditing(false);
              }}
            >
              Save
            </button>
          </div>
        </div>
      ) : (
        <p className="mt-0.5 whitespace-pre-wrap break-words text-sm text-ink">{comment.body}</p>
      )}
    </div>
  );
}

/** The read-only feed of who created, saved and promoted this workflow. */
function ActivityTab({ client, workflowId }: { client: ICollaborationClient; workflowId: string }) {
  const [events, setEvents] = useState<WorkflowAuditEvent[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setEvents(null);
    client
      .listAudit(workflowId)
      .then((list) => !cancelled && (setEvents(list), setError(null)))
      .catch((err: unknown) => !cancelled && setError(messageOf(err)));
    return () => {
      cancelled = true;
    };
  }, [client, workflowId]);

  return (
    <div className="flex flex-col gap-2">
      {error && (
        <p role="alert" className="text-sm text-danger">
          {error}
        </p>
      )}
      {events === null && !error && <p className="text-sm text-ink-soft">Loading activity…</p>}
      {events?.length === 0 && <p className="text-sm text-ink-soft">No recorded activity.</p>}
      <ul className="flex flex-col gap-1">
        {events?.map((e, i) => (
          <li key={`${e.kind}-${e.at}-${i}`} className="flex items-baseline gap-2 text-sm">
            <span className="w-40 flex-shrink-0 text-xs text-ink-muted">{formatWhen(e.at)}</span>
            <span className="font-semibold text-ink">{e.actorName}</span>
            <span className="text-ink-soft">{e.summary}</span>
          </li>
        ))}
      </ul>
      <p className="text-[11px] text-ink-muted">
        Shows workflow creation, saved versions and promotions/rollbacks. Renames, status changes, layout moves and deletions are not recorded.
      </p>
    </div>
  );
}
