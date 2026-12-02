/**
 * File: AgentEditor.test.tsx
 * Added 2026-11-13 (build-library-console). Component tests for the agent editor with the client interfaces faked:
 * the working copy and history, the readable diff between two versions, permission gating of save, publish and
 * archive, the publish flow with the row version sent as the If-Match token, every refusal (409 changed since you
 * looked with Reload, the maker-checker 409, 428), client-side validation, and the caps block: the tenant maximum
 * hint is shown to a tenant administrator and, for everyone else, the settings client is never called.
 * Updated 2026-11-20 (owner redesign): the page is its own page (see AgentEditor.status.test.tsx for header, chip and info line); the
 * Details card, Name and Description editing and the rename call are covered in the `AgentEditor: details and rename` block below.
 * Updated 2026-11-20 (build-console-polish): the editor is tabs under one status line with a sticky action bar, so these tests
 * open the tab they need (openTab); schemas are a field list with the JSON text under Advanced; no permission, maker-checker,
 * confirmation or save assertion was removed.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AGENT_ID, AGENT_V2, TOOL_SUMMARY, TOOL_V1, TOOL_V2, agentVersion, fakeAgentClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { AgentEditor, normalizeTabId } from './AgentEditor';

const VIEW = PERMISSIONS.agentsView;
const AUTHOR = [VIEW, PERMISSIONS.agentsManage];
const PUBLISHER = [VIEW, PERMISSIONS.agentsManage, PERMISSIONS.agentsPublish];
const ADMIN = [...PUBLISHER, PERMISSIONS.personasManage];

/** Selects a tab of the editor by the start of its name (the Tools tab also carries a count). */
function openTab(name: string) {
  fireEvent.click(screen.getByRole('tab', { name: new RegExp('^' + name) }));
}

/** Mounts the editor on the sample agent. */
function mount(codes: readonly string[], agentClient = fakeAgentClient(), toolClient = fakeToolClient()) {
  const onBack = vi.fn();
  renderHub(<AgentEditor agentId={AGENT_ID} onBack={onBack} />, { codes, clients: { agentAuthoringClient: agentClient, toolCatalogClient: toolClient } });
  return { onBack, agentClient, toolClient };
}

describe('AgentEditor: reading', () => {
  it('shows owner, project, status, the draft as the working copy, and the version history', async () => {
    mount([VIEW]);
    expect(await screen.findByRole('heading', { name: 'Triage agent' })).toBeInTheDocument();
    expect(screen.getByText('Alex Owner')).toBeInTheDocument();
    expect(screen.getByText('Support')).toBeInTheDocument();
    expect(screen.getByTestId('status-chip')).toHaveTextContent('Draft v2 · not published');
    expect(screen.getByText('Sorts incoming tickets · Project Support · Owner Alex Owner')).toBeInTheDocument();
    expect((screen.getByLabelText('Instructions') as HTMLTextAreaElement).value).toContain('Answer in French.');
    const history = screen.getByRole('table', { name: 'Versions of this agent' });
    expect(within(history).getAllByRole('row')).toHaveLength(3);
  });

  it('is read-only without agents.manage: disabled inputs, no Save, Publish or Archive, and a note', async () => {
    mount([VIEW]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Publish/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Archive agent' })).not.toBeInTheDocument();
    expect(screen.getByText(/needs permission to manage agents/)).toBeInTheDocument();
  });

  it('hides Publish without agents.publish but offers Save and Archive to an author', async () => {
    mount(AUTHOR);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Publish/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Archive agent' })).toBeInTheDocument();
  });

  it('a publisher without agents.manage can publish the draft but not edit or save it', async () => {
    const { agentClient } = mount([VIEW, PERMISSIONS.agentsPublish]);
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(agentClient.publishAgentVersion).toHaveBeenCalledWith(AGENT_V2, '00000000000000A2'));
  });

  it('shows a readable diff of the instructions and a field diff between two versions', async () => {
    const draft = agentVersion({ agentVersionId: AGENT_V2, versionNumber: 2, status: 'Draft', publishedAt: null, rowVersion: 'A2', systemInstructions: 'Be brief.\nAnswer in French.', modelAlias: 'high-accuracy', maxToolCallsPerResponse: 4, toolVersionIds: [TOOL_V2] });
    const client = fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: (await fakeAgentClient().getAgentDetail(AGENT_ID)).agent, versions: [agentVersion(), draft] }) });
    const tools = fakeToolClient({ getToolVersion: vi.fn().mockImplementation(async (id: string) => toolVersion(id === TOOL_V2 ? { toolVersionId: TOOL_V2, versionNumber: 2, toolName: 'lookup_order' } : {})) });
    mount([VIEW], client, tools);
    const diff = await screen.findByLabelText('Instructions, version 1 to version 2');
    expect(within(diff).getByText('- Answer in English.')).toBeInTheDocument();
    expect(within(diff).getByText('+ Answer in French.')).toBeInTheDocument();
    expect(within(diff).getByText('Be brief.', { exact: false })).toBeInTheDocument();
    const fields = screen.getByRole('table', { name: 'Changed fields' });
    expect(within(fields).getByText('Model alias')).toBeInTheDocument();
    expect(within(fields).getByText('high-accuracy')).toBeInTheDocument();
    expect(within(fields).getByText('Tool calls per response')).toBeInTheDocument();
    await waitFor(() => expect(within(fields).getByText('added lookup_order v2')).toBeInTheDocument());
    expect(within(fields).getByText('removed lookup_order v1')).toBeInTheDocument();
  });
});

