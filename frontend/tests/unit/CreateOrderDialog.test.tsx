import { describe, expect, it } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { CreateOrderDialog } from "@/features/orders/CreateOrderDialog";
import { renderWithProviders } from "./render";
import { order, server } from "./server";

const zones = http.get("*/api/v1/reference/zones", () => HttpResponse.json([
  { name: "Sydney CBD", latitude: -33.8735, longitude: 151.207, radiusKm: 0.9, streets: ["George St"] },
  { name: "Surry Hills", latitude: -33.886, longitude: 151.211, radiusKm: 0.8, streets: ["Crown St"] },
]));

describe("CreateOrderDialog", () => {
  it("creates an order from zone presets with an idempotency key", async () => {
    let body: Record<string, unknown> = {};
    let key: string | null = null;
    server.use(zones, http.post("*/api/v1/orders", async ({ request }) => {
      body = await request.json() as Record<string, unknown>;
      key = request.headers.get("Idempotency-Key");
      return HttpResponse.json(order({ referenceNumber: "DO-NEW" }), { status: 201 });
    }));
    let closed = false;
    renderWithProviders(<CreateOrderDialog open onOpenChange={(o) => (closed = !o)} />);
    await userEvent.type(screen.getByLabelText("Customer"), "Harbourside Café");
    await screen.findAllByRole("option", { name: "Sydney CBD" });
    await userEvent.selectOptions(screen.getAllByLabelText("Zone")[0]!, "Sydney CBD");
    await userEvent.selectOptions(screen.getAllByLabelText("Zone")[1]!, "Surry Hills");
    await userEvent.selectOptions(screen.getByLabelText("Priority"), "Urgent");
    await userEvent.click(screen.getByRole("button", { name: "Create order" }));

    await waitFor(() => expect(closed).toBe(true));
    expect(key).toBeTruthy();
    expect(body).toMatchObject({ customerName: "Harbourside Café", priority: "Urgent", pickup: { zone: "Sydney CBD" }, dropoff: { zone: "Surry Hills" } });
    expect(await screen.findByText("Order DO-NEW created")).toBeInTheDocument();
  });

  it("blocks submission until required fields are valid", async () => {
    let called = false;
    server.use(zones, http.post("*/api/v1/orders", () => { called = true; return HttpResponse.json({}); }));
    renderWithProviders(<CreateOrderDialog open onOpenChange={() => {}} />);
    await userEvent.click(screen.getByRole("button", { name: "Create order" }));
    expect(await screen.findByText("Customer name is required")).toBeInTheDocument();
    expect(screen.getAllByText("Choose a zone")).toHaveLength(2);
    expect(called).toBe(false);
  });
});
