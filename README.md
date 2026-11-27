# DispatchOS

**Real-time intelligence for modern delivery operations.**

DispatchOS is a full-stack logistics operations platform. Dispatchers create orders, assign drivers (by hand or through an explainable scoring engine), watch a live fleet map, handle failures and late deliveries, and investigate every change through an audit trail. A deterministic fleet simulator drives a 50-driver Sydney operation, so the whole system can be demonstrated without real vehicles or GPS. Everything simulated is labelled as such.

It is built as a production-style engineering exercise. The interesting parts are concurrency-safe dispatch, a transactional outbox, gap-free real-time event delivery, tenant isolation and reproducible simulation, all backed by tests against real PostgreSQL.

![Operations overview](docs/screenshots/overview.png)

| Live operations map | Dispatch board |
|---|---|
| ![Live map](docs/screenshots/live-map.png) | ![Dispatch board](docs/screenshots/dispatch-board.png) |
| **Order detail with audit timeline** | **Analytics** |
| ![Order drawer](docs/screenshots/order-drawer.png) | ![Analytics](docs/screenshots/analytics.png) |
| **Strategy comparison (offline simulation)** | **Light mode** |
| ![Strategy comparison](docs/screenshots/strategy-comparison.png) | ![Light mode](docs/screenshots/overview-light.png) |

## Features

- **Orders:** an explicit lifecycle state machine (Pending → Assigned → En route → Picked up → In transit → Delivered, with failure, cancellation, re-queue and reassignment branches). Every transition is versioned and audited.
- **Dispatch:** manual assignment with optimistic versions; auto-assign and batch auto-dispatch using a **weighted, explainable score** (distance from projected position, workload, availability, vehicle fit, deadline slack); two baseline strategies for comparison.
- **Concurrency safety:** driver row locks plus order versions plus database constraints. A 40-request burst produces exactly `drivers × capacity` assignments. Idempotency keys make retries safe.
- **Real time:** SignalR with organisation-scoped groups, fed from a database event stream with **gap-free per-organisation sequence numbers**. Clients drop duplicates, recover gaps and re-snapshot when needed.
- **Background processing:** a transactional outbox with `SKIP LOCKED` claiming, exponential backoff, failure parking and idempotent handlers; late-delivery and stale-location monitors; database leases so it is safe across replicas.
- **Simulation:** six scenarios (normal operations, peak surge, driver shortage, urgent bursts, vehicle breakdown, dispatch contention). Seeded, reproducible, applied through the same services as the API.
- **Analytics:** throughput, on-time rate, fulfilment time, failures, status mix and driver utilisation, all computed in SQL from persisted data. Each chart has a table view.
- **Security:** HttpOnly SameSite=Strict cookies, CSRF tokens, role policies, tenant query filters, rate-limited login, no tokens in browser storage.
- **Operability:** OpenTelemetry traces and custom metrics, structured JSON logs with correlation ids, liveness and readiness probes, and a diagnostics page.

## Architecture

A modular monolith: one codebase, an **API** host and a **worker** host, both stateless and horizontally scalable, sharing **PostgreSQL**. PostgreSQL is also the outbox, the lease store and (via LISTEN/NOTIFY) the real-time fan-out, so there is no broker, no Redis and no backplane to run. See [docs/architecture.md](docs/architecture.md) and the [ADRs](docs/adr).

```
React SPA ──same origin──▶ nginx ──▶ ASP.NET Core API ×N ──┐
   ▲  WebSocket (SignalR) ◀── RealtimeRelay (LISTEN/NOTIFY) │   one transaction:
   │                                                        ├─▶ state + audit + outbox + stream events
   └──────────────── snapshot + sequenced events ───────────┤
                       Workers ×N (outbox · monitors · sim) ┘         PostgreSQL 17
```

## Technology

| Layer | Stack |
|---|---|
| Backend | C# 14 / .NET 10 LTS, ASP.NET Core minimal APIs, EF Core 10 + Npgsql, ASP.NET Core Identity, SignalR, FluentValidation, OpenTelemetry, built-in OpenAPI + Scalar |
| Data | PostgreSQL 17 (check constraints, partial unique indexes, `FOR UPDATE`, `SKIP LOCKED`, `range_agg`, LISTEN/NOTIFY) |
| Frontend | React 19, TypeScript (strict), Vite 7, Tailwind CSS 4, Radix primitives, TanStack Query, React Router 7, React Hook Form + Zod, MapLibre GL, Recharts, Motion, dnd-kit |
| Tests | xUnit, Testcontainers, WebApplicationFactory, NetArchTest, Vitest, React Testing Library, MSW, Playwright, k6 |
| Delivery | Docker multi-stage images, Docker Compose, GitHub Actions |

## Quick start

Requirements: Docker Desktop.

```bash
cp .env.example .env            # then set DEMO_PASSWORD (12+ chars, upper, lower, digit; change it any time and restart)
docker compose up -d --build    # first build takes a few minutes
open http://localhost:8080
```

Sign in with a demo account, using the password you set in `DEMO_PASSWORD`:

