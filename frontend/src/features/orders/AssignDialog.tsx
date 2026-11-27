import { useMemo, useState } from "react";
import { Info, Sparkles } from "lucide-react";
import { toast } from "sonner";
import { Dialog, DialogContent, Tabs, TabsList, TabsTrigger } from "@/components/ui/overlay";
import { Button } from "@/components/ui/button";
import { Badge, EmptyState, Progress, Skeleton } from "@/components/ui/primitives";
import { useAssign, useAutoAssign, useReassign, useRecommendations, conflictToast } from "./hooks";
import { newIdempotencyKey } from "@/lib/utils";
import { fmt } from "@/lib/format";
import type { DispatchStrategy, Order } from "@/types";

const factorLabels: [keyof NonNullable<ReturnType<typeof useRecommendations>["data"]>["ranked"][number]["factors"], string][] = [
  ["distanceScore", "Distance"], ["etaScore", "Deadline"], ["workloadScore", "Workload"], ["vehicleSuitabilityScore", "Vehicle fit"], ["availabilityScore", "Availability"],
];

export function AssignDialog({ order: liveOrder, open, onOpenChange }: { order: Order; open: boolean; onOpenChange: (o: boolean) => void }) {
  // The decision is made against the order as the user saw it when opening the dialog. Live updates must not
  // silently upgrade a stale decision to the new version (that would be a lost update); the server rejects it instead.
  const [order, setOrder] = useState(liveOrder);
  const [lastOpen, setLastOpen] = useState(open);
  if (open !== lastOpen) { setLastOpen(open); if (open) setOrder(liveOrder); }
  const changedSinceOpened = open && liveOrder.version !== order.version;
  const [strategy, setStrategy] = useState<DispatchStrategy>("Weighted");
  const rec = useRecommendations(open ? order.id : null, strategy);
  const assign = useAssign();
  const reassign = useReassign();
  const auto = useAutoAssign();
  // One key per dialog session: double-clicks and network retries cannot create duplicates.
  const key = useMemo(() => newIdempotencyKey(), [open, order.id]); // eslint-disable-line react-hooks/exhaustive-deps
  const isReassign = order.status !== "Pending";

  const choose = async (driverId: string, callSign: string) => {
    try {
      if (isReassign) await reassign.mutateAsync({ orderId: order.id, driverId, expectedVersion: order.version, idempotencyKey: key, reason: "Reassigned by dispatcher" });
      else await assign.mutateAsync({ orderId: order.id, driverId, expectedVersion: order.version, idempotencyKey: key });
      toast.success(`${order.referenceNumber} ${isReassign ? "reassigned" : "assigned"} to ${callSign}`);
      onOpenChange(false);
    } catch (e) {
      conflictToast(e);
      void rec.refetch();
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent wide title={`${isReassign ? "Reassign" : "Assign"} ${order.referenceNumber}`} description="Drivers ranked by the dispatch engine. Every score is explained; the server re-validates eligibility when you assign.">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
          <Tabs value={strategy} onValueChange={(v) => setStrategy(v as DispatchStrategy)}>
            <TabsList>
              <TabsTrigger value="Weighted">Weighted score</TabsTrigger>
              <TabsTrigger value="NearestAvailable">Nearest (baseline)</TabsTrigger>
              <TabsTrigger value="LeastLoaded">Least loaded</TabsTrigger>
            </TabsList>
          </Tabs>
          {!isReassign && (
            <Button variant="primary" size="sm" loading={auto.isPending} onClick={async () => {
              try { const r = await auto.mutateAsync({ orderId: order.id, expectedVersion: order.version }); toast.success(`Auto-assigned to ${r.driver.callSign}`); onOpenChange(false); }
              catch (e) { conflictToast(e); }
            }}><Sparkles />Auto-assign best</Button>
          )}
        </div>

        {changedSinceOpened && (
          <div role="status" className="mb-3 rounded-lg border border-amber/30 bg-amber/8 px-3 py-2 text-xs text-amber">
            This order changed since you opened this dialog (now {liveOrder.status}{liveOrder.assignedDriverId ? ", assigned" : ""}). Assigning will be rejected; close and reopen to act on the latest version.
          </div>
        )}
        {rec.isLoading && <div className="grid gap-2">{Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-16" />)}</div>}
        {rec.data && rec.data.ranked.length === 0 && <EmptyState title="No eligible drivers" description={`${rec.data.excluded.length} driver(s) were excluded — see reasons below.`} />}
        {rec.data && (
          <ul className="grid max-h-[46vh] gap-2 overflow-y-auto pr-1" aria-label="Ranked drivers">
            {rec.data.ranked.slice(0, 12).map((c, i) => (
              <li key={c.driverId} className="rounded-xl border border-border bg-surface-2 p-3">
                <div className="flex items-center gap-3">
                  <span className="grid size-7 place-items-center rounded-md bg-surface-3 font-mono text-xs text-muted">{i + 1}</span>
                  <div className="min-w-0 flex-1">
                    <p className="flex items-center gap-2 text-sm font-semibold">{c.callSign}{i === 0 && <Badge tone="accent">Best match</Badge>}</p>
                    <p className="text-xs text-muted">{fmt.km(c.pickupDistanceKm)} straight-line to pickup · est. {c.estimatedPickupMinutes.toFixed(0)} min to pickup</p>
                  </div>
                  <div className="text-right">
                    <p className="font-mono text-lg font-semibold tabular">{c.score.toFixed(2)}</p>
                    <p className="text-[10px] tracking-wide text-faint uppercase">score</p>
                  </div>
                  <Button size="sm" variant={i === 0 ? "primary" : "outline"} loading={(assign.isPending || reassign.isPending) && assign.variables?.driverId === c.driverId}
                    disabled={assign.isPending || reassign.isPending} onClick={() => choose(c.driverId, c.callSign)}>
                    {isReassign ? "Reassign" : "Assign"}
                  </Button>
                </div>
                <div className="mt-3 grid grid-cols-5 gap-2">
                  {factorLabels.map(([k, label]) => (
                    <div key={k}>
                      <div className="mb-1 flex justify-between text-[10px] text-faint"><span>{label}</span><span className="font-mono">{c.factors[k].toFixed(2)}</span></div>
                      <Progress value={c.factors[k]} />
                    </div>
                  ))}
                </div>
              </li>
            ))}
          </ul>
        )}
        {rec.data && rec.data.excluded.length > 0 && (
          <details className="mt-3 rounded-lg border border-border px-3 py-2 text-xs">
            <summary className="cursor-pointer text-muted">{rec.data.excluded.length} driver(s) excluded</summary>
            <ul className="mt-2 grid max-h-40 gap-1 overflow-y-auto">
              {rec.data.excluded.map((e) => <li key={e.driverId} className="flex justify-between gap-4"><span className="font-mono">{e.callSign}</span><span className="text-faint">{e.reason}</span></li>)}
            </ul>
          </details>
        )}
        {rec.data && (
          <div className="mt-3 flex gap-2 rounded-lg bg-surface-2 px-3 py-2 text-[11px] text-faint">
            <Info className="mt-0.5 size-3.5 shrink-0" />
            <div>{rec.data.assumptions.join(" ")} Scored in {rec.data.decisionMilliseconds.toFixed(2)} ms.</div>
          </div>
        )}
      </DialogContent>
    </Dialog>
  );
}
