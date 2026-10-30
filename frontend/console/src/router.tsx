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
import { RouteGuard } from './auth/RouteGuard';
import { TenantProvider } from './auth/TenantContext';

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
        <AppShell />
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
    ],
  },
]);
