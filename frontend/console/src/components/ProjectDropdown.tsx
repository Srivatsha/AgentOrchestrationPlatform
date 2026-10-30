/**
 * File: ProjectDropdown.tsx
 * Added 2026-10-30 (flat project scoping), per the user's own request: "Project dropdown can be
 * top right and can be used in the studio." Reads/writes the single app-wide
 * `SelectedProjectContext` (ProjectContext.tsx) - selecting here is exactly the same action as
 * clicking a project in Workflow Studio's own left pane (or a project card on the Projects page).
 * Deliberately not wired into Approvals (see ProjectContext.tsx's own header for why) - this
 * component is rendered once, in AppShell's header, not duplicated per-page.
 *
 * Updated 2026-10-30: per the user's own follow-up ("Top right project dropdown is needed only in
 * places"), it now renders only on the routes where a current project is actually meaningful -
 * Workflow Studio and the Projects pages - rather than cluttering every page in the app (Dashboard,
 * Runs, Approvals, Personas have no use for it).
 */
import { useLocation } from 'react-router-dom';
import { useProjects } from '../hooks/useProjects';
import { useSelectedProject } from '../projects/ProjectContext';
import { IconProjects } from './icons';

const ROUTES_WHERE_RELEVANT = ['/workflow-studio', '/projects'];

/** The top-right "current project" selector. Renders nothing outside the routes it's relevant to, or while the project list is still loading or empty. */
export function ProjectDropdown() {
  const { pathname } = useLocation();
  const { projects, isLoading } = useProjects();
  const { selectedProjectId, setSelectedProjectId } = useSelectedProject();

  const isRelevantRoute = ROUTES_WHERE_RELEVANT.some((prefix) => pathname.startsWith(prefix));
  if (!isRelevantRoute || isLoading || projects.length === 0) {
    return null;
  }

  return (
    <label className="flex items-center gap-1.5 text-sm">
      <IconProjects size={16} className="text-ink-muted" aria-hidden="true" />
      <span className="sr-only">Current project</span>
      <select
        className="field-input py-1 text-sm"
        value={selectedProjectId ?? ''}
        onChange={(e) => setSelectedProjectId(e.target.value || null)}
      >
        <option value="">No project selected</option>
        {projects.map((p) => (
          <option key={p.projectId} value={p.projectId}>
            {p.name}
          </option>
        ))}
      </select>
    </label>
  );
}
