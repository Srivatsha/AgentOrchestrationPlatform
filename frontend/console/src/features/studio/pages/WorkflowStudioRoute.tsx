/**
 * File: WorkflowStudioRoute.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). What `/workflow-studio` opens: the workflow list when no workflow is
 * named, the canvas page when `?workflowId=` is present (so every existing deep link, such as "Open in Studio", still lands on
 * the canvas, and the nav entry now lands on the list).
 */
import { useSearchParams } from 'react-router-dom';
import { WorkflowStudioListPage } from './WorkflowStudioListPage';
import { WorkflowStudioPage } from './WorkflowStudioPage';

/**
 * Chooses the list or the canvas.
 * @returns The list page, or the canvas page when the URL carries a workflow id.
 */
export function WorkflowStudioRoute() {
  const [searchParams] = useSearchParams();
  return searchParams.get('workflowId') ? <WorkflowStudioPage /> : <WorkflowStudioListPage />;
}
