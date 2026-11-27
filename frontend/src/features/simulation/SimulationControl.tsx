import { useState } from "react";
import { useMutation, useQuery } from "@tanstack/react-query";
import { FlaskConical, Pause, Play, RotateCcw, Square } from "lucide-react";
import { toast } from "sonner";
import { Button } from "@/components/ui/button";
import { Badge, Field, Input, Select } from "@/components/ui/primitives";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/overlay";
import { api, describeError, unwrap } from "@/lib/api";
import { useOps, operations } from "@/features/operations/store";
import { useMe, canDispatch } from "@/features/auth/auth";
import { simulatedNow } from "@/lib/domain";
import { useNow } from "@/hooks/useNow";
import { cn } from "@/lib/utils";
import type { ScenarioKind, SimulationStatus } from "@/types";
import { format } from "date-fns";

export function SimulationControl() {
  const sim = useOps((s) => s.simulation);
  const receivedAt = useOps((s) => s.simulationReceivedAt);
  const { data: me } = useMe();
  const now = useNow(1000);
  const simNow = simulatedNow(sim, receivedAt, now.getTime());
  const live = sim && sim.status !== "Stopped";
  return (
    <Popover>
      <PopoverTrigger asChild>
        <button data-testid="simulation-indicator" className={cn("flex h-8 items-center gap-2 rounded-lg border px-2.5 text-xs font-medium transition-colors",
          sim?.status === "Running" ? "border-violet/35 bg-violet/10 text-violet" : "border-border text-muted hover:text-text")}>
          <FlaskConical className="size-3.5" />
          <span className="hidden md:inline">{sim?.status === "Running" ? "Simulation running" : sim?.status === "Paused" ? "Simulation paused" : "Simulation"}</span>
          {live && simNow && <span className="hidden font-mono text-[11px] opacity-80 xl:inline">{format(simNow, "HH:mm")} sim · {sim.speed}×</span>}
        </button>
      </PopoverTrigger>
      <PopoverContent className="w-[340px] p-4">
        <SimulationPanel sim={sim} simNow={simNow} canControl={canDispatch(me)} />
      </PopoverContent>
    </Popover>
  );
}

