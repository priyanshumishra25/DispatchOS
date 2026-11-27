import { useMemo } from "react";
import { useOps } from "./store";
import { isAtRisk, isOpen, simulatedNow, ACTIVE_STATUSES } from "@/lib/domain";
import { useNow } from "@/hooks/useNow";

/** Live counts derived from the real-time store (the same rules the server uses). */
export function useLiveCounts() {
  const orders = useOps((s) => s.orders);
  const drivers = useOps((s) => s.drivers);
  const sim = useOps((s) => s.simulation);
  const simAt = useOps((s) => s.simulationReceivedAt);
  const now = useNow(5000);
  return useMemo(() => {
    const simNow = simulatedNow(sim, simAt, now.getTime());
    let active = 0, pending = 0, atRisk = 0;
    for (const o of orders.values()) {
      if (ACTIVE_STATUSES.includes(o.status)) active++;
      if (o.status === "Pending") pending++;
      if (isOpen(o) && isAtRisk(o, now, simNow)) atRisk++;
    }
    let available = 0, onDuty = 0;
    for (const d of drivers.values()) {
      if (d.availabilityStatus === "Available") available++;
      if (d.availabilityStatus !== "Offline" && d.availabilityStatus !== "Unavailable") onDuty++;
    }
    return { active, pending, atRisk, available, onDuty, totalDrivers: drivers.size, simNow };
  }, [orders, drivers, sim, simAt, now]);
}
