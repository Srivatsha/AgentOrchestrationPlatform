/**
 * File: Templates.test.tsx
 * Added 2026-11-19 (build-starter-agents). Component tests for the Templates tab and the Use template flow, with the narrow
 * template client and the LLM settings client faked (never the network): the gallery shows all six cards with Planned ones
 * disabled and the missing engines named, a user without agents.manage cannot use, the dialog validates and sends the
 * right body, the result view lists tool outcomes and next steps with links, and a 409 is mapped to a clear message.
 */
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { AgentTemplateDetail, AgentTemplateSummary, IAgentTemplateClient } from '@/shared/api/IAgentTemplateClient';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { TemplatesTab } from './TemplatesTab';
import { describeUseFailure, plannedReason } from './templateErrors';

/** Builds a template summary. */
function summary(over: Partial<AgentTemplateSummary>): AgentTemplateSummary {
  return {
    templateId: 'doc-extractor',
    templateVersion: 1,
    name: 'Document Extractor',
    description: 'Reads a document and extracts fields.',
    category: 'Documents',
    status: 'Available',
    requiredEngines: [],
    missingEngines: [],
    toolNames: ['read_document'],
    inputSummary: ['artifactId: string*'],
    outputSummary: ['fields: object*'],
    ...over,
  };
}

const TEMPLATES: AgentTemplateSummary[] = [
  summary({ templateId: 'data-fetcher', name: 'Data Fetcher', status: 'Planned', requiredEngines: ['data-relational'], missingEngines: ['data-relational'], toolNames: [] }),
  summary({ templateId: 'web-navigator', name: 'Web Navigator', status: 'Planned', requiredEngines: ['browser'], missingEngines: ['browser'], toolNames: [] }),
  summary({}),
  summary({ templateId: 'classifier', name: 'Classifier / Router', toolNames: [] }),
  summary({ templateId: 'validator', name: 'Validator', toolNames: [] }),
  summary({ templateId: 'summarizer', name: 'Summarizer / Reporter', toolNames: [] }),
];

const DETAIL: AgentTemplateDetail = {
  summary: TEMPLATES[2],
  purpose: 'Extracts fields from a document.',
  instructions: 'Read the document and return the fields.',
  inputSchemaJson: '{"type":"object"}',
  outputSchemaJson: '{"type":"object"}',
  limits: { maxIterations: 6, maxContextTokens: 12000, maxToolCallsPerResponse: 4, maxToolCallsPerNode: 12 },
  suggestedModelAlias: null,
  tools: [{ toolName: 'read_document', connectorType: 'Artifact', operationKey: 'read', sideEffect: 'ReadOnly', description: 'Reads an artifact.', inputSchemaJson: '{}' }],
};

/** A fake template client; every method a `vi.fn`. */
function fakeClient(over: Partial<IAgentTemplateClient> = {}) {
  return {
    listTemplates: vi.fn().mockResolvedValue(TEMPLATES),
    getTemplate: vi.fn().mockResolvedValue(DETAIL),
    useTemplate: vi.fn().mockResolvedValue({
      agentId: 'agent-1',
      draftVersionId: 'dv-1',
      templateId: 'doc-extractor',
      templateVersion: 1,
      tools: [{ toolName: 'read_document', toolId: 'tool-1', toolVersionId: 'tv-1', outcome: 'Created', pinned: false }],
      nextSteps: ['Publish the read_document tool.', 'Add the tool to the agent.'],
    }),
    ...over,
  };
}

/** A fake LLM client that lists two aliases. */
function fakeLlm(fail = false) {
  return {
    listRoutes: vi.fn().mockImplementation(async () => {
      if (fail) throw new ApiError('no', 403, 'forbidden');
      return { routes: [{ routeKind: 'Alias', routeKey: 'standard', chain: [], updatedAt: '', updatedByUserId: null }, { routeKind: 'Alias', routeKey: 'fast', chain: [], updatedAt: '', updatedByUserId: null }, { routeKind: 'ComplexityHint', routeKey: 'hard', chain: [], updatedAt: '', updatedByUserId: null }], knownProviders: [] };
    }),
  };
}

