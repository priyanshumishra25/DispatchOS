import { useEffect, useRef, useState } from "react";
import { ClipboardList, Plus, Search } from "lucide-react";
import { PageHeader, Pager } from "@/components/common/PageHeader";
import { Card, EmptyState, ErrorState, Input, Select, SimulatedTag, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { OrderStatusBadge, PriorityBadge } from "@/components/ui/status";
import { Badge } from "@/components/ui/primitives";
import { Button } from "@/components/ui/button";
import { useOrders } from "./hooks";
import { useOps } from "@/features/operations/store";
import { useOpenEntity } from "@/components/layout/AppShell";
import { useShortcuts } from "@/hooks/useShortcuts";
import { fmt } from "@/lib/format";
import type { OrderPriority, OrderStatus } from "@/types";
import { useMe, canDispatch } from "@/features/auth/auth";

const statusGroups: Record<string, OrderStatus[] | undefined> = {
  all: undefined,
  open: ["Pending", "Assigned", "EnRouteToPickup", "PickedUp", "InTransit"],
  pending: ["Pending"],
  active: ["Assigned", "EnRouteToPickup", "PickedUp", "InTransit"],
  delivered: ["Delivered"],
  failed: ["Failed"],
  cancelled: ["Cancelled"],
};

export default function OrdersPage() {
  const [group, setGroup] = useState("open");
  const [priority, setPriority] = useState<OrderPriority | "">("");
  const [search, setSearch] = useState("");
  const [debounced, setDebounced] = useState("");
  const [sort, setSort] = useState("-createdAt");
  const [page, setPage] = useState(1);
  const searchRef = useRef<HTMLInputElement>(null);
  const { openOrder } = useOpenEntity();
  const drivers = useOps((s) => s.drivers);
  const { data: me } = useMe();

  useEffect(() => { const t = setTimeout(() => { setDebounced(search); setPage(1); }, 250); return () => clearTimeout(t); }, [search]);
  useShortcuts({ "/": () => searchRef.current?.focus() });

  const q = useOrders({ status: statusGroups[group], priority: priority || undefined, search: debounced, sort, page, pageSize: 25 });

  return (
    <div className="pb-8">
      <PageHeader title="Orders" description="Every delivery order in your organisation. Lists refresh automatically from the live event stream."
        actions={canDispatch(me) && <Button variant="primary" onClick={() => window.dispatchEvent(new KeyboardEvent("keydown", { key: "n" }))}><Plus />New order</Button>} />
      <div className="px-5 sm:px-8">
        <Card>
          <div className="flex flex-wrap items-center gap-2 border-b border-border p-3">
            <div className="relative min-w-60 flex-1">
              <Search className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-faint" />
              <Input ref={searchRef} value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search reference, customer or address  ( / )" className="pl-9" aria-label="Search orders" />
            </div>
            <Select value={group} onChange={(e) => { setGroup(e.target.value); setPage(1); }} className="w-40" aria-label="Status filter">
              {Object.keys(statusGroups).map((g) => <option key={g} value={g}>{g[0]!.toUpperCase() + g.slice(1)}</option>)}
            </Select>
            <Select value={priority} onChange={(e) => { setPriority(e.target.value as OrderPriority | ""); setPage(1); }} className="w-36" aria-label="Priority filter">
              <option value="">Any priority</option>
              {["Urgent", "High", "Normal", "Low"].map((p) => <option key={p}>{p}</option>)}
            </Select>
            <Select value={sort} onChange={(e) => setSort(e.target.value)} className="w-44" aria-label="Sort">
              <option value="-createdAt">Newest first</option>
              <option value="createdAt">Oldest first</option>
              <option value="deliverBy">Deadline soonest</option>
              <option value="priority">Priority</option>
              <option value="reference">Reference</option>
            </Select>
          </div>
          {q.isError ? <ErrorState error={q.error} onRetry={() => q.refetch()} /> : (
            <Table aria-label="Orders">
              <THead><TR><TH>Reference</TH><TH>Status</TH><TH>Priority</TH><TH>Customer</TH><TH className="hidden lg:table-cell">Drop-off</TH><TH>Driver</TH><TH className="text-right">Deliver by</TH></TR></THead>
              <TBody>
                {q.isLoading && Array.from({ length: 8 }).map((_, i) => <TR key={i}><TD colSpan={7}><Skeleton className="h-5" /></TD></TR>)}
                {q.data?.items.map((o) => (
                  <TR key={o.id} className="cursor-pointer hover:bg-surface-2" onClick={() => openOrder(o.id)} tabIndex={0} onKeyDown={(e) => e.key === "Enter" && openOrder(o.id)}>
                    <TD><span className="flex items-center gap-2 font-mono text-[13px]">{o.referenceNumber}{o.isSimulated && <SimulatedTag />}</span></TD>
                    <TD><span className="flex items-center gap-1.5"><OrderStatusBadge status={o.status} />{o.isDelayed && <Badge tone="red">Late</Badge>}</span></TD>
                    <TD><PriorityBadge priority={o.priority} /></TD>
                    <TD className="max-w-48 truncate">{o.customerName}</TD>
                    <TD className="hidden max-w-64 truncate text-muted lg:table-cell">{o.dropoff.address}</TD>
                    <TD className="font-mono text-xs text-muted">{o.assignedDriverId ? drivers.get(o.assignedDriverId)?.callSign ?? "—" : "—"}</TD>
                    <TD className="text-right text-xs text-muted tabular">{fmt.dateTime(o.deliverBy)}</TD>
                  </TR>
                ))}
              </TBody>
            </Table>
          )}
          {q.data && q.data.items.length === 0 && <EmptyState icon={<ClipboardList />} title="No orders match" description="Try a different status, priority or search term." />}
          {q.data && q.data.totalCount > 0 && <Pager page={q.data.page} totalPages={q.data.totalPages} total={q.data.totalCount} pageSize={q.data.pageSize} onPage={setPage} />}
        </Card>
      </div>
    </div>
  );
}
