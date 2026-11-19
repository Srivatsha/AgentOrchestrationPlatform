// File: BrowserSimulationNotes.test.tsx
// Added 2026-11-19 (build-browser-engine). Proves Studio says plainly that a dry run uses a fake browser: the simulation
// result carries a note about browser tools, and the tool pin picker says so for a pinned Published browser tool (and says
// nothing for an ordinary tool).

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { fakeToolClient, TOOL_ID, TOOL_SUMMARY, TOOL_V1, toolVersion } from '@/shared/test/agentHubFixtures';
import { TOOL_ID_KEY, TOOL_VERSION_ID_KEY, toolRunNodeType } from '../domain/nodeTypes/toolRunNodeType';
import type { SimulationResult } from '../domain/simulation/IGraphSimulator';
import type { GraphNode } from '../domain/types';
import { ToolPinPicker } from './PropertyEditor/ToolPinPicker';
import { SimulationPanel } from './SimulationPanel/SimulationPanel';

const RESULT: SimulationResult = { steps: [], haltedReason: 'reached-terminal' } as unknown as SimulationResult;

/** A tool.run node pinned to the sample tool and version. */
function node(): GraphNode {
  return { nodeId: 'n1', type: toolRunNodeType.typeId, label: 'Step', properties: { [TOOL_ID_KEY]: TOOL_ID, [TOOL_VERSION_ID_KEY]: TOOL_V1 } } as unknown as GraphNode;
}

describe('Studio: fake browser in dry runs', () => {
  it('notes that browser tools use a fake browser once a simulation has run', () => {
    render(<SimulationPanel result={RESULT} onRun={vi.fn()} />);
    expect(screen.getByTestId('simulation-browser-note')).toHaveTextContent(/fake browser.*no real browser starts/);
  });

  it('shows no browser note before a simulation has run', () => {
    render(<SimulationPanel result={null} onRun={vi.fn()} />);
    expect(screen.queryByTestId('simulation-browser-note')).not.toBeInTheDocument();
  });

  it('says a pinned browser tool uses a fake browser in a dry run', async () => {
    const client = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [toolVersion({ toolVersionId: TOOL_V1, connectorType: 'BrowserAutomation' })] }) });
    render(<ToolPinPicker node={node()} toolCatalog={client} onPropertyChange={vi.fn()} />);
    expect(await screen.findByTestId('tool-browser-note')).toHaveTextContent(/fake browser/);
  });

  it('says nothing about a browser for an ordinary tool', async () => {
    const client = fakeToolClient({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [toolVersion({ toolVersionId: TOOL_V1, connectorType: 'HttpApi' })] }) });
    render(<ToolPinPicker node={node()} toolCatalog={client} onPropertyChange={vi.fn()} />);
    await screen.findByTestId('tool-side-effect');
    expect(screen.queryByTestId('tool-browser-note')).not.toBeInTheDocument();
  });
});
