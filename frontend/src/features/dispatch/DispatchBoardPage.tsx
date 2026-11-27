import { useMemo, useState } from "react";
import { DndContext, PointerSensor, KeyboardSensor, useDraggable, useDroppable, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { Sparkles, GripVertical } from "lucide-react";
import { toast } from "sonner";
import { useMutation } from "@tanstack/react-query";
import { PageHeader } from "@/components/common/PageHeader";
import { Badge, SimulatedTag } from "@/components/ui/primitives";
import { PriorityBadge, OrderStatusBadge } from "@/components/ui/status";
import { Button } from "@/components/ui/button";
import { useOps } from "@/features/operations/store";
import { useOpenEntity } from "@/components/layout/AppShell";
import { useTransition, conflictToast } from "@/features/orders/hooks";
import { AssignDialog } from "@/features/orders/AssignDialog";
import { boardColumnOf, deadlineOf, isAtRisk, priorityMeta, simulatedNow, type BoardColumn } from "@/lib/domain";
import { api, describeError, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { useNow } from "@/hooks/useNow";
import { cn } from "@/lib/utils";
import { useMe, canDispatch } from "@/features/auth/auth";
import type { Order, OrderAction, OrderStatus } from "@/types";

const columns: { id: BoardColumn; title: string; hint: string }[] = [
  { id: "Pending", title: "Pending", hint: "Drag to Assigned to pick a driver" },
  { id: "Assigned", title: "Assigned", hint: "Drag to In progress to start pickup" },
  { id: "InProgress", title: "In progress", hint: "En route, picked up or in transit" },
  { id: "AtRisk", title: "At risk", hint: "Late or due within 15 min (derived)" },
  { id: "Completed", title: "Completed", hint: "Delivered, failed or cancelled (last 6 h)" },
];
const MAX_CARDS = 60;

/** What dropping a card on a column means. Returns null when the move is not a legal transition. */
function intentFor(o: Order, target: BoardColumn): { action: OrderAction | "Assign"; optimistic?: OrderStatus } | null {
  if (target === "Assigned" && o.status === "Pending") return { action: "Assign" };
  if (target === "InProgress" && o.status === "Assigned") return { action: "StartPickup", optimistic: "EnRouteToPickup" };
  if (target === "Completed" && o.status === "InTransit") return { action: "Deliver", optimistic: "Delivered" };
  if (target === "Pending" && (o.status === "Assigned" || o.status === "EnRouteToPickup")) return { action: "Release", optimistic: "Pending" };
  if (target === "Pending" && o.status === "Failed") return { action: "Requeue", optimistic: "Pending" };
  return null;
}

export default function DispatchBoardPage() {
  const orders = useOps((s) => s.orders);
  const sim = useOps((s) => s.simulation);
  const simAt = useOps((s) => s.simulationReceivedAt);
  const drivers = useOps((s) => s.drivers);
  const { data: me } = useMe();
  const now = useNow(10_000);
  const simNow = simulatedNow(sim, simAt, now.getTime());
  const transition = useTransition();
  const [overrides, setOverrides] = useState<Record<string, OrderStatus>>({});
  const [assigning, setAssigning] = useState<Order | null>(null);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }), useSensor(KeyboardSensor));
  const editable = canDispatch(me);

  const autoDispatch = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/dispatch/auto-dispatch", { body: { maxAssignments: 50, strategy: "Weighted" } })),
    onSuccess: (r) => toast.success(`Auto-dispatch: ${r.assigned} assigned, ${r.conflicts} conflicts, ${r.unassignable} without an eligible driver`),
    onError: (e) => toast.error(describeError(e)),
  });

  const grouped = useMemo(() => {
    const g: Record<BoardColumn, Order[]> = { Pending: [], Assigned: [], InProgress: [], AtRisk: [], Completed: [] };
    for (const base of orders.values()) {
      const o = overrides[base.id] ? { ...base, status: overrides[base.id]! } : base;
      g[boardColumnOf(o, isAtRisk(o, now, simNow))].push(o);
    }
    const byUrgency = (a: Order, b: Order) => priorityMeta[b.priority].rank - priorityMeta[a.priority].rank || deadlineOf(a, simNow).deadline.getTime() - deadlineOf(b, simNow).deadline.getTime();
    for (const k of Object.keys(g) as BoardColumn[]) g[k].sort(k === "Completed" ? (a, b) => b.updatedAt.localeCompare(a.updatedAt) : byUrgency);
    return g;
  }, [orders, overrides, now, simNow]);

  const onDragEnd = async (e: DragEndEvent) => {
    const order = e.active.data.current?.order as Order | undefined;
    const target = e.over?.id as BoardColumn | undefined;
    if (!order || !target || boardColumnOf(order, isAtRisk(order, now, simNow)) === target) return;
    if (target === "AtRisk") { toast.info("“At risk” is derived from deadlines — it can’t be set manually."); return; }
    const intent = intentFor(order, target);
    if (!intent) { toast.error(`Can’t move ${order.referenceNumber} from ${fmt.humanise(order.status)} to ${columns.find((c) => c.id === target)!.title}.`); return; }
    if (intent.action === "Assign") { setAssigning(order); return; }

    // Optimistic move with rollback: the server is the authority.
    if (intent.optimistic) setOverrides((o) => ({ ...o, [order.id]: intent.optimistic! }));
    try {
      await transition.mutateAsync({ orderId: order.id, action: intent.action, expectedVersion: order.version, reason: intent.action === "Release" ? "Released from dispatch board" : undefined });
      toast.success(`${order.referenceNumber}: ${fmt.humanise(intent.action)}`);
    } catch (err) {
      conflictToast(err);
    } finally {
      setOverrides((o) => { const n = { ...o }; delete n[order.id]; return n; });
    }
  };

  return (
    <div className="flex h-full flex-col">
      <PageHeader title="Dispatch board" description="Drag cards to dispatch and progress work. Every move is validated by the server; rejected moves roll back."
        actions={editable && <Button variant="primary" loading={autoDispatch.isPending} onClick={() => autoDispatch.mutate()}><Sparkles />Auto-dispatch pending</Button>} />
      <DndContext sensors={sensors} onDragEnd={onDragEnd}>
        <div className="grid min-h-0 flex-1 auto-cols-[minmax(260px,1fr)] grid-flow-col gap-3 overflow-x-auto px-5 pb-5 sm:px-8">
          {columns.map((c) => (
            <Column key={c.id} id={c.id} title={c.title} hint={c.hint} count={grouped[c.id].length}>
              {grouped[c.id].slice(0, MAX_CARDS).map((o) => <Card key={o.id} order={o} pending={!!overrides[o.id]} draggable={editable} simNow={simNow} now={now} driver={o.assignedDriverId ? drivers.get(o.assignedDriverId)?.callSign : undefined} />)}
              {grouped[c.id].length > MAX_CARDS && <p className="py-2 text-center text-xs text-faint">+{grouped[c.id].length - MAX_CARDS} more — see Orders</p>}
            </Column>
          ))}
        </div>
      </DndContext>
      {assigning && <AssignDialog order={assigning} open onOpenChange={(o) => !o && setAssigning(null)} />}
    </div>
  );
}

