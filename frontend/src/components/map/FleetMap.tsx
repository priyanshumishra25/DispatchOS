import { useEffect, useRef, useState } from "react";
import * as maplibregl from "maplibre-gl";
import type { GeoJSONSource, Map as MlMap } from "maplibre-gl";
// MapLibre 6 runs its tile worker from a separate ES module; let Vite emit it as an asset and point MapLibre at it.
import workerUrl from "maplibre-gl/dist/maplibre-gl-worker.mjs?url";
import type { FeatureCollection, Feature, Point, LineString } from "geojson";
import { useTheme } from "@/hooks/useTheme";
import { cn } from "@/lib/utils";
import { driverStatusMeta, isOpen } from "@/lib/domain";
import type { Driver, DriverAvailability, Order } from "@/types";

maplibregl.setWorkerUrl(workerUrl);

const STYLES = {
  dark: "https://basemaps.cartocdn.com/gl/dark-matter-gl-style/style.json",
  light: "https://basemaps.cartocdn.com/gl/positron-gl-style/style.json",
};
const SYDNEY: [[number, number], [number, number]] = [[150.95, -33.95], [151.28, -33.76]];

export interface FleetMapProps {
  drivers: ReadonlyMap<string, Driver>;
  orders: ReadonlyMap<string, Order>;
  selectedOrderId?: string | null;
  selectedDriverId?: string | null;
  onSelectDriver?: (id: string) => void;
  onSelectOrder?: (id: string) => void;
  showStops?: boolean;
  statusFilter?: ReadonlySet<DriverAvailability>;
  interactive?: boolean;
  className?: string;
}

function driverFeatures(drivers: ReadonlyMap<string, Driver>, filter?: ReadonlySet<DriverAvailability>, selected?: string | null): FeatureCollection<Point> {
  const features: Feature<Point>[] = [];
  for (const d of drivers.values()) {
    if (d.lastKnownLatitude == null || d.lastKnownLongitude == null) continue;
    if (filter && filter.size > 0 && !filter.has(d.availabilityStatus)) continue;
    features.push({
      type: "Feature",
      id: d.id,
      geometry: { type: "Point", coordinates: [d.lastKnownLongitude, d.lastKnownLatitude] },
      properties: { id: d.id, callSign: d.callSign, status: d.availabilityStatus, load: d.activeAssignmentCount, selected: d.id === selected },
    });
  }
  return { type: "FeatureCollection", features };
}

function stopFeatures(orders: ReadonlyMap<string, Order>, show: boolean, selectedOrder?: string | null, selectedDriver?: string | null): FeatureCollection<Point> {
  const features: Feature<Point>[] = [];
  for (const o of orders.values()) {
    const focused = o.id === selectedOrder || (!!selectedDriver && o.assignedDriverId === selectedDriver);
    if (!isOpen(o) || (!show && !focused)) continue;
    const loaded = o.status === "PickedUp" || o.status === "InTransit";
    if (!loaded) features.push({ type: "Feature", geometry: { type: "Point", coordinates: [o.pickup.longitude, o.pickup.latitude] }, properties: { orderId: o.id, kind: "pickup", focused, priority: o.priority } });
    features.push({ type: "Feature", geometry: { type: "Point", coordinates: [o.dropoff.longitude, o.dropoff.latitude] }, properties: { orderId: o.id, kind: "dropoff", focused, priority: o.priority } });
  }
  return { type: "FeatureCollection", features };
}

function pathFeatures(orders: ReadonlyMap<string, Order>, drivers: ReadonlyMap<string, Driver>, selectedOrder?: string | null): FeatureCollection<LineString> {
  const o = selectedOrder ? orders.get(selectedOrder) : undefined;
  if (!o || !isOpen(o)) return { type: "FeatureCollection", features: [] };
  const coords: [number, number][] = [];
  const d = o.assignedDriverId ? drivers.get(o.assignedDriverId) : undefined;
  if (d?.lastKnownLatitude != null && d.lastKnownLongitude != null) coords.push([d.lastKnownLongitude, d.lastKnownLatitude]);
  if (o.status !== "PickedUp" && o.status !== "InTransit") coords.push([o.pickup.longitude, o.pickup.latitude]);
  coords.push([o.dropoff.longitude, o.dropoff.latitude]);
  return { type: "FeatureCollection", features: coords.length > 1 ? [{ type: "Feature", geometry: { type: "LineString", coordinates: coords }, properties: {} }] : [] };
}

