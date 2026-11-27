// k6 load test for DispatchOS. Run against a local stack (see docs/performance.md):
//   docker run --rm -i --add-host=host.docker.internal:host-gateway -e BASE_URL=http://host.docker.internal:8080 \
//     -e DEMO_PASSWORD=... -v "$PWD/loadtest:/scripts" grafana/k6:1.4.2 run /scripts/dispatchos.js
import http from "k6/http";
import { check, group, sleep } from "k6";
import { Counter, Rate, Trend } from "k6/metrics";

const BASE = __ENV.BASE_URL || "http://localhost:8080";
const PASSWORD = __ENV.DEMO_PASSWORD;
const DISPATCHERS = ["dispatcher@harbourcity.demo", "dispatcher2@harbourcity.demo"];

const unexpected = new Rate("unexpected_responses");
const conflicts = new Counter("assignment_conflicts");
const assigned = new Counter("assignments_created");
const readLatency = new Trend("read_latency", true);

export const options = {
  scenarios: {
    dashboard_reads: { executor: "constant-vus", vus: 10, duration: __ENV.DURATION || "2m", exec: "dashboard" },
    order_creation: { executor: "constant-arrival-rate", rate: 5, timeUnit: "1s", duration: __ENV.DURATION || "2m", preAllocatedVUs: 10, exec: "createOrders" },
    assignment_contention: { executor: "per-vu-iterations", vus: 10, iterations: 20, startTime: "10s", exec: "contend" },
  },
  thresholds: {
    "read_latency": ["p(95)<250"],
    "http_req_duration{kind:write}": ["p(95)<500"],
    "unexpected_responses": ["rate<0.01"],
    "checks": ["rate>0.99"],
  },
};

function login(email) {
  const jar = http.cookieJar();
  http.get(`${BASE}/api/v1/auth/csrf`);
  let token = jar.cookiesForURL(BASE)["XSRF-TOKEN"][0];
  const res = http.post(`${BASE}/api/v1/auth/login`, JSON.stringify({ email, password: PASSWORD }),
    { headers: { "Content-Type": "application/json", "X-XSRF-TOKEN": token } });
  if (res.status !== 200) throw new Error(`login failed ${res.status}`);
  const cookies = jar.cookiesForURL(BASE);
  return { cookies: Object.fromEntries(Object.entries(cookies).map(([k, v]) => [k, v[0]])), token: cookies["XSRF-TOKEN"][0] };
}

// Log in once per dispatcher (login is rate-limited by design) and share the sessions across VUs,
// as real dispatchers keep one session open.
function session(data) {
  // k6 resets each VU's cookie jar at the start of every iteration, so re-apply the shared session.
  const s = data.sessions[__VU % data.sessions.length];
  const jar = http.cookieJar();
  for (const [name, value] of Object.entries(s.cookies)) jar.set(BASE, name, value);
  return { "Content-Type": "application/json", "X-XSRF-TOKEN": s.token };
}

export function setup() {
  if (!PASSWORD) throw new Error("Set DEMO_PASSWORD");
  const sessions = DISPATCHERS.map((email) => { http.cookieJar().clear(BASE); return login(email); });
  const h = { "Content-Type": "application/json", "X-XSRF-TOKEN": sessions[0].token };
  // A pool of eligible drivers: the simulated fleet must be running (or on duty).
  const drivers = http.get(`${BASE}/api/v1/drivers?Status=Available&Status=Assigned&PageSize=50`, { headers: h }).json("items");
  return { sessions, driverIds: drivers.map((d) => d.id) };
}

export function dashboard(data) {
  const h = session(data);
  group("dashboard", () => {
    for (const url of ["/api/v1/realtime/snapshot", "/api/v1/analytics/overview", "/api/v1/orders?PageSize=25", "/api/v1/drivers?PageSize=25", "/api/v1/alerts?open=true"]) {
      const r = http.get(`${BASE}${url}`, { headers: h, tags: { kind: "read", endpoint: url.split("?")[0] } });
      readLatency.add(r.timings.duration, { endpoint: url.split("?")[0] });
      unexpected.add(r.status !== 200);
      check(r, { "read 200": (x) => x.status === 200 });
    }
  });
  sleep(1);
}