/** Mounts the tab with the fakes. */
function mount(codes: readonly string[], client = fakeClient(), llm = fakeLlm()) {
  renderHub(<TemplatesTab />, { codes, clients: { agentTemplateClient: client, llmSettingsClient: llm as never } });
  return client;
}

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];

describe('Templates gallery', () => {
  it('shows all six templates, with Planned ones named and disabled', async () => {
    mount(MANAGE);
    const list = await screen.findByRole('list', { name: 'Agent templates' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(6);
    const fetcher = within(list).getByRole('listitem', { name: 'Data Fetcher' });
    expect(within(fetcher).getByText('Planned')).toBeInTheDocument();
    expect(within(fetcher).getByText(/needs the data relational engine/)).toBeInTheDocument();
    expect(within(fetcher).getByRole('button', { name: 'Use Data Fetcher' })).toBeDisabled();
    expect(within(list).getByRole('button', { name: 'Use Web Navigator' })).toBeDisabled();
    expect(within(list).getByRole('button', { name: 'Use Document Extractor' })).toBeEnabled();
    expect(within(list).getByRole('button', { name: 'Use Validator' })).toBeEnabled();
  });

  it('lets a user without agents.manage preview but not use', async () => {
    const client = mount([PERMISSIONS.agentsView]);
    const use = await screen.findByRole('button', { name: 'Use Document Extractor' });
    expect(use).toBeDisabled();
    expect(screen.getAllByText(/needs the agents\.manage permission/).length).toBeGreaterThan(0);
    await userEvent.click(screen.getByRole('button', { name: 'Preview Document Extractor' }));
    expect(await screen.findByText('Extracts fields from a document.')).toBeInTheDocument();
    expect(screen.getByText('Read the document and return the fields.')).toBeInTheDocument();
    expect(screen.getByText('Max iterations: 6')).toBeInTheDocument();
    expect(within(screen.getByRole('dialog')).getByText('read_document')).toBeInTheDocument();
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Use template' })).toBeDisabled();
    expect(client.useTemplate).not.toHaveBeenCalled();
  });
});

describe('Use template dialog', () => {
  it('requires an alias, validates limits, and sends the chosen values', async () => {
    const client = mount(MANAGE);
    await userEvent.click(await screen.findByRole('button', { name: 'Use Document Extractor' }));
    const dialog = await screen.findByRole('dialog');
    const alias = await within(dialog).findByLabelText('Model alias');
    expect(within(alias).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose an alias…', 'standard', 'fast']);
    expect(within(dialog).getByLabelText('Max iterations')).toHaveValue('6');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText('Choose a model alias.')).toBeInTheDocument();
    expect(client.useTemplate).not.toHaveBeenCalled();

    await userEvent.selectOptions(alias, 'fast');
    await userEvent.clear(within(dialog).getByLabelText('Tool calls per response'));
    await userEvent.type(within(dialog).getByLabelText('Tool calls per response'), '99');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText(/from 1 to 64/)).toBeInTheDocument();
    expect(client.useTemplate).not.toHaveBeenCalled();

    await userEvent.clear(within(dialog).getByLabelText('Tool calls per response'));
    await userEvent.type(within(dialog).getByLabelText('Tool calls per response'), '3');
    await userEvent.type(within(dialog).getByLabelText('Name (optional)'), 'Invoice reader');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    await waitFor(() =>
      expect(client.useTemplate).toHaveBeenCalledWith('doc-extractor', {
        name: 'Invoice reader',
        projectId: null,
        modelAlias: 'fast',
        maxIterations: 6,
        maxContextTokens: 12000,
        maxToolCallsPerResponse: 3,
        maxToolCallsPerNode: 12,
      }),
    );
  });

  it('shows the result with tool outcomes, next steps as a checklist, and links', async () => {
    mount(MANAGE);
    await userEvent.click(await screen.findByRole('button', { name: 'Use Document Extractor' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.selectOptions(await within(dialog).findByLabelText('Model alias'), 'standard');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await screen.findByText('Draft agent created')).toBeInTheDocument();
    expect(screen.getByText('Created')).toBeInTheDocument();
    expect(screen.getByText('Not added to the agent yet')).toBeInTheDocument();
    expect(screen.getAllByRole('checkbox')).toHaveLength(2);
    expect(screen.getByText('Publish the read_document tool.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open agent draft' })).toHaveAttribute('href', '/agent-hub?tab=agents&agent=agent-1');
    expect(screen.getByRole('link', { name: 'Open tool read_document' })).toHaveAttribute('href', '/agent-hub?tab=tools&tool=tool-1');
  });

  it('puts "Publish these tools first" first, with a direct link to each unpublished tool', async () => {
    const client = fakeClient({
      useTemplate: vi.fn().mockResolvedValue({
        agentId: 'agent-1',
        draftVersionId: 'dv-1',
        templateId: 'data-fetcher',
        templateVersion: 1,
        tools: [
          { toolName: 'read_orders', toolId: 'tool-1', toolVersionId: 'tv-1', outcome: 'Created', pinned: false },
          { toolName: 'read_vendors', toolId: 'tool-2', toolVersionId: 'tv-2', outcome: 'Reused', pinned: false },
          { toolName: 'read_items', toolId: 'tool-3', toolVersionId: 'tv-3', outcome: 'Reused', pinned: true },
        ],
        nextSteps: ['Publish these tools first: read_orders, read_vendors (Agent Hub › Tools).', 'Open the agent draft and add the published tools.', 'Publish the agent version.'],
      }),
    });
    mount(MANAGE, client);
    await userEvent.click(await screen.findByRole('button', { name: 'Use Document Extractor' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.selectOptions(await within(dialog).findByLabelText('Model alias'), 'standard');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    const steps = within(await screen.findByRole('region', { name: 'Next steps' })).getAllByRole('listitem');
    expect(steps[0]).toHaveTextContent('Publish these tools first: read_orders, read_vendors');
    expect(within(steps[0]).getByRole('link', { name: 'read_orders' })).toHaveAttribute('href', '/agent-hub?tab=tools&tool=tool-1');
    expect(within(steps[0]).getByRole('link', { name: 'read_vendors' })).toHaveAttribute('href', '/agent-hub?tab=tools&tool=tool-2');
    expect(within(steps[0]).queryByRole('link', { name: 'read_items' })).not.toBeInTheDocument();
    expect(within(steps[1]).queryByRole('link')).not.toBeInTheDocument();
  });

  it('falls back to a typed alias when the alias list is not readable, and maps a 409 to a clear message', async () => {
    const client = fakeClient({ useTemplate: vi.fn().mockRejectedValue(new ApiError('Template needs the browser engine.', 409, 'unknown')) });
    mount(MANAGE, client, fakeLlm(true));
    await userEvent.click(await screen.findByRole('button', { name: 'Use Document Extractor' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(await within(dialog).findByLabelText('Model alias'), 'standard');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create draft agent' }));
    expect(await within(dialog).findByText('Template needs the browser engine. No agent was added to your list.')).toBeInTheDocument();
  });
});

describe('template wording', () => {
  it('names missing engines and maps each refusal', () => {
    expect(plannedReason(['browser'])).toContain('browser engine');
    expect(plannedReason([])).toBe('');
    expect(describeUseFailure(new ApiError('x', 404, 'not-found'))).toMatch(/not found/);
    expect(describeUseFailure(new ApiError('x', 403, 'forbidden'))).toMatch(/agents\.manage/);
    const bad = new ApiError('x', 400, 'validation');
    bad.detail = 'Alias nope is not configured.';
    expect(describeUseFailure(bad)).toContain('Alias nope is not configured.');
  });
});
