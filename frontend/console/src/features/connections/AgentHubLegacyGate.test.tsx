/**
 * File: AgentHubLegacyGate.test.tsx
 * Added 2026-11-25 (build-setup-getting-started). The old Agent Hub connection, connector, definition and email-intake URLs redirect to
 * `/connections`, keeping the project scope and every other parameter; Agent Hub URLs that are not about connections are left alone.
 */
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { AgentHubLegacyGate, legacyConnectionsTarget } from './AgentHubLegacyGate';

describe('legacyConnectionsTarget', () => {
  it.each([
    ['?tab=connectors&section=connections&connection=c1&ctab=intake&projectId=p1', '/connections?connection=c1&ctab=intake&projectId=p1'],
    ['?tab=connectors&section=connections&add=1', '/connections?add=1'],
    ['?tab=connectors&section=connections', '/connections'],
    ['?section=connections&connection=c1', '/connections?connection=c1'],
    ['?tab=connectors&section=definitions&definition=d1', '/connections?definition=d1&tab=advanced&section=definitions'],
    ['?tab=connectors&section=definitions', '/connections?tab=advanced&section=definitions'],
    ['?tab=connectors', '/connections?tab=advanced&section=catalog'],
    ['?tab=connectors&connector=BrowserAutomation&cat=Element', '/connections?connector=BrowserAutomation&cat=Element&tab=advanced&section=catalog'],
    ['?tab=connectors&projectId=p1', '/connections?projectId=p1&tab=advanced&section=catalog'],
  ])('%s goes to %s', (search, expected) => {
    expect(legacyConnectionsTarget(search)).toBe(expected);
  });

  it.each(['', '?tab=agents', '?tab=tools&tool=t1', '?tab=agents&agent=a1&projectId=p1', '?tab=node-types&cat=control'])('leaves %s alone', (search) => {
    expect(legacyConnectionsTarget(search)).toBeNull();
  });
});

/** Shows the location the router ended on. */
function Where() {
  const loc = useLocation();
  return <p data-testid="where">{loc.pathname + loc.search}</p>;
}

describe('AgentHubLegacyGate', () => {
  it('redirects an old connection link, keeping the project scope', () => {
    render(
      <MemoryRouter initialEntries={['/agent-hub?tab=connectors&section=connections&connection=c1&projectId=p1']}>
        <Routes>
          <Route path="/agent-hub" element={<AgentHubLegacyGate><p>Agent Hub</p></AgentHubLegacyGate>} />
          <Route path="/connections" element={<Where />} />
        </Routes>
      </MemoryRouter>,
    );
    expect(screen.getByTestId('where')).toHaveTextContent('/connections?connection=c1&projectId=p1');
  });

  it('renders the Agent Hub for its own links', () => {
    render(
      <MemoryRouter initialEntries={['/agent-hub?tab=tools']}>
        <AgentHubLegacyGate>
          <p>Agent Hub</p>
        </AgentHubLegacyGate>
      </MemoryRouter>,
    );
    expect(screen.getByText('Agent Hub')).toBeInTheDocument();
  });
});
