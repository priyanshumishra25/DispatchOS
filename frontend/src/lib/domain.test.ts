import { describe, expect, it } from "vitest";
import { boardColumnOf, isAtRisk, simulatedNow } from "./domain";
import { order } from "../../tests/unit/server";
import type { SimulationStatus } from "@/types";

const now = new Date("2026-06-01T10:00:00Z");

describe("isAtRisk", () => {
  it("flags open orders due within 15 minutes on the wall clock", () => {
    expect(isAtRisk(order({ deliverBy: "2026-06-01T10:10:00Z" }), now, null)).toBe(true);
    expect(isAtRisk(order({ deliverBy: "2026-06-01T11:00:00Z" }), now, null)).toBe(false);
  });

  it("always flags delayed orders and never flags finished ones", () => {
    expect(isAtRisk(order({ isDelayed: true, deliverBy: "2026-06-01T12:00:00Z" }), now, null)).toBe(true);
    expect(isAtRisk(order({ status: "Delivered", deliverBy: "2026-06-01T09:00:00Z" }), now, null)).toBe(false);
  });

  it("judges simulated orders on the simulation clock", () => {
    const o = order({ isSimulated: true, deliverBy: "2026-06-01T09:00:00Z", simulatedDeliverBy: "2026-03-01T23:00:00Z" });
    expect(isAtRisk(o, now, new Date("2026-03-01T21:00:00Z"))).toBe(false); // 2 h left in sim time
    expect(isAtRisk(o, now, new Date("2026-03-01T22:50:00Z"))).toBe(true);
  });
});

describe("simulatedNow", () => {
  const sim = { simulatedTime: "2026-03-01T21:00:00Z", speed: 5, status: "Running" } as SimulationStatus;
  it("advances 10× real time per speed unit while running", () => {
    expect(simulatedNow(sim, 0, 1000)!.toISOString()).toBe("2026-03-01T21:00:50.000Z");
  });
  it("is frozen while paused", () => {
    expect(simulatedNow({ ...sim, status: "Paused" }, 0, 60_000)!.toISOString()).toBe("2026-03-01T21:00:00.000Z");
  });
});

describe("boardColumnOf", () => {
  it("maps statuses to columns with at-risk taking precedence", () => {
    expect(boardColumnOf(order({ status: "EnRouteToPickup" }), false)).toBe("InProgress");
    expect(boardColumnOf(order({ status: "Failed" }), false)).toBe("Completed");
    expect(boardColumnOf(order({ status: "Assigned" }), true)).toBe("AtRisk");
  });
});