| Account | Role |
|---|---|
| `dispatcher@harbourcity.demo` | Dispatcher |
| `dispatcher2@harbourcity.demo` | Dispatcher (useful for contention demos in a second browser) |
| `admin@harbourcity.demo` | Administrator |
| `viewer@harbourcity.demo` | Viewer (read-only) |
| `dispatcher@westernfreight.demo` | Dispatcher in a **second organisation** (isolation demo) |

The simulated fleet is seeded **paused**. Open the *Simulation* control in the top bar and press **Resume**, or start a different scenario.

### Developing without Docker for the apps

```bash
docker compose up -d postgres
cd backend && Seed__DemoPassword='<password>' dotnet run --project src/DispatchOS.Api   # http://localhost:5080, migrates + seeds
cd frontend && npm ci && npm run dev                                                     # http://localhost:5173 (proxies /api and /hubs)
```

Useful commands: `dotnet ef migrations add <Name> -p src/DispatchOS.Application -o Persistence/Migrations` (after `dotnet tool restore`) · `npm run gen:api` (regenerate TypeScript types from `backend/openapi/v1.json`) · API reference at `http://localhost:5080/docs`.

## Testing

```bash
cd backend && dotnet test                     # 86 unit + 41 integration (PostgreSQL via Testcontainers) + 5 architecture
cd frontend && npm test                       # 22 component/unit tests
cd frontend && E2E_BASE_URL=http://localhost:8080 E2E_PASSWORD=<password> npx playwright test   # 2 end-to-end flows
```

Details: [docs/testing.md](docs/testing.md). All of the above passed on 2026-11-27, with the Playwright suite run against the Docker Compose stack.

## Simulation scenarios

| Scenario | Demonstrates |
|---|---|
| Normal Operations | Steady flow, live movement, ~98% on time |
| Peak-Hour Surge | Saturation, a growing at-risk queue, recovery |
| Driver Shortage | Prioritisation under scarcity |
| High-Priority Delivery | Urgent orders pulling the nearest capable drivers |
| Vehicle Breakdown | Failure → re-queue → reassignment, critical alerts |
| Dispatch Contention | Racing dispatchers: one wins, the rest get 409 |

See [docs/simulation.md](docs/simulation.md).

## Measured results (local, 2026-11-27, Apple M4 Pro, Docker Desktop)

- Mixed dashboard reads under 10 concurrent clients plus writes plus a running simulation: **p95 93.8 ms** (target < 250 ms); writes p95 18.5 ms; **0 invariant violations** after a contention storm.
- Offline strategy comparison (6 simulated hours): the weighted strategy reaches 98.4% on time versus 95.2% for the nearest-driver baseline in normal operations, and 83.2% versus 72.2% in the surge. It is **not** better under driver shortage.

Methodology, the raw outputs and one disclosed anomaly are in [docs/performance.md](docs/performance.md).

## Documentation

[Architecture](docs/architecture.md) · [Domain model](docs/domain-model.md) · [API contracts](docs/api-contracts.md) · [Dispatch algorithm](docs/dispatch-algorithm.md) · [Concurrency](docs/concurrency.md) · [Security](docs/security.md) · [Simulation](docs/simulation.md) · [Testing](docs/testing.md) · [Performance](docs/performance.md) · [Deployment](docs/deployment.md) · [ADRs](docs/adr)

## Deployment

Docker Compose is verified locally. An Azure Container Apps + Azure Database for PostgreSQL design, with required secrets, is documented in [docs/deployment.md](docs/deployment.md). **It has not been deployed.**

## Engineering trade-offs

- **Monolith over microservices:** the core invariants span orders, drivers and assignments, and one ACID transaction beats a saga.
- **PostgreSQL for everything:** outbox, leases, idempotency and fan-out in one dependency. The cost is a per-organisation serialisation point on stream sequence allocation.
- **Pessimistic driver lock plus optimistic order version:** optimistic concurrency alone can't protect a cross-row capacity invariant.
- **Snapshot + sequence over "exactly-once" messaging:** clients reconcile against the database instead of trusting the transport.
- **Straight-line geometry:** honest and dependency-free, at the cost of realism. Paths are labelled as straight lines, not routes.
- **Wall-clock analytics with simulated-clock measurement for simulated orders:** keeps both real and simulated data meaningful at any simulation speed.

## Known limitations

- No road routing or real travel times (Haversine × 1.35 at 28 km/h is an assumption). Drivers work their orders sequentially, with no multi-stop route optimisation.
- Auto-dispatch is a greedy heuristic. There is no global min-cost matching yet.
- Each user belongs to exactly one organisation; there is no organisation switcher.
- No MFA, password reset or SSO. Customer notifications are recorded as "simulated" and never sent.
- Stream history is retained for 24 h. Clients further behind re-snapshot.
- Starting a simulation replaces the previous simulated dataset. The audit trail keeps history for deleted simulated entities.
- Load tests ran on a laptop with fixed arrival rates. They are not a saturation benchmark and not representative of cloud hardware.
- The Playwright suite covers two flows. The broader UI is covered by component tests and manual review.
- The CI workflows are written but have not yet been run on GitHub; the same steps were run locally.
