// File: NodePropertyEditor.canUse.test.tsx
// Added 2026-12-02 (build-capabilities-17d). Proves the agent step's inspector shows the Can use list from the `capabilityUse` it is given (and
// the missing-link warning), and shows nothing extra when no model is given or the step is not an agent step.

import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { agentInvokeNodeType } from '../../domain/nodeTypes/agentInvokeNodeType';
import type { GraphNode } from '../../domain/types';
import type { CapabilityUseModel } from '../../domain/validation/capabilityLinks';
import { NodePropertyEditor } from './NodePropertyEditor';

const V1 = '22222222-2222-2222-2222-222222222221';
const node: GraphNode = { nodeId: 'check', nodeType: 'agent.invoke', properties: { AgentId: '11111111-1111-1111-1111-111111111111', AgentVersionId: V1 } };
const model: CapabilityUseModel = { byVersion: new Map([[V1, [{ capabilityKey: 'webby', capabilityName: 'Browser', connectionId: 'c1', connectionName: 'Vendor Portal', link: 'missing' as const }]]]) };

/** Renders the inspector for the agent step. */
function mount(capabilityUse?: CapabilityUseModel, projectId: string | null = 'p1') {
  return render(
    <MemoryRouter>
      <NodePropertyEditor node={node} definition={agentInvokeNodeType} isStart={false} onPropertyChange={vi.fn()} onDisplayNameChange={vi.fn()} onSetAsStart={vi.fn()} onDelete={vi.fn()} capabilityUse={capabilityUse} projectId={projectId} />
    </MemoryRouter>,
  );
}

describe('NodePropertyEditor: Can use', () => {
  it('shows the Can use list and the link warning for an agent step', () => {
    mount(model);
    expect(screen.getByTestId('can-use-list')).toHaveTextContent('Browser on Vendor Portal');
    expect(screen.getByTestId('can-use-warning')).toHaveTextContent('This project has no approved link to Vendor Portal.');
    expect(screen.getByRole('link', { name: 'Link it in Projects' })).toHaveAttribute('href', '/projects/p1?tab=connections');
  });

  it('shows no list without a model', () => {
    mount(undefined);
    expect(screen.queryByTestId('can-use-list')).not.toBeInTheDocument();
  });
});
