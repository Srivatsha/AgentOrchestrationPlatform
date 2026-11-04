/**
 * File: collaborationUi.test.tsx
 * Component tests for the comments/activity drawer, template gallery, config drawer import/export and
 * member-name labels, using fake clients (the HTTP layer is covered by the Gateway's real-DB tests).
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ICollaborationClient, WorkflowComment } from '../../api/collaborationClient';
import type { WorkflowGraph } from '../../domain/types';
import { labelForUser, resetKnownMemberNames, setKnownMemberNames } from '../ChatPanel/chatParticipants';
import { WorkflowConfigDrawer } from '../ConfigDrawer/WorkflowConfigDrawer';
import { TemplateGalleryDialog } from '../Templates/TemplateGalleryDialog';
import { StudioCollaborationDrawer } from './StudioCollaborationDrawer';

const graph: WorkflowGraph = {
  startNodeId: 'a',
  nodes: [
    { nodeId: 'a', nodeType: 'harness.turn', displayName: 'Agent A', properties: {} },
    { nodeId: 'b', nodeType: 'terminal', displayName: 'End', properties: {} },
  ],
  edges: [{ edgeId: 'e', fromNodeId: 'a', toNodeId: 'b', conditionType: 'Always' }],
};

const comment = (over: Partial<WorkflowComment>): WorkflowComment => ({
  commentId: 'c1', workflowId: 'w', parentCommentId: null, nodeId: 'a', body: 'Check this <b>bold</b>', authorId: 'me', authorName: 'Me Myself',
  createdAt: '2026-11-01T10:00:00', editedAt: null, resolvedAt: null, resolvedBy: null, ...over,
});

function fakeClient(initial: WorkflowComment[]): ICollaborationClient & { added: unknown[][] } {
  const list = [...initial];
  const added: unknown[][] = [];
  return {
    added,
    listComments: vi.fn(async () => [...list]),
    addComment: vi.fn(async (_w, body, nodeId, parent) => {
      added.push([body, nodeId, parent]);
      const c = comment({ commentId: `n${list.length}`, body, nodeId, parentCommentId: parent });
      list.push(c);
      return c;
    }),
    editComment: vi.fn(async () => list[0]),
    deleteComment: vi.fn(async () => undefined),
    setResolved: vi.fn(async () => list[0]),
    listAudit: vi.fn(async () => [{ kind: 'VersionSaved', at: '2026-11-01T10:00:00', actorId: 'x', actorName: 'Pat', summary: 'Saved version 2', versionNumber: 2, environment: null }]),
    listMembers: vi.fn(async () => []),
  };
}

afterEach(() => resetKnownMemberNames());

function drawer(client: ICollaborationClient, over: Partial<Parameters<typeof StudioCollaborationDrawer>[0]> = {}) {
  const onSelectNode = vi.fn();
  render(
    <StudioCollaborationDrawer
      tab="comments" onTabChange={vi.fn()} onClose={vi.fn()} client={client} workflowId="w" currentUserId="me"
      graph={graph} selectedNodeId={null} onSelectNode={onSelectNode} {...over}
    />,
  );
  return { onSelectNode };
}

describe('StudioCollaborationDrawer', () => {
  it('lists threads as text (not HTML), shows author, and a node strip that selects the node', async () => {
    const client = fakeClient([comment({})]);
    const { onSelectNode } = drawer(client);
    expect(await screen.findByText('Check this <b>bold</b>')).toBeTruthy();
    expect(screen.getByText('You')).toBeTruthy();
    const strip = screen.getByLabelText('Nodes with comments');
    fireEvent.click(within(strip).getByRole('button', { name: /Agent A/ }));
    expect(onSelectNode).toHaveBeenCalledWith('a');
  });

  it('offers Edit/Delete only on the viewer\'s own comments', async () => {
    const client = fakeClient([comment({ commentId: 'c1' }), comment({ commentId: 'c2', parentCommentId: 'c1', authorId: 'other', authorName: 'Olive', body: 'reply' })]);
    drawer(client);
    await screen.findByText('reply');
    expect(screen.getAllByRole('button', { name: 'Edit' })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: 'Delete' })).toHaveLength(1);
    expect(screen.getByText('Olive')).toBeTruthy();
  });

  it('posts a new comment on the selected node', async () => {
    const client = fakeClient([]);
    drawer(client, { selectedNodeId: 'b' });
    fireEvent.change(await screen.findByLabelText('New comment'), { target: { value: '  hello  ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Comment' }));
    await waitFor(() => expect(client.added).toEqual([['hello', 'b', null]]));
  });

  it('hides resolved threads until asked and resolves via the API', async () => {
    const client = fakeClient([comment({ resolvedAt: '2026-11-01T11:00:00' })]);
    drawer(client);
    await screen.findByText(/No open comments/);
    fireEvent.click(screen.getByLabelText(/Show resolved threads/));
    expect(await screen.findByText('Resolved')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Reopen' }));
    await waitFor(() => expect(client.setResolved).toHaveBeenCalledWith('c1', false));
  });

  it('shows the activity feed and what is not recorded', async () => {
    drawer(fakeClient([]), { tab: 'activity' });
    expect(await screen.findByText('Saved version 2')).toBeTruthy();
    expect(screen.getByText(/are not recorded/)).toBeTruthy();
  });
});

describe('TemplateGalleryDialog', () => {
  it('applies immediately on an empty canvas', () => {
    const onApply = vi.fn();
    render(<TemplateGalleryDialog canvasHasContent={false} onApply={onApply} onClose={vi.fn()} />);
    fireEvent.click(screen.getByTestId('template-simple-agent'));
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('asks for confirmation on a non-empty canvas and does not apply on Cancel', () => {
    const onApply = vi.fn();
    render(<TemplateGalleryDialog canvasHasContent onApply={onApply} onClose={vi.fn()} />);
    fireEvent.click(screen.getByTestId('template-approval-gate'));
    expect(onApply).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onApply).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('template-approval-gate'));
    fireEvent.click(screen.getByRole('button', { name: 'Replace' }));
    expect(onApply).toHaveBeenCalledTimes(1);
  });
});

describe('WorkflowConfigDrawer import', () => {
  const known = new Set(['terminal', 'harness.turn']);
  const open = (onImportGraph = vi.fn(), canvasHasContent = false) => {
    render(<WorkflowConfigDrawer graph={graph} onClose={vi.fn()} knownNodeTypeIds={known} onImportGraph={onImportGraph} canvasHasContent={canvasHasContent} />);
    fireEvent.click(screen.getByRole('button', { name: 'Import' }));
    return onImportGraph;
  };
  const paste = (text: string) => fireEvent.change(screen.getByLabelText('Workflow JSON to import'), { target: { value: text } });

  it('shows clear errors for malformed JSON and unknown node types, and imports nothing', () => {
    const onImport = open();
    paste('{oops');
    fireEvent.click(screen.getAllByRole('button', { name: 'Import' }).at(-1)!);
    expect(screen.getByRole('alert').textContent).toMatch(/not valid JSON/);
    paste(JSON.stringify({ startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'rm.rf', properties: {} }], edges: [] }));
    fireEvent.click(screen.getAllByRole('button', { name: 'Import' }).at(-1)!);
    expect(screen.getByRole('alert').textContent).toMatch(/unknown type "rm.rf"/);
    expect(onImport).not.toHaveBeenCalled();
  });

  it('imports a valid document (with a confirm step when the canvas has content)', () => {
    const onImport = open(vi.fn(), true);
    paste(JSON.stringify({ startNodeId: 'x', nodes: [{ nodeId: 'x', nodeType: 'terminal', properties: {} }], edges: [] }));
    fireEvent.click(screen.getAllByRole('button', { name: 'Import' }).at(-1)!);
    expect(onImport).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Replace canvas' }));
    expect(onImport).toHaveBeenCalledTimes(1);
    expect(onImport.mock.calls[0][0].startNodeId).toBe('x');
  });
});

describe('member name labels', () => {
  it('falls back to a short id until the directory loads, then shows the real name; the caller is You', () => {
    const id = 'AB12CD34-0000-0000-0000-000000000000';
    expect(labelForUser(id, null)).toBe('Member AB12CD34');
    setKnownMemberNames([{ userId: id, displayName: 'Alice Alpha' }]);
    expect(labelForUser(id, null)).toBe('Alice Alpha');
    expect(labelForUser(id.toLowerCase(), null)).toBe('Alice Alpha');
    expect(labelForUser(id, id.toLowerCase())).toBe('You');
  });
});
