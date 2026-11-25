/**
 * File: ToolEditor.page.test.tsx
 * Added 2026-11-20 (build-console-polish part 2a). The tool page's layout, matching the agent page: breadcrumb Agent Hub / Tools / name, one h1,
 * a white header holding the chip, subtitle and actions, underline tabs attached to that header, the Details card facts, and the header
 * actions in the states the owner named (no draft, unsaved, saved draft, waiting for a second person, published, view-only, archived).
 * Also: no floating or reserved-space action bar, no status-line banner, each disabled action says why through a hidden description,
 * and the archive confirmation and gating are unchanged.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TOOL_ID, TOOL_SUMMARY, TOOL_V2, fakeConnectorClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { ToolEditor } from './ToolEditor';

const VIEW = PERMISSIONS.agentsView;
const PUBLISHER = [VIEW, PERMISSIONS.toolsManage, PERMISSIONS.toolsPublish];

/** A client whose tool has a published v1 and, when asked, a saved draft v2. */
function client(withDraft: boolean, over: Parameters<typeof fakeToolClient>[0] = {}) {
  const draft = toolVersion({ toolVersionId: TOOL_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000B2' });
  const tool = { ...TOOL_SUMMARY, draftVersionId: withDraft ? TOOL_V2 : null, latestVersionNumber: withDraft ? 2 : 1 };
  return fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool, versions: withDraft ? [toolVersion(), draft] : [toolVersion()] }), ...over });
}

/** Mounts the editor for the given permission codes. */
function mount(toolClient: ReturnType<typeof client>, codes: readonly string[] = PUBLISHER) {
  renderHub(<ToolEditor toolId={TOOL_ID} onBack={vi.fn()} />, { codes, clients: { toolCatalogClient: toolClient, connectorCatalogClient: fakeConnectorClient() } });
}

/** The status chip's text beside the title. */
const chipText = () => screen.getByTestId('status-chip').textContent ?? '';

describe('ToolEditor page layout', () => {
  it('is its own page: breadcrumb Agent Hub / Tools / name, one h1, no back button, underline tabs inside the header', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'lookup_order' });
    const crumbs = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(within(crumbs).getByRole('link', { name: 'Agent Hub' })).toBeInTheDocument();
    expect(within(crumbs).getByRole('link', { name: 'Tools' })).toBeInTheDocument();
    expect(within(crumbs).getByText('lookup_order')).toHaveAttribute('aria-current', 'page');
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.queryByRole('button', { name: 'Back to tools' })).toBeNull();
    const tablist = screen.getByRole('tablist', { name: 'Tool sections' });
    expect(tablist).toHaveAttribute('data-variant', 'underline');
    expect(tablist.closest('header')).toBe(screen.getByRole('heading', { level: 1 }).closest('header'));
    expect(within(tablist).getAllByRole('tab').map((t) => t.textContent)).toEqual(['Basics', 'Input', 'Settings', 'Advanced']);
  });

  it('has no floating action bar and no status-line banner; the actions are in the header', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(document.querySelector('[data-reserves-space]')).toBeNull();
    expect(screen.queryByRole('group', { name: 'Tool actions' })?.closest('header')).not.toBeNull();
    expect(screen.getByRole('group', { name: 'Tool actions' }).className).not.toMatch(/\b(sticky|fixed|absolute)\b/);
    expect(screen.queryByText(/your changes become v2 when you save/)).toBeNull();
    expect(screen.getByTestId('tool-info-line')).toBeInTheDocument();
  });

  it('the Details card lists the tool id (never changes), project, published version and no owner', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'lookup_order' });
    const card = screen.getByRole('complementary', { name: 'Details' });
    expect(within(card).getByText('Tool ID')).toBeInTheDocument();
    expect(within(card).getByText(TOOL_ID)).toBeInTheDocument();
    expect(within(card).getByText('never changes')).toBeInTheDocument();
    expect(within(card).getByText('Support')).toBeInTheDocument();
    expect(within(card).getByText('Published version')).toBeInTheDocument();
    expect(within(card).queryByText('Owner')).toBeNull();
    expect(within(card).getByRole('button', { name: /Version history \(1\)/ })).toBeInTheDocument();
    await waitFor(() => expect(within(card).getByText('Used by')).toBeInTheDocument());
  });

  it('the Input and Settings tabs switch the section shown', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.getByRole('tabpanel', { name: 'Basics section' })).toBeVisible();
    fireEvent.click(screen.getByRole('tab', { name: 'Settings' }));
    expect(screen.getByRole('tabpanel', { name: 'Settings section' })).toBeVisible();
    expect(screen.queryByRole('tabpanel', { name: 'Basics section' })).toBeNull();
  });
});

