# API contracts

- **OpenAPI document:** `backend/openapi/v1.json`, exported from the running API (`GET /openapi/v1.json`). Interactive reference at `/docs` (Scalar) when `OpenApi:Enabled=true`.
- **Typed client:** `frontend/src/types/api.gen.ts` is generated with `npm run gen:api` (openapi-typescript) and consumed through `openapi-fetch`. CI regenerates it and fails on drift, so contracts are never duplicated by hand.

## Conventions

| Concern | Convention |
|---|---|
| Versioning | URL prefix `/api/v1` |
| Auth | Cookie session; `GET /api/v1/auth/csrf`, then send `X-XSRF-TOKEN` on POST/PUT/DELETE |
| Idempotency | Optional `Idempotency-Key` header (≤ 100 chars) on order creation, transitions, assignment, reassignment and auto-assign. Replays return the original status and body with `Idempotent-Replayed: true`; reusing a key with a different payload → 422 `idempotency.key_reused`. Keys live for 24 h, scoped per user and organisation. |
| Optimistic concurrency | `expectedVersion` in mutation bodies; responses carry `version` |
| Pagination | `page` (1-based) and `pageSize` (default 25, max 200) → `{ items, page, pageSize, totalCount, totalPages }` |
| Filtering & sorting | Query parameters per resource, e.g. `/orders?Status=Pending&Status=Assigned&Priority=Urgent&Search=DO-1&Sort=deliverBy` |
| Enums | Strings (`"EnRouteToPickup"`) |
| Times | ISO-8601 UTC (`timestamptz`) |
| Errors | RFC 9457 ProblemDetails with `code`, `traceId` and `correlationId`. 400 validation (`errors` per field) · 401 · 403 · 404 (also returned for other tenants' resources) · 409 conflicts · 422 business rules · 423 locked out · 429 rate limited |
| Correlation | Send `X-Correlation-Id` (or receive one). It is written to audit rows and propagated to outbox processing. |

## Resources

| Area | Endpoints |
|---|---|
| Auth | `GET /auth/csrf` · `POST /auth/login` · `POST /auth/logout` · `GET /auth/me` · `GET, POST /auth/users` (admin) |
| Orders | `GET /orders` · `POST /orders` · `GET /orders/{id}` (detail, assignments, audit timeline, allowed actions) · `POST /orders/{id}/transitions` · `POST /orders/{id}/reassign` |
| Dispatch | `POST /assignments` · `GET /dispatch/recommendations/{orderId}?strategy=` · `POST /dispatch/auto-assign` · `POST /dispatch/auto-dispatch` · `POST /dispatch/strategies/compare` |
| Drivers | `GET /drivers` · `POST /drivers` · `GET /drivers/{id}` · `PUT /drivers/{id}` · `POST /drivers/{id}/duty-status` · `PUT /drivers/{id}/vehicle` · `GET /drivers/{id}/locations` |
| Vehicles | `GET /vehicles` · `POST /vehicles` · `PUT /vehicles/{id}` · `POST /vehicles/{id}/status` |
| Tracking | `POST /tracking/locations` (drivers report their own location; admins any) |
| Analytics | `GET /analytics/overview` · `/trends` · `/orders-by-status` · `/utilisation` |
| Audit & alerts | `GET /audit` · `GET /alerts` · `POST /alerts/{id}/acknowledge` |
| Simulation | `GET /simulations/scenarios` · `GET /simulations/current` · `POST /simulations/start, pause, resume, stop, speed, reset` |
| Realtime | `GET /realtime/snapshot` · `GET /realtime/events?after=` · hub `/hubs/operations` |
| Reference | `GET /reference/zones` |
| Health | `GET /health/live` · `GET /health/ready` · `GET /api/v1/health` (diagnostics, authenticated) |

## Real-time messages (`/hubs/operations`)

- `event` — `{ eventId, sequence, type, occurredAt, correlationId, payload }`. Types: `OrderCreated`, `OrderAssigned`, `OrderStatusChanged`, `DeliveryCompleted`, `DeliveryDelayed`, `DriverAvailabilityChanged`, `DriverUpdated`, `OperationalAlertCreated`, `SimulationStateChanged`. Sequences are gap-free per organisation.
- `locations` — latest-wins batch `{ generatedAt, locations: [{ driverId, latitude, longitude, timestamp }], simulation? }`. Not sequenced.
- `heartbeat` — `{ head, serverTime }` every ~2 s, for gap detection while idle.
- Client → server: `Ping()` returns the server time (used for the latency display).
