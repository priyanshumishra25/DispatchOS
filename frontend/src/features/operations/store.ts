import * as signalR from "@microsoft/signalr";
import { useSyncExternalStore } from "react";
import { api, unwrap } from "@/lib/api";
import type { Alert, Driver, Order, RealtimeEnvelope, SimulationStatus, Snapshot } from "@/types";

export type ConnectionStatus = "idle" | "connecting" | "connected" | "reconnecting" | "resyncing" | "disconnected";

export interface FeedItem {
  id: string;
  sequence: number;
  type: string;
  at: string;
  title: string;
  orderId?: string;
  driverId?: string;
}

export interface OpsState {
  status: ConnectionStatus;
  ready: boolean;
  sequence: number;
  orders: ReadonlyMap<string, Order>;
  drivers: ReadonlyMap<string, Driver>;
  alerts: readonly Alert[];
  simulation: SimulationStatus | null;
  simulationReceivedAt: number | null;
  feed: readonly FeedItem[];
  duplicatesIgnored: number;
  gapsRecovered: number;
  resyncs: number;
  lastEventAt: number | null;
  latencyMs: number | null;
}

const initial: OpsState = {
  status: "idle", ready: false, sequence: 0, orders: new Map(), drivers: new Map(), alerts: [], simulation: null,
  simulationReceivedAt: null, feed: [], duplicatesIgnored: 0, gapsRecovered: 0, resyncs: 0, lastEventAt: null, latencyMs: null,
};

type Listener = () => void;
type EventListener = (e: RealtimeEnvelope) => void;

/**
 * Client-side mirror of operational state.
 * - The server snapshot is authoritative; the event stream only advances it.
 * - Events carry a per-organisation, gap-free sequence: duplicates (seq ≤ current) are dropped,
 *   a gap (seq > current + 1) triggers catch-up via /realtime/events, and an unrecoverable gap
 *   (history pruned) triggers a full re-snapshot.
 * - After any reconnect the client reconciles with the server before trusting live events.
 */
export class OperationsStore {
  private state: OpsState = initial;
  private listeners = new Set<Listener>();
  private eventListeners = new Set<EventListener>();
  private hub: signalR.HubConnection | null = null;
  private buffer: RealtimeEnvelope[] = [];
  private syncing = false;
  private stopped = true;
  private pendingLocations = new Map<string, { lat: number; lng: number; ts: string }>();
  private locationFrame: number | null = null;
  private pingTimer: ReturnType<typeof setInterval> | null = null;
  private restartTimer: ReturnType<typeof setTimeout> | null = null;

  getState = () => this.state;

  subscribe = (l: Listener) => {
    this.listeners.add(l);
    return () => this.listeners.delete(l);
  };

  onEvent(l: EventListener) {
    this.eventListeners.add(l);
    return () => this.eventListeners.delete(l);
  }

  private set(patch: Partial<OpsState>) {
    this.state = { ...this.state, ...patch };
    this.listeners.forEach((l) => l());
  }

  async start() {
    if (!this.stopped) return;
    this.stopped = false;
    this.set({ status: "connecting" });
    const hub = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/operations", { withCredentials: true })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (ctx) => Math.min(30_000, [0, 1000, 2000, 5000, 10_000][ctx.previousRetryCount] ?? 15_000) })
      .configureLogging(signalR.LogLevel.Warning)
      .build();
    this.hub = hub;
    // Handlers are scoped to this hub instance: a stopped previous connection must not affect the current one.
    const current = () => this.hub === hub;

    hub.on("event", (e: RealtimeEnvelope) => current() && this.receive(e));
    hub.on("locations", (batch: LocationBatch) => current() && this.receiveLocations(batch));
    hub.on("heartbeat", (h: { head: number }) => {
      if (current() && this.state.ready && h.head > this.state.sequence && !this.syncing) void this.catchUp();
    });
    hub.onreconnecting(() => current() && this.set({ status: "reconnecting" }));
    hub.onreconnected(() => { if (current()) void this.resync("reconnected"); });
    hub.onclose(() => {
      if (!current()) return;
      this.set({ status: "disconnected" });
      if (!this.stopped) this.restartTimer = setTimeout(() => void this.connect(), 5000);
    });
    await this.connect();
    this.pingTimer = setInterval(() => void this.ping(), 10_000);
  }

  stop() {
    this.stopped = true;
    if (this.pingTimer) clearInterval(this.pingTimer);
    if (this.restartTimer) clearTimeout(this.restartTimer);
    const hub = this.hub;
    this.hub = null;
    void hub?.stop();
    this.state = initial;
    this.listeners.forEach((l) => l());
  }

  /** Re-load everything from the server (e.g. after a simulation reset replaced the fleet). */
  refresh() {
    return this.resync("manual");
  }

