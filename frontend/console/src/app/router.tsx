/**
 * File: router.tsx
 * The app's route table. RBAC route guards are declared here, once, rather than inline inside
 * each page -- a page component never has to know which permissions are needed to reach it.
 * Updated 2026-11-08 (build-user-docs): `/help` and `/help/:slug` (the user guide), open to any signed-in user.
 */
import { lazy, Suspense } from 'react';
import { createBrowserRouter, Navigate, type RouteObject } from 'react-router-dom';
import { AppShell } from './AppShell';
import { LoginPage } from '@/features/auth/LoginPage';
import { ForbiddenPage } from '@/features/auth/ForbiddenPage';
import { RunsPage } from '@/features/runs/RunsPage';
import { SharedItemsPage } from '@/features/projects/SharedItemsPage';
import { AssetsRedirect, QueuesRedirect } from '@/features/projects/LegacyRedirects';
import { RunDetailPage } from '@/features/runs/RunDetailPage';
import { ApprovalInboxPage } from '@/features/approvals/ApprovalInboxPage';
import { DashboardPage } from '@/features/dashboard/DashboardPage';
import { ProjectsPage } from '@/features/projects/ProjectsPage';
import { AccessPage } from '@/features/admin/AccessPage';
import { AccessHelpRedirect, AccessRedirect } from '@/features/admin/AccessRedirects';
import { ModelsPage } from '@/features/models/ModelsPage';
import { AgentHubPage } from '@/features/agent-hub/AgentHubPage';
import { ConnectionsPage } from '@/features/connections/ConnectionsPage';
import { AgentHubLegacyGate } from '@/features/connections/AgentHubLegacyGate';
import { HelpPage } from '@/features/help/HelpPage';
import { EnvironmentsPage } from '@/features/release/pages/EnvironmentsPage';
import { WorkflowReleasePage } from '@/features/release/pages/WorkflowReleasePage';
import { WorkflowStudioRoute } from '@/features/studio/pages/WorkflowStudioRoute';
import { ErrorBoundary } from '@/shared/ui/ErrorBoundary';
import { RouteGuard } from '@/features/auth/RouteGuard';
import { PERMISSIONS } from '@/features/auth/permissions';
import { TenantProvider } from '@/features/auth/TenantContext';

// The style guide is dev-only: the route is added only when `import.meta.env.DEV`, and the page is
// lazy-imported inside that branch so a production build neither routes to it nor bundles it.
const devRoutes: RouteObject[] = [];
if (import.meta.env.DEV) {
  const StyleGuidePage = lazy(() => import('./dev/StyleGuidePage').then((m) => ({ default: m.StyleGuidePage })));
  devRoutes.push({
    path: '/dev/ui',
    element: (
      <Suspense fallback={null}>
        <StyleGuidePage />
      </Suspense>
    ),
  });
}

// Guards read permission codes from `GET /api/v1/session/me` (UX only; the server re-checks every
// call). Projects, Queues, Assets and Personas keep open reads on the server, so their routes need
// only a signed-in user and their write buttons gate on their own `*.manage` code.

