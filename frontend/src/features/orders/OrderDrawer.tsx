import { useState } from "react";
import { ArrowRight, CircleDot, MapPin, Package, RotateCcw, Timer, Truck, Undo2, UserRound, XCircle, CheckCircle2, PackageCheck, Navigation } from "lucide-react";
import { toast } from "sonner";
import { Sheet } from "@/components/ui/overlay";
import { Button } from "@/components/ui/button";
import { Badge, ErrorState, SimulatedTag, Skeleton } from "@/components/ui/primitives";
import { OrderStatusBadge, PriorityBadge } from "@/components/ui/status";
import { useOrder, useTransition, conflictToast } from "./hooks";
import { AssignDialog } from "./AssignDialog";
import { ReasonDialog } from "./ReasonDialog";
import { useOps } from "@/features/operations/store";
import { useMe, canDispatch, hasRole } from "@/features/auth/auth";
import { deadlineOf, isAtRisk, simulatedNow } from "@/lib/domain";
import { fmt } from "@/lib/format";
import { useNow } from "@/hooks/useNow";
import { useOpenEntity } from "@/components/layout/AppShell";
import type { OrderAction } from "@/types";

const actionMeta: Partial<Record<OrderAction, { label: string; icon: typeof Truck; variant: "primary" | "secondary" | "outline" | "danger" }>> = {
  StartPickup: { label: "Start pickup", icon: Navigation, variant: "primary" },
  ConfirmPickup: { label: "Confirm pickup", icon: Package, variant: "primary" },
  StartTransit: { label: "Start transit", icon: Truck, variant: "primary" },
  Deliver: { label: "Mark delivered", icon: PackageCheck, variant: "primary" },
  Release: { label: "Release to queue", icon: Undo2, variant: "outline" },
  Requeue: { label: "Re-queue", icon: RotateCcw, variant: "primary" },
  Fail: { label: "Fail delivery", icon: XCircle, variant: "danger" },
  Cancel: { label: "Cancel order", icon: XCircle, variant: "danger" },
};

