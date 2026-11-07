/**
 * File: router.tsx
 * The app's route table. RBAC route guards are declared here, once, rather than inline inside
 * each page -- a page component never has to know which roles are allowed to reach it.
 */
import { createBrowserRouter, Navigate } from 'react-router-dom';
import { AppShell } from './components/AppShell';
import { LoginPage } from './pages/LoginPage';
import { ForbiddenPage } from './pages/ForbiddenPage';
import { RunListPage } from './pages/RunListPage';
import { RunDetailPage } from './pages/RunDetailPage';
import { ApprovalInboxPage } from './pages/ApprovalInboxPage';
import { DashboardPage } from './pages/DashboardPage';
import { ProjectsPage } from './pages/ProjectsPage';
import { QueuesPage } from './pages/QueuesPage';
import { AssetsPage } from './pages/AssetsPage';
import { PersonasPage } from './pages/PersonasPage';
import { EnvironmentsPage } from './release/pages/EnvironmentsPage';
import { WorkflowReleasePage } from './release/pages/WorkflowReleasePage';
import { WorkflowStudioPage } from './studio/pages/WorkflowStudioPage';
import { ErrorBoundary } from './components/ErrorBoundary';
import { RouteGuard } from './auth/RouteGuard';
import { TenantProvider } from './auth/TenantContext';
import { SelectedProjectProvider } from './projects/ProjectContext';

// Added 2026-10-29 (Tier 5): the four new orchestrator-console modules (Projects/Queues/Assets/
// Personas) are gated identically to Runs -- any authenticated role may reach the route and view
// its list, since the real authorization gate is server-side (each chunk's own IPermissionChecker
// call), not this client-side route guard, which is UX-only per this app's own established
// principle (see §1's "re-checked server-side on every call" note, carried into every one of
// these new modules' own controllers).
const ANY_AUTHENTICATED_ROLE: Array<'Operator' | 'Viewer' | 'Approver' | 'Admin'> = ['Operator', 'Viewer', 'Approver', 'Admin'];

export const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  { path: '/forbidden', element: <ForbiddenPage /> },
  {
    path: '/',
    element: (
      <TenantProvider>
        <SelectedProjectProvider>
          <AppShell />
        </SelectedProjectProvider>
      </TenantProvider>
    ),
    children: [
      { index: true, element: <Navigate to="/dashboard" replace /> },
      {
        path: 'dashboard',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <DashboardPage />
          </RouteGuard>
        ),
      },
      {
        // Release console (build-release-console): what is live per environment, and one workflow's
        // live config / versions / promotions / triggers (tab held in the URL). Read access matches
        // the other modules; promote/rollback are re-checked by the Registry server-side.
        path: 'release/environments',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <ErrorBoundary title="Environments">
              <EnvironmentsPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        path: 'release/workflows/:workflowId',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <ErrorBoundary title="Workflow release">
              <WorkflowReleasePage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        path: 'runs',
        element: (
          <RouteGuard roles={['Operator', 'Viewer', 'Approver']}>
            <RunListPage />
          </RouteGuard>
        ),
      },
      {
        path: 'runs/:runId',
        element: (
          <RouteGuard roles={['Operator', 'Viewer', 'Approver']}>
            <RunDetailPage />
          </RouteGuard>
        ),
      },
      {
        path: 'approvals',
        element: (
          <RouteGuard roles={['Approver']}>
            <ApprovalInboxPage />
          </RouteGuard>
        ),
      },
      {
        path: 'projects',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <ProjectsPage />
          </RouteGuard>
        ),
      },
      {
        // Added 2026-10-30 (flat project scoping), redesigned same day per user feedback: a
        // direct link to one project - ProjectsPage itself handles both this and the bare
        // `/projects` path (see that file's own header), picking the first project when no id is
        // given in the URL.
        path: 'projects/:projectId',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <ProjectsPage />
          </RouteGuard>
        ),
      },
      {
        path: 'queues',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <QueuesPage />
          </RouteGuard>
        ),
      },
      {
        path: 'assets',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <AssetsPage />
          </RouteGuard>
        ),
      },
      {
        path: 'personas',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <PersonasPage />
          </RouteGuard>
        ),
      },
      {
        // Added 2026-10-30: Agent Studio, merged into Console as "Workflow Studio" so Developers,
        // HITL approvers, and Ops all work in one platform. Gated the same way as the other new
        // modules -- the real authorization boundary is server-side (Workflow Registry's own
        // tenant resolution on save-draft), not this client-side route guard.
        path: 'workflow-studio',
        element: (
          <RouteGuard roles={ANY_AUTHENTICATED_ROLE}>
            <ErrorBoundary title="Workflow Studio">
              <WorkflowStudioPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
    ],
  },
]);
