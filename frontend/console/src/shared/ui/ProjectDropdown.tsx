/**
 * File: ProjectDropdown.tsx
 * The project selector shared by Workflow Studio's toolbar, the Projects page and the standalone
 * Dashboard, Queues and Assets pages. It is a plain select with an explicit "All projects" option.
 * By default it reads and writes the URL scope (`useProjectScope`); the Projects page passes its own
 * `value`/`onChange` because its scope is the `/projects/:projectId` path.
 *
 * Updated 2026-11-11 (build-project-scoping): the selection moved from React state and `localStorage`
 * to the URL, and "No project selected" became "All projects".
 * Updated 2026-11-18: the select keeps a readable minimum width, so a crowded toolbar cannot squeeze it to an empty box.
 */
import { useProjects } from '@/shared/hooks/useProjects';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { IconProjects } from './icons';

/** Props for {@link ProjectDropdown}; both are optional and must be given together. */
export interface ProjectDropdownProps {
  /** The controlled project id ('' or null = All projects). Omit to use the URL scope. */
  value?: string | null;
  /** Called with the chosen project id, or null for "All projects". Omit to write the URL scope. */
  onChange?: (projectId: string | null) => void;
}

/**
 * The "current project" selector.
 * @param props Optional controlled value and change handler.
 * @remarks
 * Steps:
 * 1. Load the tenant's projects with `useProjects` (which refetches on a tenant change).
 * 2. Render nothing while loading or when there are no projects.
 * 3. Otherwise render a labelled select: "All projects" first, then each project; a change goes to `onChange` or the URL.
 */
export function ProjectDropdown({ value, onChange }: ProjectDropdownProps = {}) {
  const { projects, isLoading } = useProjects();
  const scope = useProjectScope();
  const current = onChange ? (value ?? null) : scope.projectId;
  const change = onChange ?? scope.setProjectId;

  if (isLoading || projects.length === 0) {
    return null;
  }

  return (
    <label className="flex flex-shrink-0 items-center gap-1.5 text-sm">
      <IconProjects size={16} className="text-ink-muted" aria-hidden="true" />
      <span className="sr-only">Current project</span>
      <select className="field-input min-w-[10rem] max-w-[16rem] py-1 text-sm" value={current ?? ''} onChange={(e) => change(e.target.value || null)}>
        <option value="">All projects</option>
        {projects.map((p) => (
          <option key={p.projectId} value={p.projectId}>
            {p.name}
          </option>
        ))}
      </select>
    </label>
  );
}
