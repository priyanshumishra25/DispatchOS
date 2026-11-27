import { useEffect, useState } from "react";
import { Search, Users } from "lucide-react";
import { PageHeader, Pager } from "@/components/common/PageHeader";
import { Card, EmptyState, ErrorState, Input, Progress, Select, SimulatedTag, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { DriverStatusBadge } from "@/components/ui/status";
import { useDrivers } from "./hooks";
import { useOps } from "@/features/operations/store";
import { useOpenEntity } from "@/components/layout/AppShell";
import { fmt } from "@/lib/format";
import { driverStatusMeta } from "@/lib/domain";
import type { DriverAvailability } from "@/types";

export default function DriversPage() {
  const [status, setStatus] = useState<DriverAvailability | "">("");
  const [search, setSearch] = useState("");
  const [debounced, setDebounced] = useState("");
  const [sort, setSort] = useState("callSign");
  const [page, setPage] = useState(1);
  const { openDriver } = useOpenEntity();
  const live = useOps((s) => s.drivers);
  const counts = new Map<DriverAvailability, number>();
  for (const d of live.values()) counts.set(d.availabilityStatus, (counts.get(d.availabilityStatus) ?? 0) + 1);

  useEffect(() => { const t = setTimeout(() => { setDebounced(search); setPage(1); }, 250); return () => clearTimeout(t); }, [search]);
  const q = useDrivers({ status: status ? [status] : undefined, search: debounced, sort, page });

  return (
    <div className="pb-8">
      <PageHeader title="Drivers" description="Availability, workload and location freshness for every driver." />
      <div className="grid gap-4 px-5 sm:px-8">
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-5">
          {(Object.keys(driverStatusMeta) as DriverAvailability[]).map((s) => (
            <button key={s} onClick={() => { setStatus(status === s ? "" : s); setPage(1); }} aria-pressed={status === s}
              className="rounded-xl border border-border bg-surface p-3 text-left transition-colors hover:border-border-strong aria-pressed:border-accent/50">
              <p className="flex items-center gap-1.5 text-xs text-muted"><span className="size-2 rounded-full" style={{ background: driverStatusMeta[s].color }} />{driverStatusMeta[s].label}</p>
              <p className="mt-1 font-display text-2xl font-semibold tabular">{counts.get(s) ?? 0}</p>
            </button>
          ))}
        </div>
        <Card>
          <div className="flex flex-wrap gap-2 border-b border-border p-3">
            <div className="relative min-w-60 flex-1">
              <Search className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-faint" />
              <Input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search name or call sign" className="pl-9" aria-label="Search drivers" />
            </div>
            <Select value={sort} onChange={(e) => setSort(e.target.value)} className="w-44" aria-label="Sort drivers">
              <option value="callSign">Call sign</option><option value="name">Name</option><option value="-workload">Busiest first</option><option value="status">Status</option>
            </Select>
          </div>
          {q.isError ? <ErrorState error={q.error} onRetry={() => q.refetch()} /> : (
            <Table aria-label="Drivers">
              <THead><TR><TH>Driver</TH><TH>Status</TH><TH className="w-44">Workload</TH><TH>Loaded</TH><TH className="text-right">Location updated</TH></TR></THead>
              <TBody>
                {q.isLoading && Array.from({ length: 8 }).map((_, i) => <TR key={i}><TD colSpan={5}><Skeleton className="h-5" /></TD></TR>)}
                {q.data?.items.map((row) => {
                  const d = { ...row, ...(live.get(row.id) ?? {}) };
                  return (
                    <TR key={d.id} className="cursor-pointer hover:bg-surface-2" onClick={() => openDriver(d.id)} tabIndex={0} onKeyDown={(e) => e.key === "Enter" && openDriver(d.id)}>
                      <TD><div className="flex items-center gap-2"><span className="font-mono text-[13px] font-medium">{d.callSign}</span><span className="text-muted">{d.name}</span>{d.isSimulated && <SimulatedTag />}</div></TD>
                      <TD><DriverStatusBadge status={d.availabilityStatus} /></TD>
                      <TD><div className="flex items-center gap-2"><Progress value={d.activeAssignmentCount} max={d.maximumCapacity} tone={d.activeAssignmentCount >= d.maximumCapacity ? "amber" : "accent"} /><span className="w-10 text-right font-mono text-xs text-muted">{d.activeAssignmentCount}/{d.maximumCapacity}</span></div></TD>
                      <TD className="font-mono text-xs text-muted">{d.loadedOrderCount}</TD>
                      <TD className="text-right text-xs text-muted">{fmt.relative(d.lastLocationUpdate)}</TD>
                    </TR>
                  );
                })}
              </TBody>
            </Table>
          )}
          {q.data?.items.length === 0 && <EmptyState icon={<Users />} title="No drivers found" description="Start a simulation to generate a fleet, or add drivers as an administrator." />}
          {q.data && q.data.totalCount > 0 && <Pager page={q.data.page} totalPages={q.data.totalPages} total={q.data.totalCount} pageSize={q.data.pageSize} onPage={setPage} />}
        </Card>
      </div>
    </div>
  );
}