export const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  { path: '/forbidden', element: <ForbiddenPage /> },
  ...devRoutes,
  {
    path: '/',
    element: (
      <TenantProvider>
        <AppShell />
      </TenantProvider>
    ),
    children: [
      { index: true, element: <Navigate to="/dashboard" replace /> },
      {
        path: 'dashboard',
        element: (
          <RouteGuard permission={PERMISSIONS.runsView}>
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
          <RouteGuard permission={PERMISSIONS.workflowsView}>
            <ErrorBoundary title="Environments">
              <EnvironmentsPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        path: 'release/workflows/:workflowId',
        element: (
          <RouteGuard permission={PERMISSIONS.workflowsView}>
            <ErrorBoundary title="Workflow release">
              <WorkflowReleasePage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        // Open to any signed-in user: the Queues tab always was; RunsPage itself requires runs.view for the Runs tab.
        path: 'runs',
        element: (
          <RouteGuard>
            <RunsPage />
          </RouteGuard>
        ),
      },
      {
        path: 'runs/:runId',
        element: (
          <RouteGuard permission={PERMISSIONS.runsView}>
            <RunDetailPage />
          </RouteGuard>
        ),
      },
      {
        path: 'approvals',
        element: (
          <RouteGuard permission={PERMISSIONS.approvalsResolve}>
            <ApprovalInboxPage />
          </RouteGuard>
        ),
      },
      {
        path: 'projects',
        element: (
          <RouteGuard>
            <ProjectsPage />
          </RouteGuard>
        ),
      },
      {
        // Added 2026-11-15 (build-console-nav-consolidation): the "Shared" entry (tenant-wide assets and queues). A static path, so it
        // wins over `projects/:projectId`; the nav scope never reads `shared` as a project id.
        path: 'projects/shared',
        element: (
          <RouteGuard>
            <SharedItemsPage />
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
          <RouteGuard>
            <ProjectsPage />
          </RouteGuard>
        ),
      },
      {
        // Updated 2026-11-15 (build-console-nav-consolidation): Queues is a tab of Runs and assets live under Projects; the old paths redirect, keeping the scope.
        path: 'queues',
        element: <QueuesRedirect />,
      },
      {
        path: 'assets',
        element: <AssetsRedirect />,
      },
      {
        // Added 2026-11-08 (build-user-docs): the in-app user guide. Any signed-in user may read it, so the
        // guard names no permission; `/help/:slug` is one page, and `#section` deep-links within it.
        path: 'help',
        element: (
          <RouteGuard>
            <HelpPage />
          </RouteGuard>
        ),
      },
      {
        path: 'help/:slug',
        element: (
          <RouteGuard>
            <HelpPage />
          </RouteGuard>
        ),
      },
      {
        // Added 2026-12-02 (build-access-page): Configure > Access (People, Roles and permissions, Approval rule). Open to any signed-in user like Personas was; email, status and the change controls inside need personas.manage and the server re-checks.
        path: 'access',
        element: (
          <RouteGuard>
            <ErrorBoundary title="Access">
              <AccessPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      // Old links (Users, Personas and their help pages) redirect to Access.
      { path: 'users', element: <AccessRedirect /> },
      { path: 'personas', element: <AccessRedirect /> },
      { path: 'help/personas', element: <AccessHelpRedirect /> },
      { path: 'help/users', element: <AccessHelpRedirect /> },
      {
        // Added 2026-11-12 (build-llm-provider-settings): Configure > Models. Needs llm.settings.manage; the tenant-wide controls inside also need an Admin and show a read-only state on a 403.
        path: 'models',
        element: (
          <RouteGuard permission={PERMISSIONS.llmSettingsManage}>
            <ErrorBoundary title="Models">
              <ModelsPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        // Added 2026-11-13 (build-library-console): Build > Agent Hub (agents, tools, connectors, node types). Needs agents.view; each action inside gates on its own permission and the server re-checks.
        path: 'agent-hub',
        element: (
          <RouteGuard permission={PERMISSIONS.agentsView}>
            <ErrorBoundary title="Agent Hub">
              {/* Old connection/connector/email-intake links (tab=connectors, ?connection=, ...) redirect to /connections. */}
              <AgentHubLegacyGate>
                <AgentHubPage />
              </AgentHubLegacyGate>
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        // Added 2026-11-25 (build-setup-getting-started, owner decision): Configure > Connections (connections, Advanced: definitions and the catalog). Needs connectors.manage (tenant and project admins) or connectors.publish (approvers, read-only plus Approve); the server re-checks every call.
        path: 'connections',
        element: (
          <RouteGuard anyOf={[PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish]}>
            <ErrorBoundary title="Connections">
              <ConnectionsPage />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
      {
        // Added 2026-10-30: Agent Studio, merged into Console as "Workflow Studio" so Developers,
        // HITL approvers, and Ops all work in one platform. Opening needs the workflow-view permission;
        // saving, deleting and trigger changes need the workflow-author permission and gate themselves.
        path: 'workflow-studio',
        element: (
          <RouteGuard permission={PERMISSIONS.workflowsView}>
            <ErrorBoundary title="Workflow Studio">
              <WorkflowStudioRoute />
            </ErrorBoundary>
          </RouteGuard>
        ),
      },
    ],
  },
]);
