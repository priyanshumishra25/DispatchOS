import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Activity, Database, Moon, Radio, Server, Sun, UserPlus } from "lucide-react";
import { toast } from "sonner";
import { PageHeader } from "@/components/common/PageHeader";
import { Badge, Card, CardHeader, Field, Input, Select, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { Button } from "@/components/ui/button";
import { api, describeError, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { useTheme } from "@/hooks/useTheme";
import { useMe, canAdminister } from "@/features/auth/auth";
import { useOps } from "@/features/operations/store";

export default function SettingsPage() {
  const { data: me } = useMe();
  const { theme, setTheme } = useTheme();
  return (
    <div className="pb-10">
      <PageHeader title="Settings" description="Appearance, account, team and system diagnostics." />
      <div className="grid gap-4 px-5 sm:px-8 xl:grid-cols-2">
        <Card>
          <CardHeader title="Appearance" />
          <div className="flex gap-2 px-4 pb-4">
            {(["dark", "light"] as const).map((t) => (
              <button key={t} onClick={() => setTheme(t)} aria-pressed={theme === t} className="flex flex-1 items-center gap-2 rounded-xl border border-border p-3 text-sm aria-pressed:border-accent/60">
                {t === "dark" ? <Moon className="size-4" /> : <Sun className="size-4" />}{t === "dark" ? "Dark (operations)" : "Light"}
              </button>
            ))}
          </div>
        </Card>
        <Card>
          <CardHeader title="Account" />
          <dl className="grid grid-cols-[120px_1fr] gap-y-2 px-4 pb-4 text-sm">
            <dt className="text-muted">Name</dt><dd>{me?.displayName}</dd>
            <dt className="text-muted">Email</dt><dd className="font-mono text-xs">{me?.email}</dd>
            <dt className="text-muted">Roles</dt><dd className="flex gap-1">{me?.roles.map((r) => <Badge key={r}>{r}</Badge>)}</dd>
            <dt className="text-muted">Organisation</dt><dd>{me?.organisation.name}</dd>
          </dl>
        </Card>
        <Diagnostics />
        {canAdminister(me) && <Team />}
      </div>
    </div>
  );
}

function Diagnostics() {
  const q = useQuery({ queryKey: ["diagnostics"], queryFn: () => unwrap(api.GET("/api/v1/health")), refetchInterval: 10_000 });
  const live = useQuery({ queryKey: ["health", "live"], queryFn: async () => (await fetch("/health/live")).ok, refetchInterval: 10_000 });
  const ready = useQuery({ queryKey: ["health", "ready"], queryFn: async () => (await fetch("/health/ready")).ok, refetchInterval: 10_000 });
  const ops = {
    seq: useOps((s) => s.sequence), status: useOps((s) => s.status), dupes: useOps((s) => s.duplicatesIgnored),
    gaps: useOps((s) => s.gapsRecovered), resyncs: useOps((s) => s.resyncs),
  };
  const d = q.data;
  const ok = (v?: boolean) => <Badge tone={v ? "green" : v === false ? "red" : "faint"} dot>{v ? "OK" : v === false ? "Failing" : "…"}</Badge>;
  return (
    <Card className="xl:col-span-2">
      <CardHeader title="System diagnostics" description="Liveness = process up. Readiness = dependencies reachable. Detail below is scoped to your organisation." actions={d && <Badge tone={d.status === "Healthy" ? "green" : "amber"} dot>{d.status}</Badge>} />
      {q.isLoading ? <Skeleton className="mx-4 mb-4 h-32" /> : d && (
        <div className="grid gap-3 px-4 pb-4 sm:grid-cols-2 lg:grid-cols-4">
          <Tile icon={<Server />} label="Liveness / readiness"><span className="flex gap-1.5">{ok(live.data)}{ok(ready.data)}</span></Tile>
          <Tile icon={<Database />} label="Database round-trip">{d.databaseLatencyMs.toFixed(1)} ms</Tile>
          <Tile icon={<Activity />} label="Outbox backlog">{d.outboxPending} pending · <span className={d.outboxParkedFailures ? "text-red" : ""}>{d.outboxParkedFailures} parked</span>{d.oldestPendingOutboxSeconds != null && <span className="block text-xs text-faint">oldest {d.oldestPendingOutboxSeconds}s</span>}</Tile>
          <Tile icon={<Radio />} label="Realtime relay">{d.relayListening ? "Listening" : "Not listening"}<span className="block text-xs text-faint">{d.relayEventsPublished.toLocaleString()} events · {d.signalRConnections} connections</span></Tile>
          <Tile label="Stream head (server)"><span className="font-mono">{d.streamHead}</span></Tile>
          <Tile label="This client"><span className="font-mono text-xs">seq {ops.seq} · {ops.status}</span><span className="block text-xs text-faint">{ops.gaps} gaps recovered · {ops.resyncs} resyncs · {ops.dupes} duplicates dropped</span></Tile>
          <Tile label="Workers in API process">{d.workersInProcess ? "Yes" : "No (separate worker service)"}</Tile>
          <Tile label="Server time">{fmt.time(d.serverTime)}</Tile>
          <div className="sm:col-span-2 lg:col-span-4">
            <p className="mb-1.5 text-xs font-medium text-muted">Worker leases</p>
            <Table><THead><TR><TH>Job</TH><TH>Owner</TH><TH>Expires</TH></TR></THead>
              <TBody>{d.leases.map((l) => <TR key={l.name}><TD className="font-mono text-xs">{l.name}</TD><TD className="font-mono text-xs text-muted">{l.owner}</TD><TD className="text-xs">{fmt.time(l.expiresAt)}</TD></TR>)}</TBody>
            </Table>
          </div>
        </div>
      )}
    </Card>
  );
}

function Tile({ icon, label, children }: { icon?: React.ReactNode; label: string; children: React.ReactNode }) {
  return <div className="rounded-xl border border-border p-3"><p className="mb-1 flex items-center gap-1.5 text-xs text-muted [&_svg]:size-3.5">{icon}{label}</p><div className="text-sm">{children}</div></div>;
}

function Team() {
  const qc = useQueryClient();
  const users = useQuery({ queryKey: ["users"], queryFn: () => unwrap(api.GET("/api/v1/auth/users")) });
  const [form, setForm] = useState({ email: "", displayName: "", role: "Dispatcher", password: "" });
  const create = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/auth/users", { body: form })),
    onSuccess: () => { toast.success("User created"); setForm({ email: "", displayName: "", role: "Dispatcher", password: "" }); void qc.invalidateQueries({ queryKey: ["users"] }); },
    onError: (e) => toast.error(describeError(e)),
  });
  return (
    <Card className="xl:col-span-2">
      <CardHeader title="Team" description="Administrator-provisioned accounts in your organisation." />
      <div className="grid gap-4 px-4 pb-4 lg:grid-cols-[1fr_320px]">
        <Table><THead><TR><TH>Name</TH><TH>Email</TH><TH>Role</TH><TH>Created</TH></TR></THead>
          <TBody>{users.data?.map((u) => <TR key={u.id}><TD>{u.displayName}</TD><TD className="font-mono text-xs">{u.email}</TD><TD>{u.roles.map((r) => <Badge key={r}>{r}</Badge>)}</TD><TD className="text-xs text-muted">{fmt.dateTime(u.createdAt)}</TD></TR>)}</TBody>
        </Table>
        <form className="grid gap-2.5 rounded-xl border border-border p-3" onSubmit={(e) => { e.preventDefault(); create.mutate(); }}>
          <p className="flex items-center gap-2 text-sm font-medium"><UserPlus className="size-4" />Add user</p>
          <Field label="Name" htmlFor="u-name"><Input id="u-name" value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} /></Field>
          <Field label="Email" htmlFor="u-email"><Input id="u-email" type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} /></Field>
          <Field label="Role" htmlFor="u-role"><Select id="u-role" value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value })}>{["Administrator", "Dispatcher", "Driver", "Viewer"].map((r) => <option key={r}>{r}</option>)}</Select></Field>
          <Field label="Initial password" htmlFor="u-pw" hint="12+ characters with upper, lower and a digit"><Input id="u-pw" type="password" autoComplete="new-password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} /></Field>
          <Button type="submit" variant="primary" loading={create.isPending}>Create user</Button>
        </form>
      </div>
    </Card>
  );
}
