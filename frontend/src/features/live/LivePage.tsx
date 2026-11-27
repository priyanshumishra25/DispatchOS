import { useMemo, useState } from "react";
import { Search } from "lucide-react";
import { FleetMap } from "@/components/map/FleetMap";
import { Badge, Input, SimulatedTag } from "@/components/ui/primitives";
import { DriverStatusBadge } from "@/components/ui/status";
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/overlay";
import { useOps } from "@/features/operations/store";
import { useLiveCounts } from "@/features/operations/selectors";
import { useOpenEntity } from "@/components/layout/AppShell";
import { driverStatusMeta, isAtRisk, isOpen, priorityMeta } from "@/lib/domain";
import { fmt } from "@/lib/format";
import { useSearchParams } from "react-router";
import { cn } from "@/lib/utils";
import type { DriverAvailability } from "@/types";

export default function LivePage() {
  const drivers = useOps((s) => s.drivers);
  const orders = useOps((s) => s.orders);
  const { openDriver, openOrder } = useOpenEntity();
  const [params] = useSearchParams();
  const [filter, setFilter] = useState<Set<DriverAvailability>>(new Set());
  const [showStops, setShowStops] = useState(true);
  const [tab, setTab] = useState<"drivers" | "risk">("drivers");
  const [search, setSearch] = useState("");
  const counts = useLiveCounts();

  const driverList = useMemo(() => [...drivers.values()]
    .filter((d) => (filter.size === 0 || filter.has(d.availabilityStatus)) && (!search || `${d.callSign} ${d.name}`.toLowerCase().includes(search.toLowerCase())))
    .sort((a, b) => a.callSign.localeCompare(b.callSign)), [drivers, filter, search]);
  const risky = useMemo(() => [...orders.values()].filter((o) => isOpen(o) && isAtRisk(o, new Date(), counts.simNow))
    .sort((a, b) => priorityMeta[b.priority].rank - priorityMeta[a.priority].rank), [orders, counts.simNow]);

  const toggle = (s: DriverAvailability) => setFilter((f) => { const n = new Set(f); if (n.has(s)) n.delete(s); else n.add(s); return n; });

  return (
    <div className="relative flex h-full flex-col lg:flex-row">
      <div className="relative min-h-[60vh] flex-1">
        <FleetMap className="absolute inset-0" drivers={drivers} orders={orders} statusFilter={filter} showStops={showStops}
          selectedDriverId={params.get("driver")} selectedOrderId={params.get("order")} onSelectDriver={openDriver} onSelectOrder={openOrder} />
        <div className="absolute top-3 left-3 flex max-w-[calc(100%-1.5rem)] flex-wrap gap-1.5 rounded-xl border border-border bg-surface/90 p-1.5 backdrop-blur" role="group" aria-label="Filter drivers by status">
          {(Object.keys(driverStatusMeta) as DriverAvailability[]).map((s) => (
            <button key={s} onClick={() => toggle(s)} aria-pressed={filter.has(s)}
              className={cn("flex items-center gap-1.5 rounded-lg px-2 py-1 text-xs", filter.has(s) ? "bg-surface-3 text-text" : "text-muted hover:text-text")}>
              <span className="size-2 rounded-full" style={{ background: driverStatusMeta[s].color }} />{driverStatusMeta[s].label}
            </button>
          ))}
          <span className="mx-1 w-px bg-border" />
          <button onClick={() => setShowStops((v) => !v)} aria-pressed={showStops} className={cn("rounded-lg px-2 py-1 text-xs", showStops ? "bg-surface-3 text-text" : "text-muted")}>Stops</button>
        </div>
        <div className="absolute bottom-3 left-3 flex gap-3 rounded-xl border border-border bg-surface/90 px-3 py-2 text-xs backdrop-blur">
          <span><span className="font-semibold tabular">{counts.active}</span> <span className="text-muted">active</span></span>
          <span><span className="font-semibold tabular">{counts.pending}</span> <span className="text-muted">pending</span></span>
          <span className="text-amber"><span className="font-semibold tabular">{counts.atRisk}</span> at risk</span>
          <span><SimulatedTag /></span>
        </div>
      </div>
      <aside className="flex h-[45vh] w-full flex-col border-t border-border bg-surface lg:h-auto lg:w-[360px] lg:border-t-0 lg:border-l">
        <div className="flex items-center justify-between gap-2 border-b border-border p-3">
          <Tabs value={tab} onValueChange={(v) => setTab(v as "drivers" | "risk")}>
            <TabsList><TabsTrigger value="drivers">Drivers ({driverList.length})</TabsTrigger><TabsTrigger value="risk">At risk ({risky.length})</TabsTrigger></TabsList>
          </Tabs>
        </div>
        {tab === "drivers" && (
          <>
            <div className="relative p-3 pb-2">
              <Search className="pointer-events-none absolute top-1/2 left-6 size-4 -translate-y-1/2 text-faint" />
              <Input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Find driver" className="pl-9" aria-label="Find driver" />
            </div>
            <ul className="flex-1 overflow-y-auto px-2 pb-2">
              {driverList.map((d) => (
                <li key={d.id}>
                  <button onClick={() => openDriver(d.id)} className={cn("flex w-full items-center gap-3 rounded-lg px-2.5 py-2 text-left hover:bg-surface-2", params.get("driver") === d.id && "bg-surface-2")}>
                    <span className="font-mono text-xs font-semibold">{d.callSign}</span>
                    <span className="min-w-0 flex-1 truncate text-xs text-muted">{d.name}</span>
                    <span className="font-mono text-[11px] text-faint">{d.activeAssignmentCount}/{d.maximumCapacity}</span>
                    <DriverStatusBadge status={d.availabilityStatus} />
                  </button>
                </li>
              ))}
            </ul>
          </>
        )}
        {tab === "risk" && (
          <ul className="flex-1 overflow-y-auto p-2">
            {risky.length === 0 && <li className="p-8 text-center text-sm text-muted">Nothing at risk right now.</li>}
            {risky.map((o) => (
              <li key={o.id}>
                <button onClick={() => openOrder(o.id)} className="flex w-full items-center gap-2 rounded-lg px-2.5 py-2 text-left hover:bg-surface-2">
                  <span className="font-mono text-xs">{o.referenceNumber}</span>
                  <Badge tone={priorityMeta[o.priority].tone}>{o.priority}</Badge>
                  <span className="min-w-0 flex-1 truncate text-xs text-muted">{fmt.humanise(o.status)}</span>
                  {o.isDelayed ? <Badge tone="red">Late</Badge> : <Badge tone="amber">Due soon</Badge>}
                </button>
              </li>
            ))}
          </ul>
        )}
      </aside>
    </div>
  );
}