  private async connect() {
    if (!this.hub || this.stopped || this.hub.state !== signalR.HubConnectionState.Disconnected) return;
    try {
      // Subscribe first, then snapshot: events arriving meanwhile are buffered and reconciled.
      await this.hub.start();
      await this.resync("connected");
    } catch {
      this.set({ status: "disconnected" });
      if (!this.stopped) this.restartTimer = setTimeout(() => void this.connect(), 5000);
    }
  }

  private async ping() {
    if (this.hub?.state !== signalR.HubConnectionState.Connected) return;
    const t = performance.now();
    try {
      await this.hub.invoke("Ping");
      this.set({ latencyMs: Math.round(performance.now() - t) });
    } catch { /* surfaced via connection status */ }
  }

  private async resync(reason: "connected" | "reconnected" | "manual" | "gap") {
    if (this.syncing) return;
    this.syncing = true;
    this.set({ status: this.state.ready ? "resyncing" : this.state.status });
    try {
      if (this.state.ready && reason !== "manual") {
        const recovered = await this.tryCatchUp();
        if (recovered) return;
      }
      const snap = await unwrap(api.GET("/api/v1/realtime/snapshot"));
      this.applySnapshot(snap);
      if (reason !== "connected") this.set({ resyncs: this.state.resyncs + 1 });
    } catch {
      this.set({ status: "disconnected" });
    } finally {
      this.syncing = false;
      if (this.hub?.state === signalR.HubConnectionState.Connected) this.set({ status: "connected" });
      this.drainBuffer();
    }
  }

  private async catchUp() {
    if (this.syncing) return;
    this.syncing = true;
    try {
      if (!(await this.tryCatchUp())) {
        const snap = await unwrap(api.GET("/api/v1/realtime/snapshot"));
        this.applySnapshot(snap);
        this.set({ resyncs: this.state.resyncs + 1 });
      }
    } finally {
      this.syncing = false;
      this.drainBuffer();
    }
  }

  /** Fetches missed events in order. Returns false when the server says a re-snapshot is needed. */
  private async tryCatchUp(): Promise<boolean> {
    for (let i = 0; i < 20; i++) {
      const page = await unwrap(api.GET("/api/v1/realtime/events", { params: { query: { after: this.state.sequence, limit: 500 } } }));
      if (page.resetRequired) return false;
      for (const e of page.events as unknown as RealtimeEnvelope[]) this.apply(e);
      if (this.state.sequence >= page.head) {
        this.set({ gapsRecovered: this.state.gapsRecovered + 1 });
        return true;
      }
    }
    return false;
  }

  private applySnapshot(s: Snapshot) {
    const orders = new Map(s.orders.map((o) => [o.id, o]));
    const drivers = new Map(s.drivers.map((d) => [d.id, d]));
    this.set({
      ready: true, sequence: s.sequence, orders, drivers, alerts: s.openAlerts, simulation: s.simulation ?? null,
      simulationReceivedAt: Date.now(),
    });
  }

  private receive(e: RealtimeEnvelope) {
    if (!this.state.ready || this.syncing) {
      this.buffer.push(e);
      return;
    }
    if (e.sequence <= this.state.sequence) {
      this.set({ duplicatesIgnored: this.state.duplicatesIgnored + 1 });
      return;
    }
    if (e.sequence > this.state.sequence + 1) {
      this.buffer.push(e);
      void this.catchUp();
      return;
    }
    this.apply(e);
  }

  private drainBuffer() {
    const pending = this.buffer.sort((a, b) => a.sequence - b.sequence);
    this.buffer = [];
    for (const e of pending) this.receive(e);
  }

  private apply(e: RealtimeEnvelope) {
    if (e.sequence !== this.state.sequence + 1) {
      if (e.sequence <= this.state.sequence) this.set({ duplicatesIgnored: this.state.duplicatesIgnored + 1 });
      return;
    }
    const p = e.payload as Record<string, unknown>;
    const patch: Partial<OpsState> = { sequence: e.sequence, lastEventAt: Date.now() };

    const order = p.order as Order | undefined;
    if (order) {
      const current = this.state.orders.get(order.id);
      if (!current || order.version >= current.version) {
        const next = new Map(this.state.orders);
        next.set(order.id, order);
        patch.orders = next;
      }
    }
    const driver = p.driver as Driver | undefined;
    if (driver) {
      const current = this.state.drivers.get(driver.id);
      // Keep the freshest position: location batches may be newer than the driver snapshot in the event.
      const merged = current && current.lastLocationUpdate && (!driver.lastLocationUpdate || current.lastLocationUpdate > driver.lastLocationUpdate)
        ? { ...driver, lastKnownLatitude: current.lastKnownLatitude, lastKnownLongitude: current.lastKnownLongitude, lastLocationUpdate: current.lastLocationUpdate }
        : driver;
      const next = new Map(this.state.drivers);
      next.set(driver.id, merged);
      patch.drivers = next;
    }
    if (e.type === "OperationalAlertCreated" && p.alert) patch.alerts = [p.alert as Alert, ...this.state.alerts].slice(0, 100);
    if (e.type === "SimulationStateChanged") {
      const sim = p as unknown as { runId: string; status: SimulationStatus["status"]; speed: number; tick: number; scenario: SimulationStatus["scenario"] };
      const replacedFleet = this.state.simulation?.runId !== sim.runId;
      if (replacedFleet) {
        // A new run replaced the simulated dataset: reconcile from scratch after applying this event.
        this.set(patch);
        queueMicrotask(() => void this.refresh());
        this.emit(e);
        return;
      }
      patch.simulation = { ...this.state.simulation!, status: sim.status, speed: sim.speed };
      patch.simulationReceivedAt = Date.now();
    }
    patch.feed = [toFeed(e), ...this.state.feed].slice(0, 60);
    this.set(patch);
    this.emit(e);
  }