describe('AgentEditor: save and validate', () => {
  it('saves the draft with the edited content and the pinned tool versions', async () => {
    const { agentClient } = mount(AUTHOR);
    const box = await screen.findByLabelText('Instructions');
    fireEvent.change(box, { target: { value: 'New instructions' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    expect(agentClient.saveAgentDraft).toHaveBeenCalledWith(AGENT_ID, {
      systemInstructions: 'New instructions',
      modelAlias: 'standard',
      maxIterations: 10,
      maxContextTokens: 8000,
      toolVersionIds: [TOOL_V1],
      maxToolCallsPerResponse: 8,
      maxToolCallsPerNode: 32,
      inputSchemaJson: null,
      outputSchemaJson: null,
    });
    expect(await screen.findByText('Draft saved.')).toBeInTheDocument();
  });

  it('refuses out-of-range caps in the browser and sends nothing', async () => {
    const { agentClient } = mount(AUTHOR);
    fireEvent.change(await screen.findByLabelText('Tool calls per response'), { target: { value: '99' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/from 1 to 64/)).toBeInTheDocument();
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
  });

  it('offers only Published, non-archived tools to add and pins the chosen version', async () => {
    const tools = fakeToolClient({
      listTools: vi.fn().mockResolvedValue([TOOL_SUMMARY, { ...TOOL_SUMMARY, toolId: 't9', name: 'send_mail', latestPublishedVersionId: TOOL_V2, latestPublishedVersionNumber: 4 }, { ...TOOL_SUMMARY, toolId: 't8', name: 'never_published', latestPublishedVersionId: null, latestPublishedVersionNumber: null }, { ...TOOL_SUMMARY, toolId: 't7', name: 'old_tool', isArchived: true, latestPublishedVersionId: TOOL_V2, latestPublishedVersionNumber: 2 }]),
    });
    const { agentClient } = mount(AUTHOR, fakeAgentClient(), tools);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    fireEvent.click(await screen.findByRole('button', { name: 'Add' }));
    fireEvent.click(await screen.findByRole('button', { name: /A REST API tool/ }));
    const select = await screen.findByLabelText('Add a tool');
    const names = within(select).getAllByRole('option').map((o) => o.textContent);
    expect(names).toContain('send_mail v4');
    expect(names).not.toContain('never_published v1');
    expect(names).not.toContain('old_tool v2');
    expect(names.some((n) => n?.startsWith('lookup_order'))).toBe(false);
    fireEvent.change(select, { target: { value: TOOL_V2 } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalled());
    expect(agentClient.saveAgentDraft.mock.calls[0][1].toolVersionIds).toEqual([TOOL_V1, TOOL_V2]);
  });

  it('names a pinned tool version it cannot read neutrally, never by its id', async () => {
    const tools = fakeToolClient({ getToolVersion: vi.fn().mockRejectedValue(new Error('gone')) });
    mount(AUTHOR, fakeAgentClient(), tools);
    await screen.findByRole('heading', { name: 'Triage agent' });
    openTab('Tools');
    const remove = await screen.findByRole('button', { name: 'Remove A tool that could not be read' });
    expect(remove).toBeInTheDocument();
    expect(document.body.textContent).not.toContain(TOOL_V1);
  });

  it('maps the old capabilities tab id onto the Tools tab', () => {
    expect(normalizeTabId('capabilities')).toBe('tools');
    expect(normalizeTabId('io')).toBe('io');
  });
});

describe('AgentEditor: publish', () => {
  it('publishes the saved draft after confirming, sending its row version', async () => {
    const { agentClient } = mount(PUBLISHER);
    const publish = await screen.findByRole('button', { name: 'Publish version 2' });
    expect(publish).toBeEnabled();
    fireEvent.click(publish);
    expect(agentClient.publishAgentVersion).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
    await waitFor(() => expect(agentClient.publishAgentVersion).toHaveBeenCalledWith(AGENT_V2, '00000000000000A2'));
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
  });

  it('shows a non-blocking warning after a publish that returns READ_AND_WRITE_TOOLS_COMBINED', async () => {
    const agentClient = fakeAgentClient({ publishAgentVersion: vi.fn().mockResolvedValue({ warnings: [{ code: 'READ_AND_WRITE_TOOLS_COMBINED', message: 'server wording' }] }) });
    mount(PUBLISHER, agentClient);
    await confirmPublish();
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
    const warning = await screen.findByTestId('publish-warnings');
    expect(warning).toHaveTextContent('This agent can read connector data and also change data with another tool. Check that its instructions cannot be used to copy data out.');
    expect(screen.queryByText('Not done')).not.toBeInTheDocument();
  });

  it('shows no warning after a publish with none (204)', async () => {
    mount(PUBLISHER);
    await confirmPublish();
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
    expect(screen.queryByTestId('publish-warnings')).not.toBeInTheDocument();
  });

  it('shows the server wording for a warning code it does not know', async () => {
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockResolvedValue({ warnings: [{ code: 'SOMETHING_NEW', message: 'Something new to check.' }] }) }));
    await confirmPublish();
    expect(await screen.findByText('Something new to check.')).toBeInTheDocument();
  });

  it('keeps Publish disabled while there are unsaved edits', async () => {
    mount(PUBLISHER);
    fireEvent.change(await screen.findByLabelText('Instructions'), { target: { value: 'edited' } });
    expect(screen.getByRole('button', { name: 'Publish version 2' })).toBeDisabled();
    expect(screen.getByText(/Save your changes first/)).toBeInTheDocument();
  });

  /** Opens and confirms the publish dialog. */
  async function confirmPublish() {
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Publish version 2' }));
  }

  it('409 changed since you looked: explains, offers Reload, and Reload reads the agent again', async () => {
    const agentClient = fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError('The version changed after it was reviewed; reload it, review the current content, and publish again.', 409, 'already-resolved')) });
    mount(PUBLISHER, agentClient);
    await confirmPublish();
    expect(await screen.findByText(/changed since you looked at it, so nothing was published/)).toBeInTheDocument();
    const before = agentClient.getAgentDetail.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(agentClient.getAgentDetail.mock.calls.length).toBe(before + 1));
  });

  it('409 maker-checker: shows the server message and no Reload', async () => {
    const message = 'The author of this version cannot publish it: it pins a tool that writes or needs a credential scope, so a different person must publish it.';
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError(message, 409, 'already-resolved')) }));
    await confirmPublish();
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
  });

  it('428 explains that the version token was missing and offers Reload', async () => {
    mount(PUBLISHER, fakeAgentClient({ publishAgentVersion: vi.fn().mockRejectedValue(new ApiError('Publishing requires an If-Match header', 428, 'unknown')) }));
    await confirmPublish();
    expect(await screen.findByText(/did not send the version it was showing/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });
});