function SimulationPanel({ sim, simNow, canControl }: { sim: SimulationStatus | null; simNow: Date | null; canControl: boolean }) {
  const scenarios = useQuery({ queryKey: ["scenarios"], queryFn: () => unwrap(api.GET("/api/v1/simulations/scenarios")), staleTime: Infinity });
  const [scenario, setScenario] = useState<ScenarioKind>("NormalOperations");
  const [seed, setSeed] = useState(42);
  const [speed, setSpeed] = useState(5);
  const [confirming, setConfirming] = useState(false);

  const act = useMutation({
    mutationFn: async (action: "start" | "pause" | "resume" | "stop" | "reset" | "speed") => {
      switch (action) {
        case "start": return unwrap(api.POST("/api/v1/simulations/start", { body: { scenario, seed, speed } }));
        case "pause": return unwrap(api.POST("/api/v1/simulations/pause"));
        case "resume": return unwrap(api.POST("/api/v1/simulations/resume"));
        case "stop": return unwrap(api.POST("/api/v1/simulations/stop"));
        case "speed": return unwrap(api.POST("/api/v1/simulations/speed", { body: { speed } }));
        case "reset": await unwrap(api.POST("/api/v1/simulations/reset")); return null;
      }
    },
    onSuccess: (result, action) => {
      setConfirming(false);
      if (result && typeof result === "object" && "runId" in result) operations.setSimulation(result as SimulationStatus);
      if (action === "start" || action === "reset") void operations.refresh();
      toast.success(`Simulation ${action === "speed" ? "speed changed" : action === "reset" ? "data reset" : action + (action.endsWith("e") ? "d" : "ed")}`);
    },
    onError: (e) => toast.error(describeError(e)),
  });

  const live = sim && sim.status !== "Stopped";
  const stats = (sim?.stats ?? {}) as Record<string, number>;
  const current = scenarios.data?.find((s) => s.kind === (live ? sim!.scenario : scenario));

  return (
    <div className="grid gap-4">
      <div className="flex items-center justify-between">
        <p className="text-sm font-semibold">Fleet simulation</p>
        {sim && <Badge tone={sim.status === "Running" ? "violet" : sim.status === "Paused" ? "amber" : "faint"} dot>{sim.status}</Badge>}
      </div>
      {live ? (
        <>
          <dl className="grid grid-cols-3 gap-2 text-center">
            <Stat label="Sim clock" value={simNow ? format(simNow, "HH:mm:ss") : "—"} />
            <Stat label="Tick" value={sim!.tick.toLocaleString()} />
            <Stat label="Seed" value={String(sim!.seed)} />
            <Stat label="Delivered" value={String(stats.delivered ?? 0)} />
            <Stat label="Failed" value={String(stats.failed ?? 0)} />
            <Stat label="Conflicts" value={String(stats.conflicts ?? 0)} />
          </dl>
          <p className="text-xs leading-relaxed text-muted"><span className="font-medium text-text">{current?.name}.</span> {current?.demonstrates}</p>
        </>
      ) : (
        <div className="grid gap-3">
          <Field label="Scenario" htmlFor="sim-scenario">
            <Select id="sim-scenario" value={scenario} onChange={(e) => setScenario(e.target.value as ScenarioKind)} disabled={!canControl}>
              {scenarios.data?.map((s) => <option key={s.kind} value={s.kind}>{s.name}</option>)}
            </Select>
          </Field>
          {current && <p className="text-xs leading-relaxed text-muted">{current.description}</p>}
          <Field label="Seed" htmlFor="sim-seed" hint="Same seed and scenario reproduce the same run.">
            <Input id="sim-seed" type="number" min={0} value={seed} onChange={(e) => setSeed(Number(e.target.value))} disabled={!canControl} />
          </Field>
        </div>
      )}
      {canControl && (
        <>
          <div>
            <p className="mb-1.5 text-xs font-medium text-muted">Speed</p>
            <div className="grid grid-cols-3 gap-1 rounded-lg border border-border bg-surface-2 p-0.5" role="radiogroup" aria-label="Simulation speed">
              {[1, 5, 10].map((s) => (
                <button key={s} role="radio" aria-checked={(live ? sim!.speed : speed) === s}
                  onClick={() => { setSpeed(s); if (live) setTimeout(() => act.mutate("speed")); }}
                  className={cn("rounded-md py-1 text-xs font-semibold", (live ? sim!.speed : speed) === s ? "bg-surface text-text shadow-sm" : "text-muted")}>{s}×</button>
              ))}
            </div>
            <p className="mt-1.5 text-[11px] text-faint">At 1× the simulated clock runs 10× faster than real time.</p>
          </div>
          <div className="flex flex-wrap gap-2">
            {!live && !confirming && <Button variant="primary" size="sm" onClick={() => setConfirming(true)}><Play />Start</Button>}
            {!live && confirming && (
              <div className="w-full rounded-lg border border-amber/30 bg-amber/8 p-3 text-xs text-amber">
                Starting replaces the previous simulated fleet, orders and alerts. Real data is not affected.
                <div className="mt-2 flex gap-2">
                  <Button variant="primary" size="sm" loading={act.isPending} onClick={() => act.mutate("start")}>Start simulation</Button>
                  <Button variant="ghost" size="sm" onClick={() => setConfirming(false)}>Cancel</Button>
                </div>
              </div>
            )}
            {sim?.status === "Running" && <Button size="sm" onClick={() => act.mutate("pause")} loading={act.isPending}><Pause />Pause</Button>}
            {sim?.status === "Paused" && <Button variant="primary" size="sm" onClick={() => act.mutate("resume")} loading={act.isPending}><Play />Resume</Button>}
            {live && <Button variant="outline" size="sm" onClick={() => act.mutate("stop")}><Square />Stop</Button>}
            {!live && sim && <Button variant="ghost" size="sm" onClick={() => { if (confirm("Delete all simulated data for this organisation?")) act.mutate("reset"); }}><RotateCcw />Reset data</Button>}
          </div>
        </>
      )}
      <p className="text-[11px] leading-relaxed text-faint">Synthetic movement along straight lines between Sydney zones. Not real GPS, not road routing.</p>
    </div>
  );
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-lg border border-border bg-surface-2 px-2 py-1.5">
      <dt className="text-[10px] tracking-wide text-faint uppercase">{label}</dt>
      <dd className="font-mono text-sm tabular">{value}</dd>
    </div>
  );
}