  private emit(e: RealtimeEnvelope) {
    this.eventListeners.forEach((l) => l(e));
  }

  /** Location batches are latest-wins and coalesced into one render per animation frame. */
  private receiveLocations(batch: LocationBatch) {
    for (const l of batch.locations) this.pendingLocations.set(l.driverId, { lat: l.latitude, lng: l.longitude, ts: l.timestamp });
    if (batch.simulation && this.state.simulation && batch.simulation.runId === this.state.simulation.runId) {
      this.set({
        simulation: { ...this.state.simulation, tick: batch.simulation.tick, simulatedTime: batch.simulation.simulatedTime, speed: batch.simulation.speed, status: batch.simulation.status as SimulationStatus["status"] },
        simulationReceivedAt: Date.now(),
      });
    }
    if (this.locationFrame != null) return;
    this.locationFrame = requestAnimationFrame(() => {
      this.locationFrame = null;
      if (this.pendingLocations.size === 0) return;
      const next = new Map(this.state.drivers);
      for (const [id, loc] of this.pendingLocations) {
        const d = next.get(id);
        if (d && (!d.lastLocationUpdate || loc.ts >= d.lastLocationUpdate))
          next.set(id, { ...d, lastKnownLatitude: loc.lat, lastKnownLongitude: loc.lng, lastLocationUpdate: loc.ts });
      }
      this.pendingLocations.clear();
      this.set({ drivers: next });
    });
  }

  /** Applies a server response optimistically-confirmed by the client (e.g. after a mutation). */
  upsertOrder(o: Order) {
    const current = this.state.orders.get(o.id);
    if (current && current.version > o.version) return;
    const next = new Map(this.state.orders);
    next.set(o.id, o);
    this.set({ orders: next });
  }

  upsertDriver(d: Driver) {
    const current = this.state.drivers.get(d.id);
    if (current && current.version > d.version) return;
    const next = new Map(this.state.drivers);
    next.set(d.id, { ...d, lastKnownLatitude: current?.lastKnownLatitude ?? d.lastKnownLatitude, lastKnownLongitude: current?.lastKnownLongitude ?? d.lastKnownLongitude });
    this.set({ drivers: next });
  }

  dismissAlert(id: string) {
    this.set({ alerts: this.state.alerts.filter((a) => a.id !== id) });
  }

  setSimulation(sim: SimulationStatus | null) {
    this.set({ simulation: sim, simulationReceivedAt: Date.now() });
  }
}

interface LocationBatch {
  generatedAt: string;
  locations: { driverId: string; latitude: number; longitude: number; timestamp: string }[];
  simulation?: { runId: string; tick: number; status: string; speed: number; simulatedTime: string } | null;
}

function toFeed(e: RealtimeEnvelope): FeedItem {
  const p = e.payload as Record<string, unknown>;
  const order = p.order as Order | undefined;
  const driver = p.driver as Driver | undefined;
  const ref = order?.referenceNumber;
  const title = (() => {
    switch (e.type) {
      case "OrderCreated": return `${ref} created`;
      case "OrderAssigned": return `${ref} assigned`;
      case "OrderStatusChanged": return `${ref} → ${String(p.to).replace(/([a-z])([A-Z])/g, "$1 $2")}`;
      case "DeliveryCompleted": return `${ref} delivered${p.onTime === false ? " (late)" : ""}`;
      case "DeliveryDelayed": return `${ref} is late`;
      case "DriverAvailabilityChanged": return `${driver?.callSign} is ${String(p.to).replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase()}`;
      case "DriverUpdated": return `${driver?.callSign} updated`;
      case "OperationalAlertCreated": return (p.alert as Alert).title;
      case "SimulationStateChanged": return `Simulation ${String(p.status).toLowerCase()}`;
      default: return e.type;
    }
  })();
  return { id: e.eventId, sequence: e.sequence, type: e.type, at: e.occurredAt, title, orderId: order?.id, driverId: driver?.id };
}

export const operations = new OperationsStore();

export function useOps<T>(selector: (s: OpsState) => T): T {
  return useSyncExternalStore(operations.subscribe, () => selector(operations.getState()));
}