const statusColor: maplibregl.ExpressionSpecification = [
  "match", ["get", "status"],
  ...Object.entries(driverStatusMeta).flatMap(([k, v]) => [k, v.color]),
  "#888",
] as unknown as maplibregl.ExpressionSpecification;

export function FleetMap(props: FleetMapProps) {
  const { drivers, orders, selectedOrderId, selectedDriverId, showStops = true, statusFilter, interactive = true, className } = props;
  const container = useRef<HTMLDivElement>(null);
  const mapRef = useRef<MlMap | null>(null);
  const loaded = useRef(false);
  const frame = useRef<number | null>(null);
  const latest = useRef(props);
  latest.current = props;
  const { theme } = useTheme();
  const [failed, setFailed] = useState(false);

  // Create the map once; re-create layers whenever the style changes (theme switch).
  useEffect(() => {
    if (!container.current) return;
    const map = new maplibregl.Map({
      container: container.current,
      style: STYLES[theme],
      bounds: SYDNEY,
      fitBoundsOptions: { padding: 24 },
      attributionControl: { compact: true },
      interactive,
      dragRotate: false,
      pitchWithRotate: false,
    });
    mapRef.current = map;
    if (interactive) map.addControl(new maplibregl.NavigationControl({ showCompass: false }), "bottom-right");
    map.on("error", (e) => { if (!loaded.current && /style|fetch/i.test(String(e.error?.message))) setFailed(true); });
    map.on("style.load", () => {
      addLayers(map);
      loaded.current = true;
      setFailed(false);
      push();
    });

    if (interactive) {
      map.on("click", "clusters", async (e) => {
        const f = map.queryRenderedFeatures(e.point, { layers: ["clusters"] })[0];
        const src = map.getSource("drivers") as GeoJSONSource;
        const zoom = await src.getClusterExpansionZoom(f?.properties?.cluster_id as number);
        map.easeTo({ center: (f!.geometry as Point).coordinates as [number, number], zoom });
      });
      map.on("click", "drivers", (e) => { const id = e.features?.[0]?.properties?.id as string | undefined; if (id) latest.current.onSelectDriver?.(id); });
      map.on("click", "stops", (e) => { const id = e.features?.[0]?.properties?.orderId as string | undefined; if (id) latest.current.onSelectOrder?.(id); });
      for (const layer of ["clusters", "drivers", "stops"]) {
        map.on("mouseenter", layer, () => (map.getCanvas().style.cursor = "pointer"));
        map.on("mouseleave", layer, () => (map.getCanvas().style.cursor = ""));
      }
    }
    return () => { loaded.current = false; map.remove(); mapRef.current = null; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [interactive]);

  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;
    loaded.current = false;
    map.setStyle(STYLES[theme]);
  }, [theme]);

  function push() {
    if (frame.current != null) return;
    frame.current = requestAnimationFrame(() => {
      frame.current = null;
      const map = mapRef.current;
      if (!map || !loaded.current) return;
      const p = latest.current;
      (map.getSource("drivers") as GeoJSONSource | undefined)?.setData(driverFeatures(p.drivers, p.statusFilter, p.selectedDriverId));
      (map.getSource("stops") as GeoJSONSource | undefined)?.setData(stopFeatures(p.orders, p.showStops ?? true, p.selectedOrderId, p.selectedDriverId));
      (map.getSource("path") as GeoJSONSource | undefined)?.setData(pathFeatures(p.orders, p.drivers, p.selectedOrderId));
    });
  }

  useEffect(push, [drivers, orders, selectedOrderId, selectedDriverId, showStops, statusFilter]);

  // Fly to a newly selected driver.
  useEffect(() => {
    const d = selectedDriverId ? latest.current.drivers.get(selectedDriverId) : undefined;
    if (d?.lastKnownLatitude != null && d.lastKnownLongitude != null)
      mapRef.current?.easeTo({ center: [d.lastKnownLongitude, d.lastKnownLatitude], zoom: Math.max(mapRef.current.getZoom(), 12.5), duration: 600 });
  }, [selectedDriverId]);

  return (
    <div className={cn("relative", className)}>
      <div ref={container} className="h-full w-full" data-testid="fleet-map" />
      {failed && (
        <div className="absolute inset-0 grid place-items-center bg-surface-2 text-center text-xs text-muted">
          <p className="max-w-xs">The basemap could not be loaded (network). Fleet data is still live in the lists.</p>
        </div>
      )}
      {selectedOrderId && (
        <div className="pointer-events-none absolute top-3 left-3 rounded-lg border border-border bg-surface/90 px-2.5 py-1.5 text-[11px] text-muted backdrop-blur">
          Dashed line: straight-line path between stops — <span className="text-text">not a road route</span>.
        </div>
      )}
    </div>
  );
}

