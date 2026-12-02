/**
 * File: AgentEditor.status.test.tsx
 * Added 2026-11-20 (build-console-polish). The agent page's header (status chip and Save draft / Publish actions) and the one quiet info
 * line, in the states the owner named: no draft (published only), draft with unsaved edits, draft saved, draft waiting for a second
 * person (the server refused a publish because a different person must publish), published, and view-only. Also: the page is its own
 * page (breadcrumb, no hub tabs, no page header), the header actions are not a floating or reserved-space bar, each disabled action
 * says why and is described by that reason, and the page is short sections (tabs) with the version history collapsed.
 * Rewritten 2026-11-20 (owner redesign): the old status line and sticky action bar are gone; the chip and the header carry their facts.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, AGENT_SUMMARY, AGENT_V2, agentVersion, fakeAgentClient, fakeToolClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentEditor } from './AgentEditor';

const PUBLISHER = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage, PERMISSIONS.agentsPublish];

/** A client whose agent has a published v1 and, when asked, a saved draft v2. */
function client(withDraft: boolean, over: Parameters<typeof fakeAgentClient>[0] = {}) {
  const v1 = agentVersion();
  const v2 = agentVersion({ agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null, rowVersion: '00000000000000A2' });
  const agent = { ...AGENT_SUMMARY, draftVersionId: withDraft ? AGENT_V2 : null };
  return fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent, versions: withDraft ? [v1, v2] : [v1] }), ...over });
}

/** Mounts the editor for a publisher. */
function mount(agentClient: ReturnType<typeof client>, codes: readonly string[] = PUBLISHER) {
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={vi.fn()} />, { codes, clients: { agentAuthoringClient: agentClient, toolCatalogClient: fakeToolClient() } });
}

/** The status chip's text beside the title. */
const chipText = () => screen.getByTestId('status-chip').textContent ?? '';
/** The quiet info line's text. */
const infoText = () => screen.getByTestId('agent-info-line').textContent ?? '';

