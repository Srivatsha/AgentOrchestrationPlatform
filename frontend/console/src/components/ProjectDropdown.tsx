/**
 * File: ProjectDropdown.tsx
 * Added 2026-10-30 (flat project scoping), per the user's own request: "Project dropdown can be
 * top right and can be used in the studio." Reads/writes the single app-wide
 * `SelectedProjectContext` (ProjectContext.tsx) - selecting here is exactly the same action as
 * clicking a project in Workflow Studio's own left pane (or a project card on the Projects page).
 * Deliberately not wired into Approvals (see ProjectContext.tsx's own header for why).
 *
 * Updated 2026-10-30: per the user's own follow-up ("Top right project dropdown is needed only in
 * places"), it now renders only on the routes where a current project is actually meaningful -
 * Workflow Studio and the Projects pages - rather than cluttering every page in the app (Dashboard,
 * Runs, Approvals, Personas have no use for it).
 *
 * Updated 2026-11-11 (build-tenant-switcher), per the owner: it no longer lives in the application header. The two
 * pages that use it (Workflow Studio's toolbar and the Projects page header actions) render it themselves, so the
 * route check is gone and the pages' tenant-keyed remount discards its list on a tenant switch.
 */
import { useProjects } from '../hooks/useProjects';
import { useSelectedProject } from '../projects/ProjectContext';
import { IconProjects } from './icons';

/**
 * The "current project" selector, rendered by the pages that use it.
 * @remarks
 * Steps:
 * 1. Load the tenant's projects with `useProjects` (which refetches on a tenant change).
 * 2. Render nothing while loading or when there are no projects.
 * 3. Otherwise render a labelled select bound to the shared selected-project state.
 */
export function ProjectDropdown() {
  const { projects, isLoading } = useProjects();
  const { selectedProjectId, setSelectedProjectId } = useSelectedProject();

  if (isLoading || projects.length === 0) {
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
