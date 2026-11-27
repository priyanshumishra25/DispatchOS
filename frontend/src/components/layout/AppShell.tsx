import { useEffect, useMemo, useState } from "react";
import { NavLink, Outlet, useNavigate, useSearchParams } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import { BarChart3, Boxes, Car, ClipboardList, Gauge, KanbanSquare, Map, Menu, ScrollText, Settings, Users, X } from "lucide-react";
import { cn } from "@/lib/utils";
import { operations } from "@/features/operations/store";
import { useShortcuts } from "@/hooks/useShortcuts";
import { Logo } from "./Logo";
import { TopBar } from "./TopBar";
import { OrderDrawer } from "@/features/orders/OrderDrawer";
import { DriverDrawer } from "@/features/drivers/DriverDrawer";
import { CreateOrderDialog } from "@/features/orders/CreateOrderDialog";
import { ShortcutsDialog } from "./ShortcutsDialog";
import { useMe, canDispatch } from "@/features/auth/auth";

const nav = [
  { to: "/", label: "Overview", icon: Gauge, key: "o" },
  { to: "/live", label: "Live Operations", icon: Map, key: "l" },
  { to: "/orders", label: "Orders", icon: ClipboardList, key: "r" },
  { to: "/drivers", label: "Drivers", icon: Users, key: "d" },
  { to: "/vehicles", label: "Vehicles", icon: Car, key: "v" },
  { to: "/dispatch", label: "Dispatch Board", icon: KanbanSquare, key: "b" },
  { to: "/analytics", label: "Analytics", icon: BarChart3, key: "a" },
  { to: "/audit", label: "Audit Trail", icon: ScrollText, key: "t" },
  { to: "/settings", label: "Settings", icon: Settings, key: "s" },
] as const;

export function AppShell() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { data: me } = useMe();
  const [params, setParams] = useSearchParams();
  const [mobileNav, setMobileNav] = useState(false);
  const [creating, setCreating] = useState(false);
  const [help, setHelp] = useState(false);

  // One live connection per signed-in session.
  useEffect(() => {
    void operations.start();
    return () => operations.stop();
  }, []);

  // Keep server-state caches coherent with the live stream (throttled list invalidation).
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | null = null;
    const touched = new Set<string>();
    const off = operations.onEvent((e) => {
      const order = (e.payload as { order?: { id: string } }).order;
      if (order) void qc.invalidateQueries({ queryKey: ["order", order.id] });
      const driver = (e.payload as { driver?: { id: string } }).driver;
      if (driver) void qc.invalidateQueries({ queryKey: ["driver", driver.id] });
      touched.add(e.type);
      timer ??= setTimeout(() => {
        timer = null;
        void qc.invalidateQueries({ queryKey: ["orders"] });
        void qc.invalidateQueries({ queryKey: ["drivers"] });
        if (touched.has("OperationalAlertCreated")) void qc.invalidateQueries({ queryKey: ["alerts"] });
        touched.clear();
      }, 1500);
    });
    return () => { off(); if (timer) clearTimeout(timer); };
  }, [qc]);

  const shortcuts = useMemo(() => {
    const map: Record<string, () => void> = { "?": () => setHelp(true) };
    for (const n of nav) map[`g ${n.key}`] = () => navigate(n.to);
    if (canDispatch(me)) map["n"] = () => setCreating(true);
    return map;
  }, [navigate, me]);
  useShortcuts(shortcuts);

  const orderId = params.get("order");
  const driverId = params.get("driver");
  const close = (key: string) => setParams((p) => { p.delete(key); return p; }, { replace: true });

  return (
    <div className="flex h-full">
      <aside className={cn("fixed inset-y-0 left-0 z-40 flex w-60 flex-col border-r border-border bg-surface transition-transform lg:static lg:translate-x-0", mobileNav ? "translate-x-0" : "-translate-x-full")}>
        <div className="flex h-14 items-center justify-between px-4">
          <Logo />
          <button className="rounded-md p-1 text-muted lg:hidden" onClick={() => setMobileNav(false)} aria-label="Close navigation"><X className="size-4" /></button>
        </div>
        <nav aria-label="Primary" className="flex-1 space-y-0.5 overflow-y-auto px-2.5 py-3">
          {nav.map(({ to, label, icon: Icon, key }) => (
            <NavLink key={to} to={to} end={to === "/"} onClick={() => setMobileNav(false)}
              className={({ isActive }) => cn("group flex h-9 items-center gap-2.5 rounded-lg px-2.5 text-[13.5px] font-medium transition-colors",
                isActive ? "bg-surface-3 text-text" : "text-muted hover:bg-surface-2 hover:text-text")}>
              {({ isActive }) => (<>
                <Icon className={cn("size-[17px]", isActive ? "text-accent" : "text-faint group-hover:text-muted")} />
                <span className="flex-1">{label}</span>
                <span className="hidden font-mono text-[10px] text-faint opacity-0 group-hover:opacity-100 lg:inline">G {key.toUpperCase()}</span>
              </>)}
            </NavLink>
          ))}
        </nav>
        <div className="m-3 rounded-xl border border-border bg-surface-2 p-3">
          <div className="flex items-center gap-2 text-xs font-medium"><Boxes className="size-3.5 text-violet" /> Simulated environment</div>
          <p className="mt-1 text-[11px] leading-relaxed text-faint">Fleet movement is generated by the deterministic simulator — not real GPS.</p>
        </div>
      </aside>
      {mobileNav && <div className="fixed inset-0 z-30 bg-black/50 lg:hidden" onClick={() => setMobileNav(false)} />}

      <div className="flex min-w-0 flex-1 flex-col">
        <TopBar onNewOrder={canDispatch(me) ? () => setCreating(true) : undefined} leading={
          <button className="rounded-md p-1.5 text-muted lg:hidden" onClick={() => setMobileNav(true)} aria-label="Open navigation"><Menu className="size-5" /></button>
        } />
        <main className="min-h-0 flex-1 overflow-y-auto">
          <Outlet />
        </main>
      </div>

      <OrderDrawer orderId={orderId} onClose={() => close("order")} />
      <DriverDrawer driverId={driverId} onClose={() => close("driver")} />
      <CreateOrderDialog open={creating} onOpenChange={setCreating} />
      <ShortcutsDialog open={help} onOpenChange={setHelp} shortcuts={[
        ...nav.map((n) => [`G then ${n.key.toUpperCase()}`, `Go to ${n.label}`] as [string, string]),
        ["N", "New order"], ["/", "Focus search"], ["?", "Show shortcuts"], ["Esc", "Close panel or dialog"],
      ]} />
    </div>
  );
}

/** Opens the order/driver drawers from anywhere via URL search params (deep-linkable). */
export function useOpenEntity() {
  const [, setParams] = useSearchParams();
  return {
    openOrder: (id: string) => setParams((p) => { p.set("order", id); p.delete("driver"); return p; }),
    openDriver: (id: string) => setParams((p) => { p.set("driver", id); p.delete("order"); return p; }),
  };
}