function Column({ id, title, hint, count, children }: { id: BoardColumn; title: string; hint: string; count: number; children: React.ReactNode }) {
  const { setNodeRef, isOver } = useDroppable({ id });
  return (
    <section ref={setNodeRef} aria-label={`${title} column`} data-testid={`column-${id}`}
      className={cn("flex min-h-0 flex-col rounded-xl border bg-surface/60 transition-colors", isOver ? "border-accent/60 bg-accent-soft" : "border-border", id === "AtRisk" && "border-amber/25")}>
      <header className="flex items-center justify-between px-3 pt-3 pb-2">
        <h2 className={cn("text-[13px] font-semibold", id === "AtRisk" && "text-amber")}>{title}</h2>
        <Badge>{count}</Badge>
      </header>
      <p className="px-3 pb-2 text-[11px] text-faint">{hint}</p>
      <div className="flex min-h-24 flex-1 flex-col gap-2 overflow-y-auto px-2 pb-2">{children}</div>
    </section>
  );
}

function Card({ order, pending, draggable, simNow, now, driver }: { order: Order; pending: boolean; draggable: boolean; simNow: Date | null; now: Date; driver?: string }) {
  const { attributes, listeners, setNodeRef, transform, isDragging } = useDraggable({ id: order.id, data: { order }, disabled: !draggable });
  const { openOrder } = useOpenEntity();
  const { deadline, reference } = deadlineOf(order, simNow);
  const done = ["Delivered", "Cancelled", "Failed"].includes(order.status);
  return (
    <article ref={setNodeRef} style={transform ? { transform: `translate(${transform.x}px, ${transform.y}px)` } : undefined}
      data-testid={`card-${order.referenceNumber}`}
      className={cn("group rounded-lg border border-border bg-surface p-2.5 shadow-card transition-shadow", isDragging && "z-50 shadow-2xl ring-1 ring-accent/50", pending && "opacity-60")}>
      <div className="flex items-start gap-1.5">
        {draggable && <button {...listeners} {...attributes} aria-label={`Drag ${order.referenceNumber}`} className="mt-0.5 cursor-grab text-faint hover:text-muted active:cursor-grabbing"><GripVertical className="size-4" /></button>}
        <button onClick={() => openOrder(order.id)} className="min-w-0 flex-1 text-left">
          <div className="flex items-center justify-between gap-2">
            <span className="font-mono text-xs font-semibold">{order.referenceNumber}</span>
            <PriorityBadge priority={order.priority} />
          </div>
          <p className="mt-1 truncate text-xs text-muted">{order.customerName} · {order.dropoff.zone ?? order.dropoff.address}</p>
          <div className="mt-2 flex items-center justify-between gap-2">
            <OrderStatusBadge status={order.status} />
            <span className={cn("font-mono text-[11px]", order.isDelayed ? "text-red" : "text-faint")}>
              {done ? fmt.shortTime(order.updatedAt) : fmt.due(deadline, reference === "simulated" ? simNow! : now)}
            </span>
          </div>
          {(driver || order.isSimulated) && <div className="mt-1.5 flex items-center justify-between text-[11px] text-faint"><span className="font-mono">{driver ?? "unassigned"}</span>{order.isSimulated && <SimulatedTag />}</div>}
        </button>
      </div>
    </article>
  );
}
