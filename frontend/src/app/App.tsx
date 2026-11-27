import { lazy, Suspense, useState } from "react";
import { createBrowserRouter, Navigate, RouterProvider } from "react-router";
import { Providers, createQueryClient } from "./providers";
import { RequireAuth } from "@/features/auth/auth";
import { LoginPage } from "@/features/auth/LoginPage";
import { AppShell } from "@/components/layout/AppShell";

const OverviewPage = lazy(() => import("@/features/overview/OverviewPage"));
const LivePage = lazy(() => import("@/features/live/LivePage"));
const OrdersPage = lazy(() => import("@/features/orders/OrdersPage"));
const DriversPage = lazy(() => import("@/features/drivers/DriversPage"));
const VehiclesPage = lazy(() => import("@/features/vehicles/VehiclesPage"));
const DispatchBoardPage = lazy(() => import("@/features/dispatch/DispatchBoardPage"));
const AnalyticsPage = lazy(() => import("@/features/analytics/AnalyticsPage"));
const AuditPage = lazy(() => import("@/features/audit/AuditPage"));
const SettingsPage = lazy(() => import("@/features/settings/SettingsPage"));

const page = (el: React.ReactNode) => <Suspense fallback={<div className="p-8 text-sm text-muted">Loading…</div>}>{el}</Suspense>;

export const routes = [
  { path: "/login", element: <LoginPage /> },
  {
    path: "/",
    element: <RequireAuth><AppShell /></RequireAuth>,
    children: [
      { index: true, element: page(<OverviewPage />) },
      { path: "live", element: page(<LivePage />) },
      { path: "orders", element: page(<OrdersPage />) },
      { path: "drivers", element: page(<DriversPage />) },
      { path: "vehicles", element: page(<VehiclesPage />) },
      { path: "dispatch", element: page(<DispatchBoardPage />) },
      { path: "analytics", element: page(<AnalyticsPage />) },
      { path: "audit", element: page(<AuditPage />) },
      { path: "settings", element: page(<SettingsPage />) },
      { path: "*", element: <Navigate to="/" replace /> },
    ],
  },
];

export function App() {
  const [client] = useState(createQueryClient);
  const [router] = useState(() => createBrowserRouter(routes));
  return (
    <Providers client={client}>
      <RouterProvider router={router} />
    </Providers>
  );
}
