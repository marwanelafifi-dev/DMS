import { lazy, Suspense } from 'react';
import { BrowserRouter as Router, Routes, Route, Navigate, Outlet, Link } from 'react-router-dom';
import { ShieldAlert } from 'lucide-react';
import { AuthProvider, useAuth } from './hooks/useAuth';
import { usePageAccess } from './hooks/usePageAccess';
import type { PageAccessRoleFlags } from './utils/api';
import { Toaster } from 'sonner';

const MainLayout = lazy(() => import('./components/layout/MainLayout').then((module) => ({ default: module.MainLayout })));
const Dashboard = lazy(() => import('./components/pages/Dashboard').then((module) => ({ default: module.Dashboard })));
const IsoReadiness = lazy(() => import('./components/pages/IsoReadiness').then((module) => ({ default: module.IsoReadiness })));
const AuditRegister = lazy(() => import('./components/pages/AuditRegister').then((module) => ({ default: module.AuditRegister })));
const IsoWorkspace = lazy(() => import('./components/pages/IsoWorkspace').then((module) => ({ default: module.IsoWorkspace })));
const Iso27001Workspace = lazy(() => import('./components/pages/Iso27001Workspace').then((module) => ({ default: module.Iso27001Workspace })));
const Documents = lazy(() => import('./components/pages/Documents').then((module) => ({ default: module.Documents })));
const Settings = lazy(() => import('./components/pages/Settings').then((module) => ({ default: module.Settings })));
const Tasks = lazy(() => import('./components/pages/Tasks').then((module) => ({ default: module.Tasks })));
const HistoricalPcarPage = lazy(() => import('./components/pages/HistoricalPcarPage').then((module) => ({ default: module.HistoricalPcarPage })));
const Approvals = lazy(() => import('./components/pages/Approvals').then((module) => ({ default: module.Approvals })));
const Reminders = lazy(() => import('./components/pages/Reminders').then((module) => ({ default: module.Reminders })));
const ChangeRequests = lazy(() => import('./components/pages/ChangeRequests').then(m => ({default: m.ChangeRequests})));
const TaskReminderPolicy = lazy(() => import('./components/pages/TaskReminderPolicy').then((module) => ({ default: module.TaskReminderPolicy })));
const SendAnnouncement = lazy(() => import('./components/pages/SendAnnouncement').then((module) => ({ default: module.SendAnnouncement })));
const Search = lazy(() => import('./components/pages/Search').then((module) => ({ default: module.Search })));
const Login = lazy(() => import('./components/pages/Login').then((module) => ({ default: module.Login })));

function RouteLoading() {
  return (
    <div className="flex min-h-screen items-center justify-center bg-white dark:bg-slate-950" role="status" aria-label="Loading page">
      <div className="h-8 w-8 animate-spin rounded-full border-2 border-[#dbe2ec] border-t-[#2f6f9f]" />
    </div>
  );
}

function RequireAuth() {
  const { user, isLoading } = useAuth();

  if (isLoading) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-white dark:bg-slate-950">
        <div className="h-8 w-8 animate-spin rounded-full border-2 border-[#dbe2ec] border-t-[#3f8bca]" />
      </div>
    );
  }

  if (!user) return <Navigate to="/login" replace />;

  return <Outlet />;
}

// A user who never had access to a page simply never sees its Sidebar link —
// but nothing stopped them from typing/bookmarking the URL directly and having
// it silently render anyway. Bouncing them back to "/" isn't right either: it
// looks like the click just didn't work, with no explanation of why. This shows
// an explicit "you don't have permission" page instead, still inside the normal
// Sidebar/Navbar chrome (nested under MainLayout), so it reads as a deliberate
// block rather than a broken link or a stray redirect.
function AccessDeniedPage() {
  return (
    <div className="flex h-full min-h-[60vh] flex-col items-center justify-center gap-3 px-6 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-full bg-red-50 dark:bg-red-500/10">
        <ShieldAlert className="h-7 w-7 text-red-500" />
      </div>
      <h1 className="page-heading">Access Denied</h1>
      <p className="max-w-md text-sm text-[#718198] dark:text-slate-400">
        You don't have permission to view this page. If you believe this is a mistake, contact your administrator.
      </p>
      <Link to="/" className="mt-2 text-sm font-medium text-[#3f8bca] hover:underline">Back to Dashboard</Link>
    </div>
  );
}

function RequirePageAccess({ flag }: { flag: keyof PageAccessRoleFlags }) {
  const access = usePageAccess();

  if (access === null) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-white dark:bg-slate-950">
        <div className="h-8 w-8 animate-spin rounded-full border-2 border-[#dbe2ec] border-t-[#3f8bca]" />
      </div>
    );
  }

  if (flag === 'canViewDashboard' && !access.canViewDashboard && access.canApproveMajorChanges) return <Navigate to="/changes" replace />;
  if (!access[flag]) return <AccessDeniedPage />;

  return <Outlet />;
}

