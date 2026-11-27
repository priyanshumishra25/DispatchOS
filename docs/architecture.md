# Architecture

DispatchOS is a **modular monolith** with two runtime hosts (API and workers) sharing one PostgreSQL database, plus a React single-page app served behind the same origin. The rationale is in [ADR 0001](adr/0001-modular-monolith.md).

```mermaid
flowchart LR
  subgraph Browser
    SPA[React SPA<br/>TanStack Query · realtime store · MapLibre]
  end
  subgraph Edge[nginx / Vite proxy · same origin]
  end
  subgraph API[DispatchOS.Api · N replicas]
    EP[Minimal API endpoints<br/>auth · CSRF · validation]
    HUB[SignalR hub<br/>org-scoped groups]
    RELAY[RealtimeRelay<br/>LISTEN/NOTIFY + poll]
  end
  subgraph Workers[DispatchOS.Workers · N replicas]
    OUTBOX[Outbox processor<br/>SKIP LOCKED + backoff]
    MON[Late / stale monitors<br/>leased]
    SIM[Simulation runner<br/>leased per run]
  end
  subgraph PG[PostgreSQL 17]
    STATE[(orders · drivers · vehicles<br/>assignments · alerts)]
    LOG[(audit_events · stream_events<br/>outbox_messages)]
    COORD[(job_leases · idempotency_records<br/>simulation_runs)]
  end
  SPA -- HTTPS + cookie --> Edge --> EP
  SPA <-. WebSocket .-> Edge <-.-> HUB
  EP -- one transaction --> STATE & LOG
  RELAY -- tail by sequence --> LOG
  RELAY --> HUB
  OUTBOX --> LOG
  OUTBOX --> STATE
  MON --> STATE
  SIM -- same services as API --> STATE & LOG
  PG -. NOTIFY on commit .-> RELAY
```

## Request path (assignment)

1. `POST /api/v1/assignments` with `Idempotency-Key` → CSRF check → role policy → FluentValidation.
2. `IdempotencyService` inserts the key (`ON CONFLICT DO NOTHING`) at the start of the transaction.
3. `AssignmentService` → `OrderWorkflow.AssignAsync`: load the order, check `expectedVersion`, `SELECT … FOR UPDATE` the driver, validate eligibility, reserve capacity, transition the order, open an `Assignment`.
4. `SaveChangesAsync` writes the entities, audit rows, outbox rows and sequenced stream events, then `pg_notify`. Commit.
5. The relay on every API replica wakes, reads the new stream rows and pushes them to that organisation's SignalR group. Clients apply them in sequence.

## Modules and table ownership

| Module | Owns (tables) | Code |
|---|---|---|
| Identity & access | `users`, `roles`, `user_roles`, `data_protection_keys` | `Application/Identity`, `Api/Infrastructure/IdentitySetup.cs` |
| Orders | `orders` | `Domain/Orders`, `Features/Orders` |
| Drivers & vehicles | `drivers`, `vehicles` | `Domain/Fleet`, `Features/Fleet` |
| Dispatch | `assignments` | `Domain/Dispatch`, `Features/Dispatch` |
| Tracking | `tracking_events` | `Features/Tracking` |
| Notifications | `operational_alerts`, `customer_notifications`, `outbox_messages`, `processed_messages` | `Domain/Alerts`, `Background/Outbox*` |
| Analytics | read-only over the above | `Features/Analytics` |
| Audit | `audit_events` | written by the unit of work; `Features/Audit` |
| Realtime | `stream_events`, `organisation_event_streams` | `Persistence/StreamMapping.cs`, `Api/Realtime` |
| Simulation | `simulation_runs` | `Domain/Simulation`, `Features/Simulation` |
| Platform | `job_leases`, `idempotency_records` | `Background/LeaseService.cs`, `Features/Idempotency` |

Only the owning module writes its tables, with one exception: the unit of work writes audit, outbox and stream rows on behalf of every module, by design.

## Tenancy

Every operational row has `organisation_id`. EF Core global query filters scope reads to `RequestContext.OrganisationId`, and a null organisation sees nothing. Raw SQL always includes the organisation explicitly. Background workers set the context per organisation before doing work, and cross-tenant maintenance queries opt out with `IgnoreQueryFilters()` visibly at the call site. SignalR groups are derived from the authenticated claim.

## Why not …

- **Microservices / Kubernetes:** the core invariants are cross-entity and transactional, and splitting them would replace one ACID transaction with sagas.
- **Kafka / RabbitMQ:** the outbox plus `SKIP LOCKED` plus LISTEN/NOTIFY covers durability, competing consumers and fan-out at this scale. See [ADR 0003](adr/0003-transactional-outbox-and-event-stream.md).
- **Redis:** not needed. The SignalR fan-out goes through PostgreSQL ([ADR 0004](adr/0004-realtime-delivery.md)), and read latency targets are met with indexes and projections (see [performance.md](performance.md)).
- **Event sourcing / CQRS framework:** an append-only audit log plus a stream table gives traceability and replayable client updates without making the event log the system of record.
