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
import { RouteGuard } from './auth/RouteGuard';
import { TenantProvider } from './auth/TenantContext';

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
      { index: true, element: <Navigate to="/runs" replace /> },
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
    ],
  },
]);
