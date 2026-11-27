import { useQuery } from "@tanstack/react-query";
import { Activity, AlarmClock, ArrowUpRight, Bell, CheckCircle2, Timer, Truck, Users } from "lucide-react";
import { Link } from "react-router";
import { Area, AreaChart, Legend, ResponsiveContainer, Tooltip as ReTooltip, XAxis, YAxis } from "recharts";
import { motion, AnimatePresence } from "motion/react";
import { Kpi } from "@/components/common/Kpi";
import { Card, CardHeader, EmptyState, Skeleton } from "@/components/ui/primitives";
import { FleetMap } from "@/components/map/FleetMap";
import { useOps } from "@/features/operations/store";
import { useLiveCounts } from "@/features/operations/selectors";
import { useOpenEntity } from "@/components/layout/AppShell";
import { api, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { cn } from "@/lib/utils";
import { useMe } from "@/features/auth/auth";

export default function OverviewPage() {
  const { data: me } = useMe();
  const counts = useLiveCounts();
  const ready = useOps((s) => s.ready);
  const drivers = useOps((s) => s.drivers);
  const orders = useOps((s) => s.orders);
  const feed = useOps((s) => s.feed);
  const alerts = useOps((s) => s.alerts);
  const { openOrder, openDriver } = useOpenEntity();
  const overview = useQuery({ queryKey: ["analytics", "overview", 24], queryFn: () => unwrap(api.GET("/api/v1/analytics/overview", { params: { query: { windowHours: 24 } } })), refetchInterval: 15_000 });
  const trend = useQuery({ queryKey: ["analytics", "trends", "overview"], queryFn: () => unwrap(api.GET("/api/v1/analytics/trends", { params: { query: { bucket: "hour" } } })), refetchInterval: 60_000 });

  return (
    <div className="grid gap-5 p-5 sm:p-8">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <p className="text-sm text-muted">Good {greeting()}, {me?.displayName.split(" ")[0]}</p>
          <h1 className="font-display text-[28px] font-semibold tracking-tight">Operations overview</h1>
        </div>
        <Link to="/live" className="inline-flex items-center gap-1.5 text-sm font-medium text-accent hover:underline">Open live operations <ArrowUpRight className="size-4" /></Link>
      </div>

      <section aria-label="Key metrics" className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
        <Kpi testId="kpi-active" label="Active deliveries" value={counts.active} icon={<Truck />} tone="accent" loading={!ready} sub={`${counts.pending} pending assignment`} />
        <Kpi testId="kpi-available" label="Available drivers" value={counts.available} icon={<Users />} loading={!ready} sub={`${counts.onDuty} on duty of ${counts.totalDrivers}`} />
        <Kpi testId="kpi-risk" label="Deliveries at risk" value={counts.atRisk} icon={<AlarmClock />} tone={counts.atRisk > 0 ? "amber" : "neutral"} loading={!ready} sub="Late or due within 15 min" />
        <Kpi label="Avg fulfilment" value={fmt.minutes(overview.data?.averageFulfilmentMinutes)} icon={<Timer />} loading={overview.isLoading} sub="Created → delivered, last 24 h" />
        <Kpi label="On-time rate" value={fmt.percent(overview.data?.onTimeRate, 1)} icon={<CheckCircle2 />} loading={overview.isLoading} sub={`${overview.data?.deliveredInWindow ?? 0} delivered, ${overview.data?.failedInWindow ?? 0} failed (24 h)`} />
        <Kpi label="Active alerts" value={overview.data?.openAlerts ?? alerts.length} icon={<Bell />} tone={alerts.some((a) => a.severity === "Critical") ? "red" : alerts.length ? "amber" : "neutral"} loading={!ready} sub={`${overview.data?.criticalAlerts ?? 0} critical`} />
      </section>

      <section className="grid gap-5 xl:grid-cols-[1.6fr_1fr]">
        <Card className="overflow-hidden">
          <CardHeader title="Fleet now" description={`${drivers.size} drivers · positions are simulated`} actions={<Link to="/live" className="text-xs text-muted hover:text-text">Expand</Link>} />
          <FleetMap className="h-[380px] border-t border-border" drivers={drivers} orders={orders} showStops={false} onSelectDriver={openDriver} />
        </Card>
        <Card className="flex flex-col">
          <CardHeader title="Live activity" description="Sequenced events from the operations stream" actions={<Activity className="size-4 text-accent" />} />
          <ol className="max-h-[380px] flex-1 overflow-y-auto border-t border-border px-2 py-2" aria-live="polite">
            {feed.length === 0 && <EmptyState title="Waiting for events" description="Resume the simulation or create an order to see live activity." />}
            <AnimatePresence initial={false} mode="sync">
              {feed.slice(0, 40).map((f) => (
                <motion.li key={f.id} initial={{ opacity: 0, backgroundColor: "var(--accent-soft)" }} animate={{ opacity: 1, backgroundColor: "rgba(0,0,0,0)" }} transition={{ duration: 0.6 }} className="flex items-center gap-3 rounded-lg px-2 py-1.5 hover:bg-surface-2">
                  <span className={cn("size-1.5 shrink-0 rounded-full", dotFor(f.type))} />
                  <button className="min-w-0 flex-1 truncate text-left text-[13px]" onClick={() => (f.orderId ? openOrder(f.orderId) : f.driverId && openDriver(f.driverId))}>{f.title}</button>
                  <span className="font-mono text-[10px] text-faint">#{f.sequence}</span>
                  <span className="w-14 text-right font-mono text-[11px] text-faint">{fmt.time(f.at)}</span>
                </motion.li>
              ))}
            </AnimatePresence>
          </ol>
        </Card>
      </section>

      <Card>
        <CardHeader title="Throughput · last 24 hours" description="Orders created and delivered per hour (persisted data)" actions={<Link to="/analytics" className="text-xs text-muted hover:text-text">Analytics</Link>} />
        <div className="h-48 px-2 pb-3">
          {trend.isLoading ? <Skeleton className="mx-2 h-full" /> : (
            <ResponsiveContainer width="100%" height="100%">
              <AreaChart data={trend.data?.points.map((p) => ({ t: fmt.shortTime(p.bucket), created: p.created, delivered: p.delivered }))} margin={{ left: 0, right: 12, top: 4 }}>
                <defs>
                  <linearGradient id="gDel" x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stopColor="var(--chart-1)" stopOpacity={0.3} /><stop offset="100%" stopColor="var(--chart-1)" stopOpacity={0} /></linearGradient>
                </defs>
                <XAxis dataKey="t" tick={{ fontSize: 10, fill: "var(--faint)" }} tickLine={false} axisLine={false} interval="preserveStartEnd" minTickGap={24} />
                <YAxis tick={{ fontSize: 10, fill: "var(--faint)" }} tickLine={false} axisLine={false} width={32} allowDecimals={false} />
                <ReTooltip contentStyle={{ background: "var(--surface)", border: "1px solid var(--border)", borderRadius: 10, fontSize: 12 }} />
                <Area type="monotone" dataKey="created" stroke="var(--chart-2)" fill="transparent" strokeWidth={2} name="Created" />
                <Area type="monotone" dataKey="delivered" stroke="var(--chart-1)" fill="url(#gDel)" strokeWidth={2} name="Delivered" />
                <Legend verticalAlign="top" align="right" height={24} iconType="plainline" wrapperStyle={{ fontSize: 11, color: "var(--muted)" }} />
              </AreaChart>
            </ResponsiveContainer>
          )}
        </div>
      </Card>
    </div>
  );
}

function greeting() {
  const h = new Date().getHours();
  return h < 12 ? "morning" : h < 18 ? "afternoon" : "evening";
}

function dotFor(type: string) {
  if (type === "DeliveryCompleted") return "bg-green";
  if (type === "OperationalAlertCreated" || type === "DeliveryDelayed") return "bg-amber";
  if (type.startsWith("Driver")) return "bg-blue";
  if (type === "SimulationStateChanged") return "bg-violet";
  return "bg-accent-fill";
}
