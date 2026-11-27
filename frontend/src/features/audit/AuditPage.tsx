import { Fragment, useEffect, useState } from "react";
import { useQuery, keepPreviousData } from "@tanstack/react-query";
import { ChevronRight, ScrollText } from "lucide-react";
import { PageHeader, Pager } from "@/components/common/PageHeader";
import { Badge, Card, EmptyState, ErrorState, Input, Select, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { api, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { useOpenEntity } from "@/components/layout/AppShell";

export default function AuditPage() {
  const [type, setType] = useState("");
  const [action, setAction] = useState("");
  const [actor, setActor] = useState("");
  const [correlation, setCorrelation] = useState("");
  const [debounced, setDebounced] = useState({ actor: "", correlation: "", action: "" });
  const [page, setPage] = useState(1);
  const [open, setOpen] = useState<string | null>(null);
  const { openOrder, openDriver } = useOpenEntity();

  useEffect(() => { const t = setTimeout(() => { setDebounced({ actor, correlation, action }); setPage(1); }, 300); return () => clearTimeout(t); }, [actor, correlation, action]);
  const q = useQuery({
    queryKey: ["audit", type, debounced, page],
    queryFn: () => unwrap(api.GET("/api/v1/audit", { params: { query: { AggregateType: type || undefined, Action: debounced.action || undefined, Actor: debounced.actor || undefined, CorrelationId: debounced.correlation || undefined, Page: page, PageSize: 50 } } })),
    placeholderData: keepPreviousData,
    refetchInterval: 15_000,
  });

  return (
    <div className="pb-8">
      <PageHeader title="Audit trail" description="Append-only record of every state change, written in the same transaction as the change. Filter by correlation id to trace one request end to end." />
      <div className="px-5 sm:px-8">
        <Card>
          <div className="grid gap-2 border-b border-border p-3 sm:grid-cols-4">
            <Select value={type} onChange={(e) => { setType(e.target.value); setPage(1); }} aria-label="Aggregate type">
              <option value="">All entities</option><option>Order</option><option>Driver</option><option>Simulation</option>
            </Select>
            <Input value={action} onChange={(e) => setAction(e.target.value)} placeholder="Action prefix, e.g. order.failed" aria-label="Action" />
            <Input value={actor} onChange={(e) => setActor(e.target.value)} placeholder="Actor contains…" aria-label="Actor" />
            <Input value={correlation} onChange={(e) => setCorrelation(e.target.value)} placeholder="Correlation id" aria-label="Correlation id" className="font-mono" />
          </div>
          {q.isError ? <ErrorState error={q.error} onRetry={() => q.refetch()} /> : (
            <Table aria-label="Audit events">
              <THead><TR><TH className="w-8" /><TH>When</TH><TH>Entity</TH><TH>Action</TH><TH>Change</TH><TH>Actor</TH><TH className="hidden xl:table-cell">Correlation</TH></TR></THead>
              <TBody>
                {q.isLoading && Array.from({ length: 10 }).map((_, i) => <TR key={i}><TD colSpan={7}><Skeleton className="h-5" /></TD></TR>)}
                {q.data?.items.map((e) => (
                  <Fragment key={e.id}>
                    <TR className="hover:bg-surface-2">
                      <TD><button onClick={() => setOpen(open === e.id ? null : e.id)} aria-expanded={open === e.id} aria-label="Show details" className="text-faint hover:text-text"><ChevronRight className={`size-4 transition-transform ${open === e.id ? "rotate-90" : ""}`} /></button></TD>
                      <TD className="text-xs whitespace-nowrap text-muted tabular">{fmt.dateTime(e.occurredAt)}<span className="text-faint">:{new Date(e.occurredAt).getSeconds().toString().padStart(2, "0")}</span></TD>
                      <TD><button className="text-left hover:underline" onClick={() => (e.aggregateType === "Order" ? openOrder(e.aggregateId) : e.aggregateType === "Driver" && openDriver(e.aggregateId))}>
                        <Badge>{e.aggregateType}</Badge> <span className="font-mono text-[11px] text-faint">{e.aggregateId.slice(0, 8)}</span></button></TD>
                      <TD className="font-mono text-xs">{e.action}</TD>
                      <TD className="text-xs text-muted">{e.previousState ? `${fmt.humanise(e.previousState)} → ` : ""}{e.newState ? fmt.humanise(e.newState) : ""}</TD>
                      <TD className="max-w-56 truncate text-xs">{e.actor}</TD>
                      <TD className="hidden xl:table-cell"><button className="font-mono text-[11px] text-faint hover:text-text" onClick={() => setCorrelation(e.correlationId)} title="Filter by this correlation id">{e.correlationId.slice(0, 16)}…</button></TD>
                    </TR>
                    {open === e.id && <TR><TD colSpan={7}><pre className="overflow-x-auto rounded-lg bg-surface-2 p-3 font-mono text-[11px] text-muted">{JSON.stringify(e.data ? JSON.parse(e.data) : {}, null, 2)}</pre></TD></TR>}
                  </Fragment>
                ))}
              </TBody>
            </Table>
          )}
          {q.data?.items.length === 0 && <EmptyState icon={<ScrollText />} title="No audit events match" />}
          {q.data && q.data.totalCount > 0 && <Pager page={q.data.page} totalPages={q.data.totalPages} total={q.data.totalCount} pageSize={q.data.pageSize} onPage={setPage} />}
        </Card>
      </div>
    </div>
  );
}