function App() {
  return (
    <Router>
      <AuthProvider>
        <Suspense fallback={<RouteLoading />}>
        <Routes>
          <Route path="/login" element={<Login />} />

          <Route element={<RequireAuth />}>
            {/* MainLayout (Sidebar + Navbar) is now a single shared parent
                route rendered once via <Outlet/> — it no longer unmounts and
                remounts on every navigation the way it did when each route
                below wrapped its own separate <MainLayout> instance. */}
            <Route element={<MainLayout />}>
              <Route path="/changes" element={<ChangeRequests />} />
              <Route path="/changes/:id" element={<ChangeRequests />} />
              <Route element={<RequirePageAccess flag="canViewDashboard" />}>
                <Route path="/" element={<Dashboard />} />
              </Route>
              <Route element={<RequirePageAccess flag="canViewIso9001Workspace" />}>
                <Route path="/iso-readiness" element={<IsoReadiness />} />
              </Route>
              <Route element={<RequirePageAccess flag="canViewIso27001Workspace" />}>
                <Route path="/iso27001-readiness" element={<Iso27001Workspace />} />
              </Route>

              {/* Internal tasks and auditor PCAR findings have separate registers. */}
              <Route element={<RequirePageAccess flag="canViewTasks" />}>
                <Route path="/tasks" element={<Tasks mode="tasks" />} />
              </Route>
              <Route element={<RequirePageAccess flag="canViewPcar" />}>
                <Route path="/pcars" element={<Tasks mode="pcar" />} />
                <Route element={<RequirePageAccess flag="canViewHistoricalPcars" />}>
                  <Route path="/tasks/history" element={<HistoricalPcarPage />} />
                </Route>
              </Route>
              <Route element={<RequirePageAccess flag="canViewIso9001Workspace" />}>
                <Route path="/iso-workspace" element={<IsoWorkspace />} />
              </Route>
              <Route element={<RequirePageAccess flag="canViewIso9001AuditPlan" />}>
                <Route path="/audits" element={<AuditRegister />} />
              </Route>

              {/* Documents */}
              <Route element={<RequirePageAccess flag="canViewDocumentLibrary" />}>
                <Route path="/documents" element={<Documents />} />
              </Route>

              {/* Approvals (sidebar label: C-Doc Workflow) */}
              <Route element={<RequirePageAccess flag="canViewApprovals" />}>
                <Route path="/approvals" element={<Approvals />} />
              </Route>

              {/* Reminders */}
              <Route element={<RequirePageAccess flag="canViewReminders" />}>
                <Route path="/reminders" element={<Reminders />} />
              </Route>
              <Route element={<RequirePageAccess flag="canManageTaskReminderPolicy" />}>
                <Route path="/reminders/policy" element={<TaskReminderPolicy />} />
              </Route>

              {/* Send Announcement — posting is Full Access/Quality by default,
                  but role-editable via the new CanSendAnnouncements flag */}
              <Route element={<RequirePageAccess flag="canSendAnnouncements" />}>
                <Route path="/send-announcement" element={<SendAnnouncement />} />
              </Route>

              {/* Search */}
              <Route path="/search" element={<Search />} />

              {/* Admin Panel */}
              <Route element={<RequirePageAccess flag="canViewAdminPanel" />}>
                <Route path="/admin/users" element={<Settings defaultTab="users" />} />
                <Route path="/admin/roles" element={<Settings defaultTab="roles" />} />
                <Route path="/admin/groups" element={<Settings defaultTab="groups" />} />
                <Route path="/admin/audit" element={<Settings defaultTab="audit" />} />
                <Route path="/admin/audit-programme" element={<Settings defaultTab="programme" />} />
                <Route path="/admin/settings" element={<Settings defaultTab="settings" />} />
                <Route path="/admin/notifications" element={<Settings defaultTab="notifications" />} />
                <Route path="/admin/company-data" element={<Settings defaultTab="company-data" />} />
                <Route path="/admin/database" element={<Settings defaultTab="database" />} />
                <Route path="/admin/api-keys" element={<Settings defaultTab="api-keys" />} />
              </Route>

              {/* Legacy settings URLs must retain the same Admin Panel guard. */}
              <Route element={<RequirePageAccess flag="canViewAdminPanel" />}>
                <Route path="/settings/*" element={<Settings />} />
              </Route>

              {/* 404 */}
              <Route path="*" element={<Navigate to="/" replace />} />
            </Route>
          </Route>
        </Routes>
        </Suspense>
      </AuthProvider>

      {/* Toast notifications */}
      <Toaster position="bottom-right" />
    </Router>
  );
}

export default App;
