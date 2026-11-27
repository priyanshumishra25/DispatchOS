import type { DriverAvailability, Order, OrderStatus, OrderPriority, SimulationStatus } from "@/types";

export const ACTIVE_STATUSES: OrderStatus[] = ["Assigned", "EnRouteToPickup", "PickedUp", "InTransit"];
export const TERMINAL_STATUSES: OrderStatus[] = ["Delivered", "Cancelled"];
export const AT_RISK_WINDOW_MS = 15 * 60_000;

export const orderStatusMeta: Record<OrderStatus, { label: string; tone: Tone }> = {
  Pending: { label: "Pending", tone: "neutral" },
  Assigned: { label: "Assigned", tone: "blue" },
  EnRouteToPickup: { label: "En route to pickup", tone: "violet" },
  PickedUp: { label: "Picked up", tone: "accent" },
  InTransit: { label: "In transit", tone: "accent" },
  Delivered: { label: "Delivered", tone: "green" },
  Failed: { label: "Failed", tone: "red" },
  Cancelled: { label: "Cancelled", tone: "faint" },
};

export const driverStatusMeta: Record<DriverAvailability, { label: string; tone: Tone; color: string }> = {
  Available: { label: "Available", tone: "green", color: "#5edc9c" },
  Assigned: { label: "Assigned", tone: "blue", color: "#7db6ff" },
  OnDelivery: { label: "On delivery", tone: "accent", color: "#c8f560" },
  Unavailable: { label: "Unavailable", tone: "amber", color: "#f4b13f" },
  Offline: { label: "Offline", tone: "faint", color: "#6f6c65" },
};

export const priorityMeta: Record<OrderPriority, { label: string; tone: Tone; rank: number }> = {
  Urgent: { label: "Urgent", tone: "red", rank: 3 },
  High: { label: "High", tone: "amber", rank: 2 },
  Normal: { label: "Normal", tone: "neutral", rank: 1 },
  Low: { label: "Low", tone: "faint", rank: 0 },
};

export type Tone = "neutral" | "accent" | "blue" | "violet" | "green" | "amber" | "red" | "faint";

export function isOpen(o: Order) {
  return o.status === "Pending" || ACTIVE_STATUSES.includes(o.status);
}

/** Simulation clock estimate between server updates (10× real time per speed unit while running). */
export function simulatedNow(sim: SimulationStatus | null, receivedAt: number | null, now = Date.now()): Date | null {
  if (!sim || receivedAt == null) return null;
  const base = new Date(sim.simulatedTime).getTime();
  const elapsed = sim.status === "Running" ? (now - receivedAt) * 10 * sim.speed : 0;
  return new Date(base + elapsed);
}

/**
 * Same rule as the server (OrderService.IsAtRisk): open and either flagged late or due within 15 minutes —
 * on the simulation clock for simulated orders, on the wall clock otherwise.
 */
export function isAtRisk(o: Order, now: Date, simNow: Date | null): boolean {
  if (!isOpen(o)) return false;
  if (o.isDelayed) return true;
  const deadline = o.simulatedDeliverBy && simNow ? new Date(o.simulatedDeliverBy) : new Date(o.deliverBy);
  const reference = o.simulatedDeliverBy && simNow ? simNow : now;
  return deadline.getTime() - reference.getTime() <= AT_RISK_WINDOW_MS;
}

export function deadlineOf(o: Order, simNow: Date | null): { deadline: Date; reference: "simulated" | "wall" } {
  return o.simulatedDeliverBy && simNow
    ? { deadline: new Date(o.simulatedDeliverBy), reference: "simulated" }
    : { deadline: new Date(o.deliverBy), reference: "wall" };
}

export type BoardColumn = "Pending" | "Assigned" | "InProgress" | "AtRisk" | "Completed";

export function boardColumnOf(o: Order, atRisk: boolean): BoardColumn {
  if (atRisk) return "AtRisk";
  switch (o.status) {
    case "Pending": return "Pending";
    case "Assigned": return "Assigned";
    case "EnRouteToPickup":
    case "PickedUp":
    case "InTransit": return "InProgress";
    default: return "Completed";
  }
}