function addLayers(map: MlMap) {
  map.addSource("drivers", { type: "geojson", data: { type: "FeatureCollection", features: [] }, cluster: true, clusterRadius: 38, clusterMaxZoom: 12 });
  map.addSource("stops", { type: "geojson", data: { type: "FeatureCollection", features: [] } });
  map.addSource("path", { type: "geojson", data: { type: "FeatureCollection", features: [] } });

  map.addLayer({ id: "path", type: "line", source: "path", paint: { "line-color": "#c8f560", "line-width": 2, "line-dasharray": [2, 2], "line-opacity": 0.9 } });
  map.addLayer({
    id: "stops", type: "circle", source: "stops",
    paint: {
      "circle-radius": ["case", ["get", "focused"], 6, 3],
      "circle-color": ["case", ["==", ["get", "kind"], "pickup"], "#7db6ff", ["match", ["get", "priority"], "Urgent", "#f2675a", "High", "#f4b13f", "#a19d93"]],
      "circle-opacity": ["case", ["get", "focused"], 1, 0.55],
      "circle-stroke-width": ["case", ["get", "focused"], 2, 0],
      "circle-stroke-color": "#0c0d0f",
    },
  });
  map.addLayer({
    id: "clusters", type: "circle", source: "drivers", filter: ["has", "point_count"],
    paint: { "circle-color": "#21242a", "circle-stroke-color": "#c8f560", "circle-stroke-width": 1.5, "circle-radius": ["step", ["get", "point_count"], 14, 10, 18, 25, 22] },
  });
  map.addLayer({
    id: "cluster-count", type: "symbol", source: "drivers", filter: ["has", "point_count"],
    layout: { "text-field": ["get", "point_count_abbreviated"], "text-size": 11, "text-font": ["Open Sans Bold", "Arial Unicode MS Bold"] },
    paint: { "text-color": "#f2efe7" },
  });
  map.addLayer({
    id: "drivers", type: "circle", source: "drivers", filter: ["!", ["has", "point_count"]],
    paint: {
      "circle-radius": ["case", ["get", "selected"], 9, 6.5],
      "circle-color": statusColor,
      "circle-stroke-color": ["case", ["get", "selected"], "#ffffff", "#0c0d0f"],
      "circle-stroke-width": ["case", ["get", "selected"], 2.5, 1.5],
    },
  });
  map.addLayer({
    id: "driver-labels", type: "symbol", source: "drivers", filter: ["!", ["has", "point_count"]], minzoom: 12,
    layout: { "text-field": ["get", "callSign"], "text-size": 10, "text-offset": [0, 1.3], "text-font": ["Open Sans Semibold", "Arial Unicode MS Bold"] },
    paint: { "text-color": "#f2efe7", "text-halo-color": "#0c0d0f", "text-halo-width": 1.2 },
  });
}
