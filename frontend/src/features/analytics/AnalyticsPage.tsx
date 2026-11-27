import { useMemo, useState } from "react";
import { useMutation, useQuery } from "@tanstack/react-query";
import { Area, AreaChart, Bar, BarChart, CartesianGrid, Legend, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { FlaskConical } from "lucide-react";
import { toast } from "sonner";
import { format } from "date-fns";
import { PageHeader } from "@/components/common/PageHeader";
import { Kpi } from "@/components/common/Kpi";
import { Card, CardHeader, Select, Input, Badge } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { Button } from "@/components/ui/button";
import { ChartCard, axisProps, gridProps, legendProps, tooltipStyle } from "@/components/charts/chart";
import { api, describeError, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { cn } from "@/lib/utils";
import type { ScenarioKind } from "@/types";

const ranges = [
  { id: "6h", label: "6 hours", hours: 6, bucket: "hour" },
  { id: "24h", label: "24 hours", hours: 24, bucket: "hour" },
  { id: "7d", label: "7 days", hours: 168, bucket: "day" },
  { id: "30d", label: "30 days", hours: 720, bucket: "day" },
] as const;
type RangeId = (typeof ranges)[number]["id"];

export default function AnalyticsPage() {
  const [rangeId, setRangeId] = useState<RangeId>("24h");
  const range = ranges.find((r) => r.id === rangeId)!;
  const { from, to } = useMemo(() => {
    const t = new Date();
    return { from: new Date(t.getTime() - range.hours * 3600_000).toISOString(), to: t.toISOString() };
  }, [range]);

  const overview = useQuery({ queryKey: ["analytics", "overview", range.hours], queryFn: () => unwrap(api.GET("/api/v1/analytics/overview", { params: { query: { windowHours: range.hours } } })), refetchInterval: 30_000 });
  const trends = useQuery({ queryKey: ["analytics", "trends", rangeId], queryFn: () => unwrap(api.GET("/api/v1/analytics/trends", { params: { query: { from, to, bucket: range.bucket } } })), refetchInterval: 60_000 });
  const status = useQuery({ queryKey: ["analytics", "status", rangeId], queryFn: () => unwrap(api.GET("/api/v1/analytics/orders-by-status", { params: { query: { createdFrom: from } } })) });
  const util = useQuery({ queryKey: ["analytics", "util", rangeId], queryFn: () => unwrap(api.GET("/api/v1/analytics/utilisation", { params: { query: { from, to } } })) });

  const tick = (iso: string) => format(new Date(iso), range.bucket === "day" ? "d MMM" : "HH:mm");
  const points = trends.data?.points.map((p) => ({ ...p, label: tick(p.bucket), onTimePct: p.onTimeRate == null ? null : Math.round(p.onTimeRate * 1000) / 10 })) ?? [];
  const busiest = [...(util.data?.drivers ?? [])].sort((a, b) => b.utilisation - a.utilisation).slice(0, 15).map((d) => ({ ...d, pct: Math.round(d.utilisation * 1000) / 10 }));

  return (
    <div className="pb-10">
      <PageHeader title="Analytics" description="Computed from persisted orders, assignments and audit events. Simulated orders are measured on the simulation clock."
        actions={
          <div className="flex rounded-lg border border-border bg-surface-2 p-0.5" role="radiogroup" aria-label="Date range">
            {ranges.map((r) => (
              <button key={r.id} role="radio" aria-checked={rangeId === r.id} onClick={() => setRangeId(r.id)}
                className={cn("rounded-md px-3 py-1 text-xs font-medium", rangeId === r.id ? "bg-surface text-text shadow-sm" : "text-muted hover:text-text")}>{r.label}</button>
            ))}
          </div>
        } />
      <div className="grid gap-4 px-5 sm:px-8">
        <section className="grid grid-cols-2 gap-3 lg:grid-cols-5">
          <Kpi label="Delivered" value={fmt.int(overview.data?.deliveredInWindow)} loading={overview.isLoading} sub={`in the last ${range.label}`} />
          <Kpi label="On-time rate" value={fmt.percent(overview.data?.onTimeRate, 1)} loading={overview.isLoading} />
          <Kpi label="Avg fulfilment" value={fmt.minutes(overview.data?.averageFulfilmentMinutes)} loading={overview.isLoading} sub="Created → delivered" />
          <Kpi label="Failed attempts" value={fmt.int(overview.data?.failedInWindow)} loading={overview.isLoading} tone={(overview.data?.failedInWindow ?? 0) > 0 ? "amber" : "neutral"} />
          <Kpi label="Fleet utilisation" value={fmt.percent(util.data?.fleetUtilisation, 1)} loading={util.isLoading} sub="Avg share of time with work" />
        </section>

        <div className="grid gap-4 xl:grid-cols-2">
          <ChartCard title="Throughput" description={`Orders created and delivered per ${range.bucket}`} loading={trends.isLoading} rows={points}
            columns={[{ key: "label", label: "Bucket" }, { key: "created", label: "Created" }, { key: "delivered", label: "Delivered" }]}>
            <ResponsiveContainer>
              <AreaChart data={points} margin={{ left: 0, right: 12, top: 4 }}>
                <defs><linearGradient id="aDel" x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stopColor="var(--chart-1)" stopOpacity={0.28} /><stop offset="100%" stopColor="var(--chart-1)" stopOpacity={0} /></linearGradient></defs>
                <CartesianGrid {...gridProps} />
                <XAxis dataKey="label" {...axisProps} minTickGap={24} />
                <YAxis {...axisProps} width={34} allowDecimals={false} />
                <Tooltip {...tooltipStyle} />
                <Legend {...legendProps} />
                <Area type="monotone" dataKey="created" name="Created" stroke="var(--chart-2)" strokeWidth={2} fill="transparent" />
                <Area type="monotone" dataKey="delivered" name="Delivered" stroke="var(--chart-1)" strokeWidth={2} fill="url(#aDel)" />
              </AreaChart>
            </ResponsiveContainer>
          </ChartCard>

          <ChartCard title="On-time performance" description="Share of deliveries completed by their deadline" loading={trends.isLoading} rows={points}
            columns={[{ key: "label", label: "Bucket" }, { key: "onTimePct", label: "On time (%)" }, { key: "delivered", label: "Delivered" }]}>
            <ResponsiveContainer>
              <LineChart data={points} margin={{ left: 0, right: 12, top: 4 }}>
                <CartesianGrid {...gridProps} />
                <XAxis dataKey="label" {...axisProps} minTickGap={24} />
                <YAxis {...axisProps} width={38} domain={[0, 100]} unit="%" />
                <Tooltip {...tooltipStyle} formatter={(v) => (v == null ? "—" : `${v}%`)} />
                <Line type="monotone" dataKey="onTimePct" name="On time" stroke="var(--chart-1)" strokeWidth={2} dot={{ r: 4, strokeWidth: 2, fill: "var(--surface)" }} connectNulls activeDot={{ r: 5 }} />
              </LineChart>
            </ResponsiveContainer>
          </ChartCard>

          <ChartCard title="Average fulfilment time" description="Minutes from creation to delivery" loading={trends.isLoading} rows={points}
            columns={[{ key: "label", label: "Bucket" }, { key: "averageFulfilmentMinutes", label: "Minutes", format: (v) => (v == null ? "—" : String(v)) }]}>
            <ResponsiveContainer>
              <LineChart data={points} margin={{ left: 0, right: 12, top: 4 }}>
                <CartesianGrid {...gridProps} />
                <XAxis dataKey="label" {...axisProps} minTickGap={24} />
                <YAxis {...axisProps} width={38} unit="m" />
                <Tooltip {...tooltipStyle} formatter={(v) => (v == null ? "—" : `${v} min`)} />
                <Line type="monotone" dataKey="averageFulfilmentMinutes" name="Avg fulfilment" stroke="var(--chart-2)" strokeWidth={2} dot={{ r: 4, strokeWidth: 2, fill: "var(--surface)" }} connectNulls activeDot={{ r: 5 }} />
              </LineChart>
            </ResponsiveContainer>
          </ChartCard>

          <ChartCard title="Failed delivery attempts" description={`Failures recorded per ${range.bucket} (from the audit trail)`} loading={trends.isLoading} rows={points}
            columns={[{ key: "label", label: "Bucket" }, { key: "failed", label: "Failed" }]}>
            <ResponsiveContainer>
              <BarChart data={points} margin={{ left: 0, right: 12, top: 4 }} barCategoryGap={2}>
                <CartesianGrid {...gridProps} />
                <XAxis dataKey="label" {...axisProps} minTickGap={24} />
                <YAxis {...axisProps} width={34} allowDecimals={false} />
                <Tooltip {...tooltipStyle} />
                <Bar dataKey="failed" name="Failed" fill="var(--red)" radius={[4, 4, 0, 0]} maxBarSize={28} />
              </BarChart>
            </ResponsiveContainer>
          </ChartCard>

          <ChartCard title="Orders by status" description="Orders created in the selected range" loading={status.isLoading} rows={status.data}
            columns={[{ key: "status", label: "Status" }, { key: "count", label: "Orders" }]}>
            <ResponsiveContainer>
              <BarChart data={status.data?.map((s) => ({ ...s, label: fmt.humanise(s.status) }))} layout="vertical" margin={{ left: 8, right: 24 }} barCategoryGap={6}>
                <CartesianGrid stroke="var(--chart-grid)" horizontal={false} />
                <XAxis type="number" {...axisProps} allowDecimals={false} />
                <YAxis type="category" dataKey="label" {...axisProps} width={110} />
                <Tooltip {...tooltipStyle} />
                <Bar dataKey="count" name="Orders" fill="var(--chart-2)" radius={[0, 4, 4, 0]} maxBarSize={18} label={{ position: "right", fontSize: 10, fill: "var(--muted)" }} />
              </BarChart>
            </ResponsiveContainer>
          </ChartCard>

          <ChartCard title="Driver utilisation" description={util.data?.definition} loading={util.isLoading} rows={busiest} height={320}
            columns={[{ key: "callSign", label: "Driver" }, { key: "pct", label: "Utilisation (%)" }, { key: "delivered", label: "Delivered" }, { key: "assignments", label: "Assignments" }]}>
            <ResponsiveContainer>
              <BarChart data={busiest} layout="vertical" margin={{ left: 8, right: 30 }} barCategoryGap={4}>
                <CartesianGrid stroke="var(--chart-grid)" horizontal={false} />
                <XAxis type="number" domain={[0, 100]} unit="%" {...axisProps} />
                <YAxis type="category" dataKey="callSign" {...axisProps} width={64} />
                <Tooltip {...tooltipStyle} formatter={(v) => `${v}%`} />
                <Bar dataKey="pct" name="Utilisation" fill="var(--chart-1)" radius={[0, 4, 4, 0]} maxBarSize={14} />
              </BarChart>
            </ResponsiveContainer>
          </ChartCard>
        </div>

        <StrategyComparison />
      </div>
    </div>
  );
}

function StrategyComparison() {
  const scenarios = useQuery({ queryKey: ["scenarios"], queryFn: () => unwrap(api.GET("/api/v1/simulations/scenarios")), staleTime: Infinity });
  const [scenario, setScenario] = useState<ScenarioKind>("PeakHourSurge");
  const [seed, setSeed] = useState(42);
  const run = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/dispatch/strategies/compare", { body: { scenario, seed, ticks: 360 } })),
    onError: (e) => toast.error(describeError(e)),
  });
  const r = run.data?.results ?? [];
  const chart = r.map((x) => ({ strategy: fmt.humanise(x.strategy), onTime: x.onTimeRate == null ? 0 : Math.round(x.onTimeRate * 1000) / 10, pickupKm: x.averagePickupKm ?? 0, delivered: x.delivered }));
  return (
    <Card>
      <CardHeader title="Dispatch strategy comparison" description="Runs the deterministic simulator offline once per strategy on identical demand (same seed). No data is written."
        actions={<FlaskConical className="size-4 text-violet" />} />
      <div className="flex flex-wrap items-end gap-2 px-4 pb-4">
        <Select value={scenario} onChange={(e) => setScenario(e.target.value as ScenarioKind)} className="w-56" aria-label="Scenario">
          {scenarios.data?.map((s) => <option key={s.kind} value={s.kind}>{s.name}</option>)}
        </Select>
        <Input type="number" value={seed} onChange={(e) => setSeed(Number(e.target.value))} className="w-28" aria-label="Seed" />
        <Button variant="primary" loading={run.isPending} onClick={() => run.mutate()}>Run comparison</Button>
        {run.data && <Badge tone="violet">{run.data.simulatedHours} simulated hours · {run.data.ticks} ticks</Badge>}
      </div>
      {r.length > 0 && (
        <div className="grid gap-4 border-t border-border p-4 lg:grid-cols-[1.4fr_1fr]">
          <Table aria-label="Strategy results">
            <THead><TR><TH>Strategy</TH><TH>Delivered</TH><TH>On time</TH><TH>Avg delivery</TH><TH>Avg pickup</TH><TH>Pending at end</TH><TH>Utilisation</TH></TR></THead>
            <TBody>{r.map((x) => (
              <TR key={x.strategy}>
                <TD className="font-medium">{fmt.humanise(x.strategy)}</TD>
                <TD className="tabular">{x.delivered}</TD>
                <TD className="tabular">{fmt.percent(x.onTimeRate, 1)}</TD>
                <TD className="tabular">{fmt.minutes(x.averageDeliveryMinutes)}</TD>
                <TD className="tabular">{fmt.km(x.averagePickupKm)}</TD>
                <TD className="tabular">{x.pendingAtEnd}</TD>
                <TD className="tabular">{fmt.percent(x.averageUtilisation, 1)}</TD>
              </TR>
            ))}</TBody>
          </Table>
          <div className="h-56">
            <ResponsiveContainer>
              <BarChart data={chart} margin={{ left: 0, right: 8, top: 4 }} barCategoryGap="30%">
                <CartesianGrid {...gridProps} />
                <XAxis dataKey="strategy" {...axisProps} />
                <YAxis {...axisProps} width={38} unit="%" domain={[0, 100]} />
                <Tooltip {...tooltipStyle} formatter={(v) => `${v}%`} />
                <Bar dataKey="onTime" name="On-time rate" fill="var(--chart-1)" radius={[4, 4, 0, 0]} maxBarSize={48} label={{ position: "top", fontSize: 10, fill: "var(--muted)", formatter: (v: unknown) => `${v}%` }} />
              </BarChart>
            </ResponsiveContainer>
          </div>
          <ul className="text-[11px] text-faint lg:col-span-2">{run.data!.notes.map((n) => <li key={n}>• {n}</li>)}</ul>
        </div>
      )}
    </Card>
  );
}
