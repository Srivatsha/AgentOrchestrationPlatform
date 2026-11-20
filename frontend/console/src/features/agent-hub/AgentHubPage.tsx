/**
 * File: AgentHubPage.tsx
 * Added 2026-11-13 (build-library-console). Build > Agent Hub: where agents, tools, connectors and node types
 * live. Four tabs held in the URL (`?tab=agents|tools|connectors|node-types`); opening an agent, a tool or a connector
 * puts its id in the URL too (`?agent=`, `?tool=` or `?connector=`), so it can be linked to and survives a reload.
 * Updated 2026-11-20 (owner redesign): an open agent is its own page. While `?agent=` is set on the Agents tab the page renders ONLY the
 * agent editor (breadcrumb, header, section tabs): no page header and no hub tabs above it. The bounded-height plumbing that existed for
 * the editor's action bar is gone; the page scrolls normally. The hub tabs are underline tabs on a rule under the page header.
 * Updated 2026-11-20 (build-console-polish part 2a): an open tool is its own page as well (`?tool=` on the Tools tab), with the shared detail layout.
 * Updated 2026-11-20 (part 2a): an open connection (`?tab=connectors&section=connections&connection=`) is its own page as well.
 * Updated 2026-11-19 (build-starter-agents): a Templates tab (after Agents) shows the shipped agent templates and the Use template flow.
 * Updated 2026-11-18 (build-connector-framework): the Connectors tab is `ConnectorsHub`: the built-in catalog plus tenant
 * connector definitions and connections (`?section=definitions|connections`, with `?definition=` and `?connection=`).
 * Updated 2026-11-14 (build-connector-operations-catalog): the Connectors tab opens a connector's operations catalog
 * and the Node types tab shows the server's node type reference. Agents and tools
 * are editable by those with the matching permissions; Connectors and Node types are read-only views. The route
 * needs `agents.view`. There is deliberately no tab for knowledge bundles or anything else with no runtime, and
 * no sharing control: sharing agents across projects is a later chunk (build-agent-sharing).
 */
import { useSearchParams } from 'react-router-dom';
import { ProjectDropdown } from '@/shared/ui/ProjectDropdown';
import { PageHeader, Tabs, type TabDef } from '@/shared/ui';
import { AgentEditor } from './AgentEditor';
import { AgentsTab } from './AgentsTab';
import { ConnectorsHub } from './connectors/ConnectorsHub';
import { NodeTypesTab } from './NodeTypesTab';
import { TemplatesTab } from './templates/TemplatesTab';
import { ConnectionDetail } from './connectors/ConnectionDetail';
import { ToolEditor } from './ToolEditor';
import { ToolsTab } from './ToolsTab';
import { useProjectScope } from '@/features/projects/useProjectScope';

const TABS: TabDef[] = [
  { id: 'agents', label: 'Agents' },
  { id: 'templates', label: 'Templates' },
  { id: 'tools', label: 'Tools' },
  { id: 'connectors', label: 'Connectors' },
  { id: 'node-types', label: 'Node types' },
];

/**
 * The Agent Hub page.
 * @returns The header and the five tabs, or just the agent or tool editor page while one is open.
 * @remarks
 * Steps:
 * 1. Read the project scope from the URL; the Agents and Tools lists honour it ("All projects" when unset).
 * 2. Render the tabs from `?tab=`. On Agents, show the editor when `?agent=` is set, else the list; likewise `?tool=` on Tools.
 * 3. Opening an item sets its parameter (replacing history); Back removes it.
 */
export function AgentHubPage() {
  const { projectId } = useProjectScope();
  const [params, setParams] = useSearchParams();

  /** Sets or clears one URL parameter, keeping the others (tab, project). */
  function setParam(name: string, value: string | null) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (value) next.set(name, value);
        else next.delete(name);
        return next;
      },
      { replace: false },
    );
  }

  const agentId = params.get('agent');
  const toolId = params.get('tool');
  const agentOpen = Boolean(agentId) && (params.get('tab') ?? 'agents') === 'agents';

  const toolOpen = Boolean(toolId) && params.get('tab') === 'tools';

  const connectionId = params.get('connection');
  const connectionOpen = Boolean(connectionId) && params.get('tab') === 'connectors' && params.get('section') === 'connections';

  // An open agent is a page of its own: the editor brings its own breadcrumb and header, so nothing of the hub chrome is drawn.
  if (agentOpen && agentId) return <AgentEditor agentId={agentId} onBack={() => setParam('agent', null)} />;

  // An open tool is a page of its own too (same layout): the editor brings its breadcrumb and header.
  if (toolOpen && toolId) return <ToolEditor toolId={toolId} onBack={() => setParam('tool', null)} />;

  // An open connection is a page of its own too: ConnectionDetail brings its breadcrumb and header.
  if (connectionOpen && connectionId) return <ConnectionDetail connectionId={connectionId} onBack={() => setParam('connection', null)} />;

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="agent-hub"
        title="Agent Hub"
        subtitle="The agents, tools, connectors and node types your workflows are built from."
        actions={<ProjectDropdown />}
      />
      <Tabs label="Agent Hub sections" tabs={TABS} urlParam="tab">
        {(active) => (
          <>
            {active === 'agents' && <AgentsTab projectId={projectId} onOpen={(id) => setParam('agent', id)} />}
            {active === 'templates' && <TemplatesTab />}
            {active === 'tools' &&
              <ToolsTab projectId={projectId} onOpen={(id) => setParam('tool', id)} />}
            {active === 'connectors' && <ConnectorsHub />}
            {active === 'node-types' && <NodeTypesTab />}
          </>
        )}
      </Tabs>
    </div>
  );
}
