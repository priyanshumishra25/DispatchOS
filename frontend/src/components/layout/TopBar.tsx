import type { ReactNode } from "react";
import { Bell, Building2, Check, LogOut, Moon, Plus, Sun, Keyboard } from "lucide-react";
import { useMutation } from "@tanstack/react-query";
import { toast } from "sonner";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/primitives";
import { DropdownContent, DropdownItem, DropdownLabel, DropdownMenu, DropdownSeparator, DropdownTrigger, Popover, PopoverContent, PopoverTrigger, Tooltip } from "@/components/ui/overlay";
import { useOps, operations, type ConnectionStatus } from "@/features/operations/store";
import { useLogout, useMe, canDispatch } from "@/features/auth/auth";
import { useTheme } from "@/hooks/useTheme";
import { api, describeError, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { cn } from "@/lib/utils";
import { SimulationControl } from "@/features/simulation/SimulationControl";
import { useOpenEntity } from "./AppShell";

export function TopBar({ leading, onNewOrder }: { leading?: ReactNode; onNewOrder?: () => void }) {
  const { data: me } = useMe();
  return (
    <header className="flex h-14 shrink-0 items-center gap-2 border-b border-border bg-surface/80 px-3 backdrop-blur sm:px-5">
      {leading}
      <div className="flex min-w-0 items-center gap-2 rounded-lg px-2 py-1 text-sm" title="Organisation (accounts belong to one organisation)">
        <Building2 className="size-4 shrink-0 text-faint" />
        <span className="truncate font-medium">{me?.organisation.name}</span>
      </div>
      <div className="flex-1" />
      <SimulationControl />
      <ConnectionIndicator />
      <Notifications />
      {onNewOrder && <Button variant="primary" size="sm" onClick={onNewOrder} className="hidden sm:inline-flex"><Plus /> New order</Button>}
      <UserMenu />
    </header>
  );
}

const statusMeta: Record<ConnectionStatus, { label: string; color: string; pulse?: boolean }> = {
  idle: { label: "Idle", color: "bg-faint" },
  connecting: { label: "Connecting", color: "bg-amber", pulse: true },
  connected: { label: "Live", color: "bg-green" },
  reconnecting: { label: "Reconnecting", color: "bg-amber", pulse: true },
  resyncing: { label: "Resyncing", color: "bg-blue", pulse: true },
  disconnected: { label: "Offline", color: "bg-red" },
};

export function ConnectionIndicator() {
  const status = useOps((s) => s.status);
  const latency = useOps((s) => s.latencyMs);
  const seq = useOps((s) => s.sequence);
  const dupes = useOps((s) => s.duplicatesIgnored);
  const gaps = useOps((s) => s.gapsRecovered);
  const resyncs = useOps((s) => s.resyncs);
  const m = statusMeta[status];
  return (
    <Tooltip content={<div className="grid gap-0.5 font-mono text-[11px]"><span>stream seq {seq}</span><span>latency {latency ?? "–"} ms</span><span>gaps recovered {gaps} · resyncs {resyncs}</span><span>duplicates ignored {dupes}</span></div>}>
      <div data-testid="connection-status" data-status={status} role="status" aria-live="polite" className="flex h-8 items-center gap-2 rounded-lg border border-border px-2.5 text-xs font-medium">
        <span className="relative flex size-2">
          {m.pulse && <span className={cn("absolute inline-flex h-full w-full animate-ping rounded-full opacity-60", m.color)} />}
          <span className={cn("relative inline-flex size-2 rounded-full", m.color)} />
        </span>
        <span className="hidden sm:inline">{m.label}</span>
      </div>
    </Tooltip>
  );
}

function Notifications() {
  const alerts = useOps((s) => s.alerts);
  const { data: me } = useMe();
  const { openOrder, openDriver } = useOpenEntity();
  const ack = useMutation({
    mutationFn: (id: string) => unwrap(api.POST("/api/v1/alerts/{id}/acknowledge", { params: { path: { id } } })),
    onSuccess: (_, id) => operations.dismissAlert(id),
    onError: (e) => toast.error(describeError(e)),
  });
  const critical = alerts.some((a) => a.severity === "Critical");
  return (
    <Popover>
      <PopoverTrigger asChild>
        <Button variant="ghost" size="icon-sm" aria-label={`Alerts (${alerts.length} open)`} className="relative">
          <Bell />
          {alerts.length > 0 && <span className={cn("absolute -top-0.5 -right-0.5 grid h-4 min-w-4 place-items-center rounded-full px-1 text-[10px] font-semibold text-accent-fg", critical ? "bg-red text-white" : "bg-accent-fill")}>{alerts.length > 99 ? "99+" : alerts.length}</span>}
        </Button>
      </PopoverTrigger>
      <PopoverContent className="w-96">
        <div className="flex items-center justify-between border-b border-border px-4 py-3">
          <p className="text-sm font-semibold">Operational alerts</p>
          <Badge>{alerts.length} open</Badge>
        </div>
        <ul className="max-h-[60vh] overflow-y-auto p-1.5">
          {alerts.length === 0 && <li className="px-3 py-8 text-center text-sm text-muted">No open alerts.</li>}
          {alerts.map((a) => (
            <li key={a.id} className="group flex gap-3 rounded-lg px-2.5 py-2 hover:bg-surface-2">
              <span className={cn("mt-1.5 size-2 shrink-0 rounded-full", a.severity === "Critical" ? "bg-red" : a.severity === "Warning" ? "bg-amber" : "bg-blue")} />
              <button className="min-w-0 flex-1 text-left" onClick={() => (a.orderId ? openOrder(a.orderId) : a.driverId && openDriver(a.driverId))}>
                <p className="truncate text-sm font-medium">{a.title}</p>
                <p className="line-clamp-2 text-xs text-muted">{a.message}</p>
                <p className="mt-0.5 text-[11px] text-faint">{fmt.relative(a.createdAt)}{a.isSimulated && " · simulated"}</p>
              </button>
              {canDispatch(me) && (
                <Tooltip content="Acknowledge">
                  <Button variant="ghost" size="icon-sm" aria-label={`Acknowledge ${a.title}`} onClick={() => ack.mutate(a.id)}><Check /></Button>
                </Tooltip>
              )}
            </li>
          ))}
        </ul>
      </PopoverContent>
    </Popover>
  );
}

function UserMenu() {
  const { data: me } = useMe();
  const logout = useLogout();
  const { theme, toggle } = useTheme();
  if (!me) return null;
  const initials = me.displayName.split(" ").map((p) => p[0]).slice(0, 2).join("");
  return (
    <DropdownMenu>
      <DropdownTrigger asChild>
        <button className="grid size-8 place-items-center rounded-full bg-surface-3 text-xs font-semibold text-text ring-1 ring-border hover:ring-border-strong" aria-label="Account menu">{initials}</button>
      </DropdownTrigger>
      <DropdownContent>
        <DropdownLabel>
          <span className="block text-sm font-medium text-text">{me.displayName}</span>
          <span className="block">{me.email}</span>
          <span className="mt-1 block">{me.roles.join(", ")}</span>
        </DropdownLabel>
        <DropdownSeparator />
        <DropdownItem onSelect={toggle}>{theme === "dark" ? <Sun /> : <Moon />}{theme === "dark" ? "Light mode" : "Dark mode"}</DropdownItem>
        <DropdownItem onSelect={() => window.dispatchEvent(new KeyboardEvent("keydown", { key: "?" }))}><Keyboard />Keyboard shortcuts</DropdownItem>
        <DropdownSeparator />
        <DropdownItem onSelect={() => logout.mutate()} className="text-red"><LogOut />Sign out</DropdownItem>
      </DropdownContent>
    </DropdownMenu>
  );
}