describe('AgentEditor header, chip and info line', () => {
  it('no draft, published v1: chip says Published, Save and Publish are disabled with their reasons, info line names version 2', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(chipText()).toBe('Published · v1');
    expect(infoText()).toBe('Changes are saved as version 2. Publishing needs a second person when a tool writes data or uses a credential.');
    const actions = screen.getByRole('group', { name: 'Agent actions' });
    const save = within(actions).getByRole('button', { name: 'Save draft' });
    const publish = within(actions).getByRole('button', { name: 'Publish' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('No changes to save');
    expect(save).toHaveAttribute('title', 'No changes to save');
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription('Nothing to publish yet');
    expect(within(actions).getByRole('button', { name: 'Archive agent' })).toBeEnabled();
    expect(screen.queryByText(/There is no draft to publish/)).toBeNull();
    expect(screen.queryByText(/Next draft \(copy of version/)).toBeNull();
  });

  it('the actions live in the header: no floating or reserved-space action bar and no scrolling editor body', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(document.querySelector('[data-reserves-space]')).toBeNull();
    expect(document.querySelector('[data-editor-body]')).toBeNull();
    const actions = screen.getByRole('group', { name: 'Agent actions' });
    expect(actions.className).not.toMatch(/\b(sticky|fixed|absolute)\b/);
    expect(actions.closest('header')).not.toBeNull();
    // The reason is hidden visually (no stacked helper) but is still the button's description.
    expect(document.getElementById(within(actions).getByRole('button', { name: 'Save draft' }).getAttribute('aria-describedby') ?? '')).toHaveClass('sr-only');
  });

  it('is its own page: a breadcrumb that links back, one h1, and the section tabs attached to the header as underline tabs', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'Triage agent' });
    const crumbs = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(within(crumbs).getByRole('link', { name: 'Agent Hub' })).toBeInTheDocument();
    expect(within(crumbs).getByRole('link', { name: 'Agents' })).toBeInTheDocument();
    expect(within(crumbs).getByText('Triage agent')).toHaveAttribute('aria-current', 'page');
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.queryByRole('link', { name: 'Back to agents' })).toBeNull();
    const tablist = screen.getByRole('tablist', { name: 'Agent sections' });
    expect(tablist).toHaveAttribute('data-variant', 'underline');
    expect(tablist.closest('header')).toBe(screen.getByRole('heading', { level: 1 }).closest('header'));
  });

  it('an edit turns the chip into unsaved changes and enables Save', async () => {
    mount(client(false));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    expect(chipText()).toBe('Published · v1 · unsaved changes');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
  });

  it('draft with unsaved edits: warns, and Publish says to save first', async () => {
    mount(client(true));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed again.' } });
    expect(chipText()).toBe('Draft v2 · unsaved changes');
    const publish = screen.getByRole('button', { name: 'Publish version 2' });
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription(/Save your changes first/);
  });

  it('draft saved: chip says not published, Save disabled (nothing to save), Publish enabled, info line names the draft version', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(chipText()).toBe('Draft v2 · not published');
    expect(infoText()).toBe('Changes are saved as version 2. Publishing needs a second person when a tool writes data or uses a credential.');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('waiting for a second person: a maker-checker refusal turns the chip into "waiting for approval"', async () => {
    const message = 'You authored a pinned tool version that writes, so a different person must publish this agent version.';
    mount(client(true, { publishAgentVersion: vi.fn().mockRejectedValue(new ApiError(message, 409, 'already-resolved')) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    await waitFor(() => expect(chipText()).toBe('Draft v2 · waiting for approval'));
  });

  it('busy: Save shows Saving... and is disabled while the request runs', async () => {
    let finish: () => void = () => undefined;
    const save = vi.fn().mockImplementation(() => new Promise<{ agentVersionId: string }>((resolve) => (finish = () => resolve({ agentVersionId: AGENT_V2 }))));
    mount(client(false, { saveAgentDraft: save }));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    const busy = await screen.findByRole('button', { name: 'Saving...' });
    expect(busy).toBeDisabled();
    expect(busy).toHaveAttribute('aria-busy', 'true');
    finish();
    await screen.findByText('Draft saved.');
  });

  it('a viewer without manage rights sees a view-only line and no actions', async () => {
    mount(client(true), [PERMISSIONS.agentsView]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(infoText()).toBe('You can view this agent, but changing it needs permission to manage agents.');
    expect(screen.queryByRole('group', { name: 'Agent actions' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Publish/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Archive agent' })).toBeNull();
  });

  it('a publisher who cannot edit keeps an enabled Publish and a line that does not promise edits', async () => {
    mount(client(true), [PERMISSIONS.agentsView, PERMISSIONS.agentsPublish]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(infoText()).toMatch(/needs permission to manage agents/);
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('without publish permission the info line does not say a second person publishes', async () => {
    mount(client(false), [PERMISSIONS.agentsView, PERMISSIONS.agentsManage]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(infoText()).toBe('Changes are saved as version 2. Someone with permission to publish makes it live.');
  });

  it('keeps the disabled reasons short enough to sit in a tooltip', async () => {
    mount(client(true));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    const reason = screen.getByRole('button', { name: 'Publish version 2' }).getAttribute('aria-describedby');
    expect(document.getElementById(reason ?? '')?.textContent ?? '').toBe('Save your changes first');
  });

  /** Adds one field named `name` to the input schema. */
  async function addInputField(name: string) {
    await screen.findByRole('heading', { name: 'Triage agent' });
    fireEvent.click(screen.getByRole('tab', { name: 'Input and output' }));
    fireEvent.click(screen.getAllByRole('button', { name: 'Add a field' })[0]);
    const panel = within(screen.getByRole('tabpanel', { name: 'Input and output section' }));
    fireEvent.change(panel.getAllByLabelText('Name')[0], { target: { value: name } });
  }

  it('refuses Save while a limit is not a number, and says which', async () => {
    const saveAgentDraft = vi.fn().mockResolvedValue({ agentVersionId: AGENT_V2 });
    mount(client(false, { saveAgentDraft }));
    await addInputField('code');
    fireEvent.change(screen.getByLabelText('Shortest length'), { target: { value: 'abc' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    const alert = await screen.findByText('Fix these first');
    expect(alert.closest('[role="alert"]') ?? alert.parentElement).toHaveTextContent(/Input schema: "code": the shortest length must be a number/);
    expect(saveAgentDraft).not.toHaveBeenCalled();
  });

  it('refuses Save while two fields share a name', async () => {
    const saveAgentDraft = vi.fn().mockResolvedValue({ agentVersionId: AGENT_V2 });
    mount(client(false, { saveAgentDraft }));
    await addInputField('code');
    fireEvent.click(screen.getAllByRole('button', { name: 'Add a field' })[0]);
    const panel = within(screen.getByRole('tabpanel', { name: 'Input and output section' }));
    fireEvent.change(panel.getAllByLabelText('Name')[1], { target: { value: 'code' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Fix these first')).toBeInTheDocument();
    expect(screen.getAllByText(/the name "code" is used twice/).length).toBeGreaterThan(0);
    expect(saveAgentDraft).not.toHaveBeenCalled();
  });

  it('is short sections: seven tabs (Capabilities and tools added in 17d), one panel shown at a time, history and where-used collapsed', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'Triage agent' });
    const tabs = screen.getAllByRole('tab').map((t) => t.textContent);
    expect(tabs).toEqual(['Basics', 'Instructions', 'Input and output', expect.stringMatching(/^Tools/), 'Capabilities and tools', 'Limits', 'Advanced']);
    expect(screen.getByRole('tabpanel', { name: 'Basics section' })).toBeVisible();
    const limits = document.querySelector('[role="tabpanel"][aria-label="Limits section"]');
    expect(limits).not.toBeVisible();
    // The display utility must not defeat the hidden attribute in a real browser: a hidden panel carries the hidden class.
    expect(limits).toHaveClass('hidden');
    expect(limits).not.toHaveClass('flex');
    fireEvent.click(screen.getByRole('tab', { name: 'Limits' }));
    expect(screen.getByRole('tabpanel', { name: 'Limits section' })).toBeVisible();
    for (const name of ['Version history', 'Where used']) {
      const region = screen.getByRole('region', { name });
      expect(region.querySelector('details')).not.toHaveAttribute('open');
    }
  });

  it('keeps internal names off the main surface: no submit_result, $schema, manifest, revision or definition version', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'Triage agent' });
    for (const name of ['Basics', 'Instructions', 'Input and output', 'Tools', 'Limits']) {
      fireEvent.click(screen.getByRole('tab', { name: new RegExp('^' + name) }));
    }
    const text = (screen.getByRole('region', { name: 'Working copy' }).textContent ?? '').replace(/\s+/g, ' ');
    const advanced = document.querySelector('[role="tabpanel"][aria-label="Advanced section"]')?.textContent ?? '';
    const main = text.replace(advanced, '');
    expect(main).not.toMatch(/submit_result|\$schema|manifest|definition version|revision/i);
  });
});