export function OrderDrawer({ orderId, onClose }: { orderId: string | null; onClose: () => void }) {
  const detail = useOrder(orderId);
  const live = useOps((s) => (orderId ? s.orders.get(orderId) : undefined));
  const drivers = useOps((s) => s.drivers);
  const sim = useOps((s) => s.simulation);
  const simAt = useOps((s) => s.simulationReceivedAt);
  const { data: me } = useMe();
  const { openDriver } = useOpenEntity();
  const transition = useTransition();
  const now = useNow(5000);
  const [assigning, setAssigning] = useState(false);
  const [reasonFor, setReasonFor] = useState<"Cancel" | "Fail" | null>(null);

  const d = detail.data;
  // Prefer the live stream's copy when it is newer than the fetched detail.
  const order = live && d && live.version > d.order.version ? live : d?.order;
  const driver = order?.assignedDriverId ? drivers.get(order.assignedDriverId) : undefined;
  const simNow = simulatedNow(sim, simAt, now.getTime());
  const allowed = d && order && order.version === d.order.version ? d.allowedActions : (d?.allowedActions ?? []);
  const dispatcher = canDispatch(me);
  const driverRole = hasRole(me, "Driver");

  const run = async (action: OrderAction, reason?: string) => {
    if (!order) return;
    try {
      await transition.mutateAsync({ orderId: order.id, action, reason, expectedVersion: order.version });
      toast.success(`${order.referenceNumber}: ${actionMeta[action]?.label ?? action}`);
      setReasonFor(null);
    } catch (e) {
      conflictToast(e);
      void detail.refetch();
    }
  };

  return (
    <Sheet open={!!orderId} onOpenChange={(o) => !o && onClose()}
      title={order ? <span className="flex items-center gap-2 font-mono">{order.referenceNumber}{order.isSimulated && <SimulatedTag />}</span> : "Order"}
      subtitle={order ? <span className="flex flex-wrap items-center gap-2"><OrderStatusBadge status={order.status} /><PriorityBadge priority={order.priority} />{order.isDelayed && <Badge tone="red">Late</Badge>}{isAtRisk(order, now, simNow) && !order.isDelayed && <Badge tone="amber">At risk</Badge>}</span> : null}>
      {detail.isLoading && <div className="grid gap-3 p-5">{Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-14" />)}</div>}
      {detail.isError && <ErrorState error={detail.error} onRetry={() => detail.refetch()} />}
      {order && d && (
        <div className="grid gap-5 p-5">
          {(dispatcher || driverRole) && allowed.length > 0 && (
            <section aria-label="Actions" className="flex flex-wrap gap-2">
              {allowed.includes("Assign") && dispatcher && <Button variant="primary" onClick={() => setAssigning(true)}><UserRound />Assign driver</Button>}
              {allowed.filter((a) => a !== "Assign" && a !== "Reassign" && a !== "Cancel" && a !== "Fail").map((a) => {
                const m = actionMeta[a as OrderAction];
                if (!m || ((a === "Release" || a === "Requeue") && !dispatcher)) return null;
                return <Button key={a} variant={m.variant} loading={transition.isPending && transition.variables?.action === a} onClick={() => run(a as OrderAction)}><m.icon />{m.label}</Button>;
              })}
              {allowed.includes("Reassign") && dispatcher && <Button variant="outline" onClick={() => setAssigning(true)}><ArrowRight />Reassign</Button>}
              {allowed.includes("Fail") && <Button variant="danger" onClick={() => setReasonFor("Fail")}><XCircle />Fail</Button>}
              {allowed.includes("Cancel") && dispatcher && <Button variant="danger" onClick={() => setReasonFor("Cancel")}><XCircle />Cancel</Button>}
            </section>
          )}

          <section className="grid grid-cols-2 gap-3">
            <Fact label="Customer" value={order.customerName} />
            <Fact label="Weight" value={fmt.kg(order.weightKg)} />
            <DeadlineFact order={order} simNow={simNow} now={now} />
            <Fact label="Straight-line distance" value={fmt.km(d.straightLineDistanceKm)} hint="Not a road distance" />
            <Fact label="Created" value={fmt.dateTime(order.createdAt)} />
            <Fact label="Attempts" value={`${order.attemptCount} / 3`} />
          </section>

          <section className="grid gap-2 rounded-xl border border-border p-3">
            <Stop icon={<CircleDot className="text-blue" />} label="Pickup" address={order.pickup.address} zone={order.pickup.zone} at={order.pickedUpAt} />
            <div className="ml-[9px] h-4 border-l border-dashed border-border-strong" />
            <Stop icon={<MapPin className="text-accent" />} label="Drop-off" address={order.dropoff.address} zone={order.dropoff.zone} at={order.deliveredAt} />
          </section>

          {driver && (
            <button onClick={() => openDriver(driver.id)} className="flex items-center gap-3 rounded-xl border border-border bg-surface-2 p-3 text-left hover:border-border-strong">
              <div className="grid size-9 place-items-center rounded-lg bg-surface-3"><Truck className="size-4 text-muted" /></div>
              <div className="flex-1">
                <p className="text-sm font-semibold">{driver.callSign} · {driver.name}</p>
                <p className="text-xs text-muted">{driver.activeAssignmentCount}/{driver.maximumCapacity} orders · location {fmt.relative(driver.lastLocationUpdate)}</p>
              </div>
              <ArrowRight className="size-4 text-faint" />
            </button>
          )}
          {order.lastFailureReason && <p className="rounded-lg border border-red/25 bg-red/8 px-3 py-2 text-sm text-red">Last failure: {order.lastFailureReason}</p>}
          {d.cancellationReason && <p className="rounded-lg border border-border bg-surface-2 px-3 py-2 text-sm text-muted">Cancelled: {d.cancellationReason}</p>}

          {d.assignments.length > 0 && (
            <section>
              <h3 className="mb-2 text-xs font-semibold tracking-wider text-faint uppercase">Assignments</h3>
              <ul className="grid gap-1.5">
                {d.assignments.map((a) => (
                  <li key={a.id} className="flex items-center justify-between rounded-lg bg-surface-2 px-3 py-2 text-xs">
                    <span className="font-mono font-medium">{a.driverCallSign}</span>
                    <span className="text-muted">{a.method}{a.score != null && ` · score ${a.score.toFixed(2)}`}</span>
                    <Badge tone={a.status === "Active" ? "accent" : a.status === "Completed" ? "green" : a.status === "Failed" ? "red" : "faint"}>{a.status}</Badge>
                  </li>
                ))}
              </ul>
            </section>
          )}

          <section>
            <h3 className="mb-2 text-xs font-semibold tracking-wider text-faint uppercase">Timeline · audit trail</h3>
            <ol className="relative ml-2 border-l border-border">
              {d.timeline.map((t) => (
                <li key={t.id} className="relative pb-3 pl-5 last:pb-0">
                  <span className="absolute top-1.5 -left-[4.5px] size-2 rounded-full bg-border-strong" />
                  <p className="text-sm font-medium">{fmt.humanise(t.newState ?? t.action)}{t.previousState && <span className="font-normal text-faint"> from {fmt.humanise(t.previousState)}</span>}</p>
                  <p className="text-xs text-muted">{fmt.dateTime(t.occurredAt)} · {t.actor}</p>
                  {reasonOf(t.data) && <p className="mt-0.5 text-xs text-faint">“{reasonOf(t.data)}”</p>}
                </li>
              ))}
            </ol>
          </section>
        </div>
      )}
      {order && <AssignDialog order={order} open={assigning} onOpenChange={setAssigning} />}
      <ReasonDialog open={reasonFor === "Cancel"} onOpenChange={(o) => !o && setReasonFor(null)} title="Cancel order" confirmLabel="Cancel order"
        description="Cancelling frees the driver's capacity. This cannot be undone." presets={["Customer cancelled", "Duplicate order", "Address invalid"]}
        onConfirm={(r) => run("Cancel", r)} pending={transition.isPending} />
      <ReasonDialog open={reasonFor === "Fail"} onOpenChange={(o) => !o && setReasonFor(null)} title="Fail delivery" confirmLabel="Record failure"
        description="The order can be re-queued while it has attempts remaining." presets={["Customer not home", "Address inaccessible", "Recipient refused delivery"]}
        onConfirm={(r) => run("Fail", r)} pending={transition.isPending} />
    </Sheet>
  );
}

function reasonOf(data?: string | null): string | null {
  if (!data) return null;
  try { return (JSON.parse(data) as { reason?: string }).reason ?? null; } catch { return null; }
}

function Fact({ label, value, hint }: { label: string; value: React.ReactNode; hint?: string }) {
  return (
    <div className="rounded-lg border border-border px-3 py-2">
      <p className="text-[11px] text-faint">{label}</p>
      <p className="mt-0.5 text-sm font-medium tabular">{value}</p>
      {hint && <p className="text-[10px] text-faint">{hint}</p>}
    </div>
  );
}

function DeadlineFact({ order, simNow, now }: { order: import("@/types").Order; simNow: Date | null; now: Date }) {
  const { deadline, reference } = deadlineOf(order, simNow);
  const done = order.status === "Delivered" || order.status === "Cancelled";
  return <Fact label="Deliver by" value={<span className="flex items-center gap-1.5"><Timer className="size-3.5 text-faint" />{done ? fmt.shortTime(deadline.toISOString()) : fmt.due(deadline, reference === "simulated" ? simNow! : now)}</span>}
    hint={reference === "simulated" ? "Simulated clock" : fmt.dateTime(order.deliverBy)} />;
}

function Stop({ icon, label, address, zone, at }: { icon: React.ReactNode; label: string; address: string; zone?: string | null; at?: string | null }) {
  return (
    <div className="flex items-start gap-3">
      <span className="mt-0.5 [&_svg]:size-[18px]">{icon}</span>
      <div className="flex-1">
        <p className="text-[11px] text-faint">{label}{zone && ` · ${zone}`}</p>
        <p className="text-sm">{address}</p>
      </div>
      {at && <span className="flex items-center gap-1 text-xs text-green"><CheckCircle2 className="size-3.5" />{fmt.shortTime(at)}</span>}
    </div>
  );
}
