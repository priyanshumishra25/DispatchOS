import { describe, expect, it, beforeEach } from "vitest";
import { http, HttpResponse } from "msw";
import { OperationsStore } from "./store";
import { server, order, driver } from "../../../tests/unit/server";
import type { RealtimeEnvelope } from "@/types";

const envelope = (sequence: number, payload: Record<string, unknown>, type = "OrderStatusChanged"): RealtimeEnvelope =>
  ({ eventId: `e${sequence}`, sequence, type, occurredAt: new Date().toISOString(), correlationId: "c", payload });

// The store's ingestion path is exercised directly; SignalR transport itself is covered end to end by Playwright.
type Internals = { receive(e: RealtimeEnvelope): void; applySnapshot(s: unknown): void; catchUp(): Promise<void> };

describe("OperationsStore event reconciliation", () => {
  let store: OperationsStore;
  let internals: Internals;

  beforeEach(() => {
    store = new OperationsStore();
    internals = store as unknown as Internals;
    internals.applySnapshot({ sequence: 10, serverTime: "", orders: [order()], drivers: [driver()], openAlerts: [], simulation: null });
  });

  it("applies the next event in sequence", () => {
    internals.receive(envelope(11, { order: order({ status: "Assigned", version: 2, assignedDriverId: "d1" }) }));
    expect(store.getState().sequence).toBe(11);
    expect(store.getState().orders.get("o1")!.status).toBe("Assigned");
  });

  it("ignores duplicates and stale events", () => {
    internals.receive(envelope(11, { order: order({ status: "Assigned", version: 2 }) }));
    internals.receive(envelope(11, { order: order({ status: "Assigned", version: 2 }) }));
    internals.receive(envelope(9, { order: order({ status: "Cancelled", version: 9 }) }));
    expect(store.getState().sequence).toBe(11);
    expect(store.getState().orders.get("o1")!.status).toBe("Assigned");
    expect(store.getState().duplicatesIgnored).toBe(2);
  });

  it("recovers a gap by fetching missed events before applying newer ones", async () => {
    server.use(http.get("*/api/v1/realtime/events", ({ request }) => {
      expect(new URL(request.url).searchParams.get("after")).toBe("10");
      return HttpResponse.json({ head: 12, resetRequired: false, events: [
        envelope(11, { order: order({ status: "Assigned", version: 2 }) }),
        envelope(12, { order: order({ status: "EnRouteToPickup", version: 3 }) }),
      ] });
    }));
    internals.receive(envelope(13, { order: order({ status: "PickedUp", version: 4 }) }));
    await new Promise((r) => setTimeout(r, 50));
    expect(store.getState().sequence).toBe(13);
    expect(store.getState().orders.get("o1")!.status).toBe("PickedUp");
    expect(store.getState().gapsRecovered).toBe(1);
  });

  it("re-snapshots when history needed for recovery has been pruned", async () => {
    server.use(
      http.get("*/api/v1/realtime/events", () => HttpResponse.json({ head: 500, resetRequired: true, events: [] })),
      http.get("*/api/v1/realtime/snapshot", () => HttpResponse.json({ sequence: 500, serverTime: "", orders: [order({ status: "Delivered", version: 7 })], drivers: [], openAlerts: [], simulation: null })),
    );
    internals.receive(envelope(400, { order: order({ status: "Assigned", version: 2 }) }));
    await new Promise((r) => setTimeout(r, 50));
    expect(store.getState().sequence).toBe(500);
    expect(store.getState().orders.get("o1")!.status).toBe("Delivered");
    expect(store.getState().resyncs).toBe(1);
  });

  it("never lets an older order version overwrite a newer one", () => {
    store.upsertOrder(order({ status: "InTransit", version: 5 }));
    store.upsertOrder(order({ status: "Assigned", version: 2 }));
    expect(store.getState().orders.get("o1")!.status).toBe("InTransit");
  });
});
