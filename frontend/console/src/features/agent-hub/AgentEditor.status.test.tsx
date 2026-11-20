/**
 * File: AgentEditor.status.test.tsx
 * Added 2026-11-20 (build-console-polish). The agent editor's ONE status line and sticky Save / Publish bar in the five states the
 * owner named: no draft (published only), draft with unsaved edits, draft saved, draft waiting for a second person (the server
 * refused a publish because a different person must publish), and published. Also: the old wording ("Next draft (copy of version
 * 1)", "There is no draft to publish") is gone, each disabled action says why and is described by that reason, and the page is
 * short sections (tabs) with the version history collapsed.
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

/** The status line's text. */
const statusText = () => screen.getAllByRole('status').map((s) => s.textContent ?? '').find((t) => /Published v|Draft v|New ·|Archived/.test(t)) ?? '';

describe('AgentEditor status line and sticky actions', () => {
  it('no draft, published v1: says so, Save and Publish are disabled with their reasons', async () => {
    mount(client(false));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(statusText()).toBe('Published v1 · your changes become v2 when you save');
    const bar = screen.getByRole('group', { name: 'Agent actions' });
    const save = within(bar).getByRole('button', { name: 'Save draft' });
    const publish = within(bar).getByRole('button', { name: 'Publish' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('No changes to save');
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription('Nothing to publish yet');
    expect(screen.queryByText(/There is no draft to publish/)).toBeNull();
    // The bar reserves its own space: not sticky, fixed or absolute, and OUTSIDE the scrolling body (the body is its previous sibling).
    expect(bar.className).not.toMatch(/\b(sticky|fixed|absolute)\b/);
    const body = bar.previousElementSibling as HTMLElement;
    expect(body).toHaveAttribute('data-editor-body', 'true');
    expect(body.contains(bar)).toBe(false);
    expect(body.className).toMatch(/\boverflow-y-auto\b/);
    expect(screen.queryByText(/Next draft \(copy of version/)).toBeNull();
  });

  it('an edit turns the status into unsaved changes and enables Save', async () => {
    mount(client(false));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    expect(statusText()).toBe('Published v1 · unsaved changes become v2 when you save');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
    expect(screen.getByRole('group', { name: 'Agent actions' })).toHaveTextContent('You have unsaved changes.');
  });

  it('draft with unsaved edits: warns, and Publish says to save first', async () => {
    mount(client(true));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed again.' } });
    expect(statusText()).toBe('Draft v2 · unsaved changes');
    const publish = screen.getByRole('button', { name: 'Publish version 2' });
    expect(publish).toBeDisabled();
    expect(publish).toHaveAccessibleDescription(/Save your changes first/);
  });

  it('draft saved: info line, Save disabled (nothing to save), Publish enabled', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(statusText()).toBe('Draft v2 saved · v1 stays published until this is published');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('waiting for a second person: a maker-checker refusal turns the line into "waiting for approval by someone else"', async () => {
    const message = 'You authored a pinned tool version that writes, so a different person must publish this agent version.';
    mount(client(true, { publishAgentVersion: vi.fn().mockRejectedValue(new ApiError(message, 409, 'already-resolved')) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    await waitFor(() => expect(statusText()).toBe('Draft v2 · waiting for approval by someone else'));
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

  it('a viewer without manage rights sees a view-only line and no action bar', async () => {
    mount(client(true), [PERMISSIONS.agentsView]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(statusText()).toBe('Draft v2 · view only');
    expect(screen.queryByRole('group', { name: 'Agent actions' })).toBeNull();
  });

  it('a publisher who cannot edit is told so, not "view only" beside an enabled Publish', async () => {
    mount(client(true), [PERMISSIONS.agentsView, PERMISSIONS.agentsPublish]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(statusText()).toBe('Draft v2 · you can publish, not edit');
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeEnabled();
  });

  it('keeps the disabled reasons short enough to sit beside the button', async () => {
    mount(client(true));
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'Changed.' } });
    const reason = screen.getByRole('button', { name: 'Publish version 2' }).getAttribute('aria-describedby');
    expect(document.getElementById(reason ?? '')?.textContent ?? '').toBe('Save your changes first');
  });

  /** Adds one field named `name` to the input schema and returns the Save button. */
  async function addInputField(name: string) {
    await screen.findByRole('heading', { name: 'Triage agent' });
    fireEvent.click(screen.getByRole('tab', { name: 'Input and output' }));
    fireEvent.click(screen.getAllByRole('button', { name: 'Add a field' })[0]);
    fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: name } });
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
    fireEvent.change(screen.getAllByLabelText('Name')[1], { target: { value: 'code' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Fix these first')).toBeInTheDocument();
    expect(screen.getAllByText(/the name "code" is used twice/).length).toBeGreaterThan(0);
    expect(saveAgentDraft).not.toHaveBeenCalled();
  });

  it('is short sections: six tabs, one panel shown at a time, history and where-used collapsed', async () => {
    mount(client(true));
    await screen.findByRole('heading', { name: 'Triage agent' });
    const tabs = screen.getAllByRole('tab').map((t) => t.textContent);
    expect(tabs).toEqual(['Basics', 'Instructions', 'Input and output', expect.stringMatching(/^Tools/), 'Limits', 'Advanced']);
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