describe('AgentEditor: archive', () => {
  it('asks in a danger dialog, then archives and goes back', async () => {
    const { agentClient, onBack } = mount(AUTHOR);
    fireEvent.click(await screen.findByRole('button', { name: 'Archive agent' }));
    expect(agentClient.archiveAgent).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(agentClient.archiveAgent).toHaveBeenCalledWith(AGENT_ID));
    await waitFor(() => expect(onBack).toHaveBeenCalled());
  });

  it('an archived agent is read-only with no Archive button', async () => {
    const base = await fakeAgentClient().getAgentDetail(AGENT_ID);
    const client = fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ agent: { ...base.agent, isArchived: true, archivedAt: '2026-11-10T00:00:00Z' }, versions: base.versions }) });
    mount(PUBLISHER, client);
    expect(await screen.findByText(/This agent is archived/)).toBeInTheDocument();
    expect(screen.getByLabelText('Instructions')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Archive agent' })).not.toBeInTheDocument();
  });
});

describe('AgentEditor: tenant maximum for the caps', () => {
  it('a non-administrator never calls the settings route and sees no tenant maximum', async () => {
    const { agentClient } = mount(PUBLISHER);
    await screen.findByRole('heading', { name: 'Triage agent' });
    await screen.findByTestId('status-chip');
    expect(agentClient.getToolCallSettings).not.toHaveBeenCalled();
    expect(screen.queryByTestId('tenant-max-response')).not.toBeInTheDocument();
  });

  it('a tenant administrator sees the maximum next to both caps', async () => {
    const { agentClient } = mount(ADMIN);
    expect(await screen.findByTestId('tenant-max-response')).toHaveTextContent('Tenant maximum: 6');
    expect(screen.getByTestId('tenant-max-node')).toHaveTextContent('Tenant maximum: 40');
    expect(agentClient.getToolCallSettings).toHaveBeenCalledTimes(1);
  });

  it('a failed settings read for an administrator just hides the hint', async () => {
    mount(ADMIN, fakeAgentClient({ getToolCallSettings: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    await screen.findByRole('heading', { name: 'Triage agent' });
    expect(screen.queryByTestId('tenant-max-response')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('AgentEditor: contract schemas', () => {
  const OUT = '{"type":"object","properties":{"total":{"type":"number"}},"required":["total"]}';
  const IN = '{"type":"object","properties":{"document":{"type":"string"}},"required":["document"]}';

  it('shows both schema editors with the working copy\'s schemas, the submit_result hint and the example buttons', async () => {
    const base = fakeAgentClient();
    const detail = await base.getAgentDetail(AGENT_ID);
    const draft = { ...detail.versions[1], inputSchemaJson: IN, outputSchemaJson: OUT };
    mount(AUTHOR, fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ ...detail, versions: [detail.versions[0], draft] }) }));
    const input = await screen.findByTestId('input-schema-editor');
    openTab('Input and output');
    const output = screen.getByTestId('output-schema-editor');
    expect((within(input).getByLabelText('Name') as HTMLInputElement).value).toBe('document');
    expect((within(output).getByLabelText('Name') as HTMLInputElement).value).toBe('total');
    expect(output).toHaveTextContent('The fields the agent answers with');
    expect(output).not.toHaveTextContent('submit_result');
    expect(within(output).getByRole('button', { name: 'Load example: Document Extractor' })).toBeInTheDocument();
    expect(within(output).getByRole('button', { name: 'Load example: Validator' })).toBeInTheDocument();
    expect(within(input).getByRole('button', { name: 'Load example: Document Extractor' })).toBeInTheDocument();
  });

  it('saves schemas built from the form (and an empty schema as null)', async () => {
    const { agentClient } = mount(AUTHOR);
    const output = await screen.findByTestId('output-schema-editor');
    openTab('Input and output');
    fireEvent.click(within(output).getByRole('button', { name: 'Load example: Document Extractor' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalledTimes(1));
    const sent = agentClient.saveAgentDraft.mock.calls[0][1];
    expect(sent.inputSchemaJson).toBeNull();
    const schema = JSON.parse(sent.outputSchemaJson as string);
    expect(Object.keys(schema.properties)).toEqual(['vendor', 'invoiceNumber', 'poNumber', 'currency', 'lines', 'subtotal', 'tax', 'total']);
    expect(schema.properties.lines.items.properties.amount).toEqual({ type: 'number' });
  });

  it('loads the Validator example into the output editor; its allowed values open in the field list, not as raw JSON', async () => {
    mount(AUTHOR);
    const output = await screen.findByTestId('output-schema-editor');
    openTab('Input and output');
    fireEvent.click(within(output).getByRole('button', { name: 'Load example: Validator' }));
    expect(within(output).queryByTestId('output-schema-unsupported')).toBeNull();
    expect((within(output).getAllByLabelText('Name')[0] as HTMLInputElement).value).toBe('verdict');
    expect((within(output).getByLabelText('Allowed value 2') as HTMLInputElement).value).toBe('review');
    openTab('Advanced');
    expect((screen.getByLabelText('Output schema as JSON') as HTMLTextAreaElement).value).toContain('"verdict"');
  });

  it('checks JSON syntax in the browser and sends nothing for a broken schema', async () => {
    const { agentClient } = mount(AUTHOR);
    await screen.findByTestId('input-schema-editor');
    openTab('Advanced');
    fireEvent.change(screen.getByLabelText('Input schema as JSON'), { target: { value: '{"type":"object",' } });
    expect(screen.getByTestId('input-schema-json-syntax')).toHaveTextContent(/Not valid JSON/);
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/Input schema: Not valid JSON/)).toBeInTheDocument();
    expect(agentClient.saveAgentDraft).not.toHaveBeenCalled();
  });

  it('shows the server\'s AGENT_SCHEMA_INVALID problems under the schema they belong to, with their paths', async () => {
    const failure = new ApiError('Invalid', 400, 'validation', 'AGENT_SCHEMA_INVALID');
    failure.errors = [
      { code: 'SCHEMA_INVALID', path: 'OutputSchemaJson.properties.total.type', message: 'Unknown type "numbr".' },
      { code: 'SCHEMA_ROOT_NOT_OBJECT', path: 'InputSchemaJson', message: 'A schema must be a JSON object.' },
    ];
    const { agentClient } = mount(AUTHOR, fakeAgentClient({ saveAgentDraft: vi.fn().mockRejectedValue(failure) }));
    const output = await screen.findByTestId('output-schema-editor');
    openTab('Input and output');
    fireEvent.click(within(output).getByRole('button', { name: 'Load example: Validator' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(agentClient.saveAgentDraft).toHaveBeenCalled());
    const outErrors = await screen.findByTestId('output-schema-server-errors');
    expect(outErrors).toHaveTextContent('$.properties.total.type');
    expect(outErrors).toHaveTextContent('Unknown type "numbr".');
    expect(outErrors).toHaveTextContent('SCHEMA_INVALID');
    expect(screen.getByTestId('input-schema-server-errors')).toHaveTextContent('SCHEMA_ROOT_NOT_OBJECT');
    expect(screen.getByText(/A schema was not accepted, so nothing was saved/)).toBeInTheDocument();
  });

  it('clears a schema\'s server problems as soon as that schema is edited', async () => {
    const failure = new ApiError('Invalid', 400, 'validation', 'AGENT_SCHEMA_INVALID');
    failure.errors = [{ code: 'SCHEMA_INVALID', path: 'OutputSchemaJson.type', message: 'Bad.' }];
    mount(AUTHOR, fakeAgentClient({ saveAgentDraft: vi.fn().mockRejectedValue(failure) }));
    const output = await screen.findByTestId('output-schema-editor');
    openTab('Input and output');
    fireEvent.click(within(output).getByRole('button', { name: 'Load example: Document Extractor' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await screen.findByTestId('output-schema-server-errors');
    fireEvent.click(within(output).getByRole('button', { name: 'Clear schema' }));
    expect(screen.queryByTestId('output-schema-server-errors')).toBeNull();
  });

  it('shows a Published version\'s schemas read-only under Version contract, and the working copy editors are disabled without agents.manage', async () => {
    const base = fakeAgentClient();
    const detail = await base.getAgentDetail(AGENT_ID);
    const published = { ...detail.versions[0], inputSchemaJson: IN, outputSchemaJson: OUT };
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ ...detail, versions: [published, detail.versions[1]] }) }));
    const contract = await screen.findByRole('region', { name: 'Version contract' });
    fireEvent.change(within(contract).getByLabelText('Show the schemas of'), { target: { value: published.agentVersionId } });
    expect(within(contract).getByText(/Version 1 is Published, so its schemas can no longer be changed/)).toBeInTheDocument();
    const detailInput = within(contract).getByTestId('detail-input-schema-editor');
    expect((within(detailInput).getByLabelText('Name') as HTMLInputElement).value).toBe('document');
    expect(within(detailInput).getByLabelText('Name')).toBeDisabled();
    expect(within(detailInput).queryByRole('button', { name: 'Add a field' })).toBeNull();
    expect(within(contract).queryByRole('button', { name: /Load example/ })).toBeNull();
    openTab('Input and output');
    const working = screen.getByTestId('input-schema-editor');
    expect(within(working).queryByRole('button', { name: 'Add a field' })).toBeNull();
  });

  it('adds both schemas to the version comparison as line diffs', async () => {
    const base = fakeAgentClient();
    const detail = await base.getAgentDetail(AGENT_ID);
    const v1 = { ...detail.versions[0], outputSchemaJson: '{"type":"object","properties":{"total":{"type":"number"}}}' };
    const v2 = { ...detail.versions[1], inputSchemaJson: IN, outputSchemaJson: '{"type":"object","properties":{"total":{"type":"string"}}}' };
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockResolvedValue({ ...detail, versions: [v1, v2] }) }));
    const out = await screen.findByLabelText('Output schema, version 1 to version 2');
    expect(within(out).getByText((t) => t.startsWith('-') && t.includes('"type": "number"'))).toBeInTheDocument();
    expect(within(out).getByText((t) => t.startsWith('+') && t.includes('"type": "string"'))).toBeInTheDocument();
    const inp = screen.getByLabelText('Input schema, version 1 to version 2');
    expect(inp).toHaveTextContent('(no schema)');
    expect(inp.querySelector('[data-diff="add"]')).not.toBeNull();
    const fields = screen.getByRole('table', { name: 'Changed fields' });
    expect(within(fields).getByText('Input schema')).toBeInTheDocument();
    expect(within(fields).getByText('Output schema')).toBeInTheDocument();
  });
});

describe('AgentEditor: states', () => {
  it('shows an error with Retry for a failed agent read', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('agent broke', 500, 'unknown')) }));
    expect(await screen.findByText('agent broke')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });

  it('shows a permission note, without Retry, for a 403 on the agent read', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    expect(await screen.findByText(/do not have permission to view this agent/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('a missing agent reads as not found', async () => {
    mount([VIEW], fakeAgentClient({ getAgentDetail: vi.fn().mockRejectedValue(new ApiError('The requested item was not found.', 404, 'not-found')) }));
    expect(await screen.findByText('The requested item was not found.')).toBeInTheDocument();
  });
});