function newOrder() {
  return {
    customerName: `Load ${__VU}-${__ITER}`, priority: "Normal", weightKg: 3, notes: null, referenceNumber: null, scheduledPickupAt: null,
    deliverBy: new Date(Date.now() + 2 * 3600_000).toISOString(),
    pickup: { address: "1 George St, Sydney NSW", latitude: -33.8735, longitude: 151.207, zone: "Sydney CBD" },
    dropoff: { address: "10 Crown St, Surry Hills NSW", latitude: -33.886, longitude: 151.211, zone: "Surry Hills" },
  };
}

export function createOrders(data) {
  const h = session(data);
  const r = http.post(`${BASE}/api/v1/orders`, JSON.stringify(newOrder()), { headers: { ...h, "Idempotency-Key": `${__VU}-${__ITER}-${Date.now()}` }, tags: { kind: "write" } });
  unexpected.add(r.status !== 201);
  check(r, { "order created": (x) => x.status === 201 });
}

/** Every VU creates an order, then all VUs race to assign recent orders to the same few drivers. */
export function contend(data) {
  const h = session(data);
  const created = http.post(`${BASE}/api/v1/orders`, JSON.stringify(newOrder()), { headers: h, tags: { kind: "write" } }).json();
  const pending = http.get(`${BASE}/api/v1/orders?Status=Pending&PageSize=5&Sort=-createdAt`, { headers: h }).json("items");
  const targets = [created, ...pending].slice(0, 3);
  for (const o of targets) {
    const driverId = data.driverIds[(__VU + __ITER) % Math.min(3, data.driverIds.length)];
    const r = http.post(`${BASE}/api/v1/assignments`, JSON.stringify({ orderId: o.id, driverId, expectedVersion: o.version }),
      { headers: h, tags: { kind: "write", endpoint: "assign" }, responseCallback: http.expectedStatuses(201, 409, 422) });
    // 201 = won, 409 = lost a race / driver full, 422 = business rule (e.g. vehicle payload). Anything else is a bug.
    const ok = r.status === 201 || r.status === 409 || r.status === 422;
    unexpected.add(!ok);
    check(r, { "assignment 201/409/422 only": () => ok });
    if (r.status === 201) assigned.add(1);
    if (r.status === 409) conflicts.add(1);
  }
}

export function handleSummary(data) {
  return { "/scripts/results/summary.json": JSON.stringify(data, null, 2), stdout: textSummary(data) };
}

function textSummary(d) {
  const m = d.metrics;
  const p = (name, stat) => (m[name] ? m[name].values[stat] : undefined);
  return [
    `read_latency p50=${p("read_latency", "med")?.toFixed(1)}ms p95=${p("read_latency", "p(95)")?.toFixed(1)}ms`,
    `write p95=${p("http_req_duration{kind:write}", "p(95)")?.toFixed(1) ?? "n/a"}ms`,
    `requests=${p("http_reqs", "count")} rps=${p("http_reqs", "rate")?.toFixed(1)}`,
    `assignments_created=${p("assignments_created", "count")} conflicts=${p("assignment_conflicts", "count")}`,
    `unexpected_responses=${(p("unexpected_responses", "rate") * 100).toFixed(2)}% checks=${(p("checks", "rate") * 100).toFixed(2)}%`,
    `thresholds: ${Object.entries(m).filter(([, v]) => v.thresholds).map(([k, v]) => `${k}:${Object.values(v.thresholds).every((t) => t.ok) ? "PASS" : "FAIL"}`).join(", ")}`,
    "",
  ].join("\n");
}
