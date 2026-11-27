import { Car, Clock, MapPin, PackageCheck, Power, PowerOff, TriangleAlert } from "lucide-react";
import { toast } from "sonner";
import { Sheet } from "@/components/ui/overlay";
import { Button } from "@/components/ui/button";
import { Badge, ErrorState, Progress, SimulatedTag, Skeleton } from "@/components/ui/primitives";
import { DriverStatusBadge, OrderStatusBadge } from "@/components/ui/status";
import { useDriver, useDutyStatus } from "./hooks";
import { useOps } from "@/features/operations/store";
import { useMe, canDispatch } from "@/features/auth/auth";
import { describeError } from "@/lib/api";
import { fmt } from "@/lib/format";
import { useOpenEntity } from "@/components/layout/AppShell";

export function DriverDrawer({ driverId, onClose }: { driverId: string | null; onClose: () => void }) {
  const q = useDriver(driverId);
  const live = useOps((s) => (driverId ? s.drivers.get(driverId) : undefined));
  const { data: me } = useMe();
  const duty = useDutyStatus();
  const { openOrder } = useOpenEntity();
  const d = q.data;
  const driver = live && d && live.version >= d.driver.version ? { ...d.driver, ...live } : d?.driver;

  const setDuty = async (status: "OnDuty" | "Offline" | "Unavailable") => {
    if (!driver) return;
    const reason = status === "Unavailable" ? prompt("Reason for unavailability (recorded in the audit trail)") ?? "" : undefined;
    if (status === "Unavailable" && !reason) return;
    try {
      await duty.mutateAsync({ id: driver.id, status, reason });
      toast.success(`${driver.callSign} is now ${status === "OnDuty" ? "on duty" : status.toLowerCase()}`);
      void q.refetch();
    } catch (e) {
      toast.error(describeError(e));
    }
  };

  return (
    <Sheet open={!!driverId} onOpenChange={(o) => !o && onClose()}
      title={driver ? <span className="flex items-center gap-2">{driver.callSign} <span className="font-sans font-normal text-muted">{driver.name}</span>{driver.isSimulated && <SimulatedTag />}</span> : "Driver"}
      subtitle={driver && <span className="flex items-center gap-2"><DriverStatusBadge status={driver.availabilityStatus} />{d?.locationIsStale && <Badge tone="amber"><TriangleAlert className="size-3" />Location stale</Badge>}</span>}>
      {q.isLoading && <div className="grid gap-3 p-5">{Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-16" />)}</div>}
      {q.isError && <ErrorState error={q.error} onRetry={() => q.refetch()} />}
      {driver && d && (
        <div className="grid gap-5 p-5">
          {canDispatch(me) && (
            <div className="flex flex-wrap gap-2">
              {(driver.availabilityStatus === "Offline" || driver.availabilityStatus === "Unavailable") && <Button variant="primary" onClick={() => setDuty("OnDuty")} loading={duty.isPending}><Power />Start shift</Button>}
              {driver.availabilityStatus !== "Offline" && driver.availabilityStatus !== "Unavailable" && <Button variant="outline" onClick={() => setDuty("Unavailable")}><TriangleAlert />Mark unavailable</Button>}
              {driver.activeAssignmentCount === 0 && driver.availabilityStatus !== "Offline" && <Button variant="ghost" onClick={() => setDuty("Offline")}><PowerOff />End shift</Button>}
            </div>
          )}
          <section className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Metric label="Workload" value={`${driver.activeAssignmentCount}/${driver.maximumCapacity}`}><Progress value={driver.activeAssignmentCount} max={driver.maximumCapacity} className="mt-1.5" /></Metric>
            <Metric label="Delivered (30d)" value={String(d.performance.delivered)} />
            <Metric label="On-time" value={fmt.percent(d.performance.onTimeRate)} />
            <Metric label="Avg delivery" value={fmt.minutes(d.performance.averageDeliveryMinutes)} />
          </section>
          <section className="grid gap-2 rounded-xl border border-border p-3 text-sm">
            <Row icon={<Car />} label="Vehicle" value={d.vehicle ? `${d.vehicle.registration} · ${d.vehicle.vehicleType} · ${fmt.kg(d.vehicle.capacityKg)}` : "None assigned"} />
            <Row icon={<MapPin />} label="Last position" value={driver.lastKnownLatitude != null ? `${driver.lastKnownLatitude.toFixed(4)}, ${driver.lastKnownLongitude!.toFixed(4)}` : "Unknown"} />
            <Row icon={<Clock />} label="Location updated" value={`${fmt.relative(driver.lastLocationUpdate)}${driver.isSimulated ? " (simulated)" : ""}`} />
            <Row icon={<PackageCheck />} label="Failed (30d)" value={String(d.performance.failed)} />
          </section>
          <section>
            <h3 className="mb-2 text-xs font-semibold tracking-wider text-faint uppercase">Current work</h3>
            {d.activeOrders.length === 0 ? <p className="text-sm text-muted">No active orders.</p> : (
              <ul className="grid gap-1.5">{d.activeOrders.map((o) => (
                <li key={o.id}><button onClick={() => openOrder(o.id)} className="flex w-full items-center justify-between rounded-lg bg-surface-2 px-3 py-2 text-left text-sm hover:bg-surface-3">
                  <span className="font-mono">{o.referenceNumber}</span><OrderStatusBadge status={o.status} />
                </button></li>
              ))}</ul>
            )}
          </section>
          <section>
            <h3 className="mb-2 text-xs font-semibold tracking-wider text-faint uppercase">Recent assignments</h3>
            <ul className="grid gap-1">{d.recentAssignments.map((a) => (
              <li key={a.assignmentId}><button onClick={() => openOrder(a.orderId)} className="flex w-full items-center justify-between rounded-md px-2 py-1.5 text-left text-xs hover:bg-surface-2">
                <span className="font-mono">{a.referenceNumber}</span><span className="text-faint">{a.method} · {fmt.dateTime(a.assignedAt)}</span>
                <Badge tone={a.status === "Completed" ? "green" : a.status === "Active" ? "accent" : a.status === "Failed" ? "red" : "faint"}>{a.status}</Badge>
              </button></li>
            ))}</ul>
          </section>
        </div>
      )}
    </Sheet>
  );
}

function Metric({ label, value, children }: { label: string; value: string; children?: React.ReactNode }) {
  return <div className="rounded-lg border border-border px-3 py-2"><p className="text-[11px] text-faint">{label}</p><p className="font-display text-lg font-semibold tabular">{value}</p>{children}</div>;
}

function Row({ icon, label, value }: { icon: React.ReactNode; label: string; value: string }) {
  return <div className="flex items-center gap-3"><span className="text-faint [&_svg]:size-4">{icon}</span><span className="w-32 text-muted">{label}</span><span className="flex-1 text-right">{value}</span></div>;
}
