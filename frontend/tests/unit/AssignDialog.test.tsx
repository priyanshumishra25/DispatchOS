import { describe, expect, it } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { AssignDialog } from "@/features/orders/AssignDialog";
import { renderWithProviders } from "./render";
import { driver, order, server } from "./server";

const factors = { distanceScore: 0.9, workloadScore: 1, availabilityScore: 1, vehicleSuitabilityScore: 1, etaScore: 1 };
const candidate = (id: string, callSign: string, score: number) =>
  ({ driverId: id, callSign, score, factors, pickupDistanceKm: 1.2, estimatedPickupMinutes: 3.5, projectedDeliveryAt: new Date().toISOString() });

function recommendations() {
  return http.get("*/api/v1/dispatch/recommendations/:id", () => HttpResponse.json({
    orderId: "o1", referenceNumber: "DO-1", strategy: "Weighted", weights: { distance: 0.35, workload: 0.2, availability: 0.1, vehicleSuitability: 0.15, eta: 0.2 },
    selected: candidate("d1", "SYD-01", 0.91), ranked: [candidate("d1", "SYD-01", 0.91), candidate("d2", "SYD-02", 0.74)],
    excluded: [{ driverId: "d3", callSign: "SYD-03", reason: "At capacity (3/3)." }], assumptions: ["Distances are straight-line."], decisionMilliseconds: 0.4,
  }));
}

describe("AssignDialog", () => {
  it("ranks drivers with explained scores and excluded reasons", async () => {
    server.use(recommendations());
    renderWithProviders(<AssignDialog order={order()} open onOpenChange={() => {}} />);
    const list = await screen.findByRole("list", { name: "Ranked drivers" });
    expect(within(list).getAllByRole("listitem")).toHaveLength(2);
    expect(within(list).getByText("Best match")).toBeInTheDocument();
    expect(screen.getByText("0.91")).toBeInTheDocument();
    expect(screen.getByText(/1 driver\(s\) excluded/)).toBeInTheDocument();
  });

  it("assigns with the order's version and an idempotency key", async () => {
    let body: Record<string, unknown> = {};
    let key: string | null = null;
    server.use(recommendations(), http.post("*/api/v1/assignments", async ({ request }) => {
      body = await request.json() as Record<string, unknown>;
      key = request.headers.get("Idempotency-Key");
      return HttpResponse.json({ assignmentId: "a1", order: order({ status: "Assigned", version: 2, assignedDriverId: "d2" }), driver: driver({ id: "d2" }), score: null }, { status: 201 });
    }));
    let closed = false;
    renderWithProviders(<AssignDialog order={order({ version: 4 })} open onOpenChange={(o) => (closed = !o)} />);
    const rows = within(await screen.findByRole("list", { name: "Ranked drivers" })).getAllByRole("listitem");
    await userEvent.click(within(rows[1]!).getByRole("button", { name: "Assign" }));
    await waitFor(() => expect(closed).toBe(true));
    expect(body).toEqual({ orderId: "o1", driverId: "d2", expectedVersion: 4 });
    expect(key).toMatch(/^[0-9a-f-]{36}$/);
  });

  it("explains a 409 conflict and keeps the dialog open", async () => {
    server.use(recommendations(), http.post("*/api/v1/assignments", () =>
      HttpResponse.json({ title: "Conflict", status: 409, code: "driver.capacity_exceeded", detail: "Driver SYD-01 is at capacity (3/3)." }, { status: 409 })));
    let closed = false;
    renderWithProviders(<AssignDialog order={order()} open onOpenChange={(o) => (closed = !o)} />);
    const rows = within(await screen.findByRole("list", { name: "Ranked drivers" })).getAllByRole("listitem");
    await userEvent.click(within(rows[0]!).getByRole("button", { name: "Assign" }));
    expect(await screen.findByText(/your view was out of date/i)).toBeInTheDocument();
    expect(screen.getByText("Driver SYD-01 is at capacity (3/3).")).toBeInTheDocument();
    expect(closed).toBe(false);
  });
});
