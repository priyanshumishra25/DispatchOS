import { describe, expect, it, afterEach } from "vitest";
import { screen } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import OverviewPage from "@/features/overview/OverviewPage";
import { ConnectionIndicator } from "@/components/layout/TopBar";
import { operations } from "@/features/operations/store";
import { renderWithProviders } from "./render";
import { driver, order, server } from "./server";

type Internals = { applySnapshot(s: unknown): void; set(p: unknown): void };
const internals = operations as unknown as Internals;

afterEach(() => operations.stop());

describe("Operations dashboard", () => {
  it("derives live KPIs from the real-time store and analytics from the API", async () => {
    server.use(
      http.get("*/api/v1/analytics/overview", () => HttpResponse.json({ asOf: "", windowHours: 24, activeDeliveries: 0, pendingOrders: 0, deliveriesAtRisk: 0, availableDrivers: 0, onDutyDrivers: 0, totalDrivers: 0, deliveredInWindow: 42, failedInWindow: 3, onTimeRate: 0.925, averageFulfilmentMinutes: 31.4, openAlerts: 0, criticalAlerts: 0 })),
      http.get("*/api/v1/analytics/trends", () => HttpResponse.json({ from: "", to: "", bucket: "hour", timeZone: "Australia/Sydney", points: [] })),
    );
    internals.applySnapshot({
      sequence: 1, serverTime: "", openAlerts: [], simulation: null,
      orders: [order({ id: "a", status: "InTransit", assignedDriverId: "d1" }), order({ id: "b", status: "Pending" }), order({ id: "c", status: "Pending", deliverBy: new Date(Date.now() + 5 * 60_000).toISOString() })],
      drivers: [driver({ id: "d1", availabilityStatus: "OnDelivery" }), driver({ id: "d2" }), driver({ id: "d3", availabilityStatus: "Offline" })],
    });
    renderWithProviders(<OverviewPage />);
    expect(await screen.findByTestId("kpi-active")).toHaveTextContent("1");
    expect(screen.getByTestId("kpi-active")).toHaveTextContent("2 pending assignment");
    expect(screen.getByTestId("kpi-available")).toHaveTextContent("1");
    expect(screen.getByTestId("kpi-available")).toHaveTextContent("2 on duty of 3");
    expect(screen.getByTestId("kpi-risk")).toHaveTextContent("1");
    expect(await screen.findByText("92.5%")).toBeInTheDocument();
    expect(screen.getByText("31.4 min")).toBeInTheDocument();
  });

  it("shows the connection status", async () => {
    internals.set({ status: "reconnecting" });
    renderWithProviders(<ConnectionIndicator />);
    expect(await screen.findByTestId("connection-status")).toHaveAttribute("data-status", "reconnecting");
    expect(screen.getByText("Reconnecting")).toBeInTheDocument();
  });
});
