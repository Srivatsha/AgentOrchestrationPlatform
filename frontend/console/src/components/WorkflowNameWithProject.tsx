/**
 * File: WorkflowNameWithProject.tsx
 * The one place that shows a workflow's project beside its name. Workflow names are unique only inside
 * a project, so the same name can appear in two projects and any cross-project list must say which
 * one is meant. Also exports `workflowOptionLabel` for places that can only show plain text
 * (a `<select>` option). A missing project name renders nothing extra and is never invented.
 */
import type { ReactNode } from 'react';

/** Props of `WorkflowNameWithProject`. */
export interface WorkflowNameWithProjectProps {
  /** The workflow's name (or an already-composed label such as "Claims v3"); may be a link element. */
  name: ReactNode;
  /** The project's display name; null, undefined or empty means none is known or reachable. */
  projectName?: string | null;
  /** Set when the surrounding page is already filtered to one project, so the project is dropped. */
  hideProject?: boolean;
}

/**
 * Renders the workflow name followed by the project in subtle secondary text.
 * @param props The name, the project name and whether to hide the project.
 * @returns The name, plus a muted "Project: X" suffix when a project name is known.
 * @remarks
 * Steps:
 * 1. Render the name as given, so callers keep their own link or emphasis.
 * 2. When a non-empty project name exists and is not hidden, add it as muted text with a screen-reader prefix.
 */
export function WorkflowNameWithProject({ name, projectName, hideProject = false }: WorkflowNameWithProjectProps) {
  const showProject = !hideProject && !!projectName;
  return (
    <span className="inline-flex flex-wrap items-baseline gap-x-2">
      <span>{name}</span>
      {showProject && (
        <span className="text-xs text-ink-muted" data-testid="workflow-project">
          <span className="sr-only">Project: </span>
          <span aria-hidden="true">in </span>
          {projectName}
        </span>
      )}
    </span>
  );
}

/**
 * Plain-text form for `<option>` elements, which cannot hold markup.
 * @param name The workflow name.
 * @param projectName The project's display name, if known.
 * @returns "Name (Project)" or just "Name".
 */
export function workflowOptionLabel(name: string, projectName?: string | null): string {
  return projectName ? `${name} (${projectName})` : name;
}