describe('ToolEditor header actions by state', () => {
  it('no draft, published v1: Save and Publish are disabled with hidden reasons', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(chipText()).toBe('Published · v1');
    const actions = screen.getByRole('group', { name: 'Tool actions' });
    const save = within(actions).getByRole('button', { name: 'Save draft' });
    const publish = within(actions).getByRole('button', { name: 'Publish' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('No changes to save');
    expect(save).toHaveAttribute('title', 'No changes to save');
    expect(document.getElementById(save.getAttribute('aria-describedby') ?? '')).toHaveClass('sr-only');
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription('Nothing to publish yet');
  });

  it('unsaved edits: chip says so, Save is enabled, Publish says to save first', async () => {
    mount(client(true));
    fireEvent.change(await screen.findByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object","properties":{"x":{}}}' } });
    expect(chipText()).toBe('Draft v2 · unsaved changes');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
    const publish = screen.getByRole('button', { name: 'Publish version 2' });
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription(/Save your changes first/);
  });

  it('saved draft: Publish is enabled, Save disabled', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(chipText()).toBe('Draft v2 · not published');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('waiting for a second person: a maker-checker refusal turns the chip into waiting for approval', async () => {
    const message = 'The author of this tool version cannot publish it: it writes or needs a credential scope, so a different person must publish it.';
    mount(client(true, { publishToolVersion: vi.fn().mockRejectedValue(new ApiError(message, 409, 'already-resolved')) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    await waitFor(() => expect(chipText()).toBe('Draft v2 · waiting for approval'));
  });

  it('busy: Save shows Saving... and is disabled while the request runs', async () => {
    let finish: () => void = () => undefined;
    const save = vi.fn().mockImplementation(() => new Promise<{ toolVersionId: string }>((resolve) => (finish = () => resolve({ toolVersionId: TOOL_V2 }))));
    mount(client(false, { saveToolDraft: save }));
    fireEvent.change(await screen.findByLabelText('Input schema (JSON)'), { target: { value: '{"type":"object","properties":{"x":{}}}' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    const busy = await screen.findByRole('button', { name: 'Saving...' });
    expect(busy).toBeDisabled();
    expect(busy).toHaveAttribute('aria-busy', 'true');
    finish();
    await screen.findByText('Draft saved.');
  });

  it('view-only: a chip, a view-only info line and no Save or Publish', async () => {
    mount(client(true), [VIEW]);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(screen.getByTestId('tool-info-line')).toHaveTextContent('You can view this tool, but changing it needs permission to manage tools.');
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Publish/ })).toBeNull();
  });

  it('archived: chip says Archived, info line says it is archived, only Unarchive is offered', async () => {
    const archived = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, isArchived: true, archivedAt: '2026-11-10T00:00:00Z' }, versions: [toolVersion()] }) });
    mount(archived, [...PUBLISHER, PERMISSIONS.toolsArchive]);
    await screen.findByRole('heading', { name: 'lookup_order' });
    expect(chipText()).toBe('Archived');
    expect(screen.getByTestId('tool-info-line')).toHaveTextContent(/This tool is archived/);
    const actions = screen.getByRole('group', { name: 'Tool actions' });
    expect(within(actions).getByRole('button', { name: 'Unarchive lookup_order' })).toBeEnabled();
    expect(within(actions).queryByRole('button', { name: /^Publish/ })).toBeNull();
  });

  it('Archive stays confirmed in a danger dialog before it runs', async () => {
    const toolClient = client(false);
    mount(toolClient, [...PUBLISHER, PERMISSIONS.toolsArchive]);
    fireEvent.click(await screen.findByRole('button', { name: 'Archive lookup_order' }));
    expect(toolClient.archiveTool).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(toolClient.archiveTool).toHaveBeenCalledWith(TOOL_ID));
  });
});
