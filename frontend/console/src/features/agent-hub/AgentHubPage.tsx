/**
 * File: AgentHubPage.tsx
 * Updated 2026-12-03 (build-agents-as-tools 17.1b-2): a tenant administrator also sees a Settings tab (AgentSettingsTab: how deep agents may call each other); New agent can carry a kind (`?kind=`) to the editor.
 * Updated 2026-11-25 (build-setup-getting-started): Connections moved to Configure > Connections (`/connections`); the Connectors tab, the open-connection page and the Add connection button are gone from here, and old links redirect (see `AgentHubLegacyGate`). Four tabs remain: Agents, Templates, Tools, Node types.
 * Added 2026-11-13 (build-library-console). Build > Agent Hub: where agents, tools, connectors and node types
 * live. Four tabs held in the URL (`?tab=agents|tools|connectors|node-types`); opening an agent, a tool or a connector
 * puts its id in the URL too (`?agent=`, `?tool=` or `?connector=`), so it can be linked to and survives a reload.
 * Updated 2026-11-25 (polish part 3): the hub tabs sit in the header band's tabs slot, and the ACTIVE tab's primary action (New agent, New tool,
 * Add connection) is in the band's top-right actions beside the project picker; the per-tab purpose lines are gone (one purpose line in the band).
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
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { ProjectDropdown } from '@/shared/ui/ProjectDropdown';
import { Button, PageHeader, Tabs, type TabDef } from '@/shared/ui';
import { IconPlus } from '@/shared/ui/icons';
import { useAgentHubAccess } from './useAgentHubAccess';
import { AgentEditor } from './AgentEditor';
import { AgentSettingsTab } from './AgentSettingsTab';
import { AgentsTab } from './AgentsTab';
import { NodeTypesTab } from './NodeTypesTab';
import { TemplatesTab } from './templates/TemplatesTab';
import { ToolEditor } from './ToolEditor';
import { ToolsTab } from './ToolsTab';
import { useProjectScope } from '@/features/projects/useProjectScope';

const TABS: TabDef[] = [
  { id: 'agents', label: 'Agents' },
  { id: 'templates', label: 'Templates' },
  { id: 'tools', label: 'Tools' },
  { id: 'node-types', label: 'Node types' },
];

/** The tenant administrator's extra tab (agent settings); the server re-checks every call it makes. */
const SETTINGS_TAB: TabDef = { id: 'settings', label: 'Settings' };

/**
 * The Agent Hub page.
 * @returns The header and the four tabs, or just the agent or tool editor page while one is open.
 * @remarks
 * Steps:
 * 1. Read the project scope from the URL; the Agents and Tools lists honour it ("All projects" when unset).
 * 2. Render the tabs from `?tab=`. On Agents, show the editor when `?agent=` is set, else the list; likewise `?tool=` on Tools.
 * 3. Opening an item sets its parameter (replacing history); Back removes it.
 */
export function AgentHubPage() {
  const { projectId } = useProjectScope();
  const { canCreateAgent, canCreateTool, isTenantAdmin } = useAgentHubAccess();
  const tabs = isTenantAdmin ? [...TABS, SETTINGS_TAB] : TABS;
  const [creating, setCreating] = useState<'agent' | 'tool' | null>(null);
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

  /** Opens an agent in the editor; a brand-new agent also carries the kind chosen for it (`kind`), which the editor saves with the first draft. */
  function openAgent(id: string, kind?: string) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        next.set('agent', id);
        if (kind) next.set('kind', kind);
        else next.delete('kind');
        return next;
      },
      { replace: false },
    );
  }

  const agentId = params.get('agent');
  const toolId = params.get('tool');
  const agentOpen = Boolean(agentId) && (params.get('tab') ?? 'agents') === 'agents';

  const toolOpen = Boolean(toolId) && params.get('tab') === 'tools';

  // An open agent is a page of its own: the editor brings its own breadcrumb and header, so nothing of the hub chrome is drawn.
  if (agentOpen && agentId) return <AgentEditor agentId={agentId} onBack={() => setParam('agent', null)} />;

  // An open tool is a page of its own too (same layout): the editor brings its breadcrumb and header.
  if (toolOpen && toolId) return <ToolEditor toolId={toolId} onBack={() => setParam('tool', null)} />;

  const activeTab = tabs.some((t) => t.id === params.get('tab')) ? (params.get('tab') as string) : 'agents';

  return (
    <div className="flex flex-col">
      <PageHeader
        help="agent-hub"
        title="Agent Hub"
        subtitle="The agents, tools and node types your workflows are built from."
        actions={
          <>
            <ProjectDropdown />
            {activeTab === 'agents' && canCreateAgent && (
              <Button variant="primary" onClick={() => setCreating('agent')}>
                <IconPlus size={16} />
                New agent
              </Button>
            )}
            {activeTab === 'tools' && canCreateTool && (
              <Button variant="primary" onClick={() => setCreating('tool')}>
                <IconPlus size={16} />
                New tool
              </Button>
            )}
          </>
        }
        tabs={<Tabs label="Agent Hub sections" tabs={tabs} urlParam="tab" />}
      />
      <div role="tabpanel" aria-label={tabs.find((t) => t.id === activeTab)?.label}>
        {activeTab === 'agents' && <AgentsTab projectId={projectId} onOpen={(id, kind) => openAgent(id, kind)} creating={creating === 'agent'} onCreatingChange={(v) => setCreating(v ? 'agent' : null)} />}
        {activeTab === 'templates' && <TemplatesTab />}
        {activeTab === 'tools' && <ToolsTab projectId={projectId} onOpen={(id) => setParam('tool', id)} creating={creating === 'tool'} onCreatingChange={(v) => setCreating(v ? 'tool' : null)} />}
        {activeTab === 'node-types' && <NodeTypesTab />}
        {activeTab === 'settings' && <AgentSettingsTab />}
      </div>
    </div>
  );
}
