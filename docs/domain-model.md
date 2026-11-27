# Domain model

## Aggregates

| Aggregate | Key fields | Invariants (where enforced) |
|---|---|---|
| **DeliveryOrder** | reference, customer, pickup/drop-off `Location`, priority, weight, status, assigned driver, deadlines, attempts, `version` | Valid transitions only (domain); weight 0–2000 kg (domain + `CHECK`); active ⇒ has driver, pending ⇒ no driver (`CHECK`); unique reference per organisation (unique index) |
| **Driver** | call sign, capacity, active/loaded counts, availability, vehicle, last location, `version` | active ≤ capacity (domain + `CHECK`); loaded ≤ active (`CHECK`); one vehicle per driver (partial unique index) |
| **Vehicle** | registration, type, payload kg, operational status | payload > 0 (`CHECK`); unique registration per organisation |
| **Assignment** | order, driver, method, status, score + explanation JSON | at most one `Active` per order (partial unique index) |
| **OperationalAlert** | type, severity, dedup key, acknowledgement | one open alert per dedup key (partial unique index) |
| **SimulationRun** | scenario, seed, speed, tick, lease, engine state | one non-stopped run per organisation (partial unique index) |

All timestamps are `timestamptz` in UTC. There are no monetary amounts in the current scope. If they are added, they will be stored as integer minor units.

## Order lifecycle

```mermaid
stateDiagram-v2
  [*] --> Pending
  Pending --> Assigned: assign
  Pending --> Cancelled
  Assigned --> EnRouteToPickup: start pickup
  Assigned --> Pending: release / reassign
  Assigned --> Cancelled
  EnRouteToPickup --> PickedUp: confirm pickup
  EnRouteToPickup --> Pending: release / reassign
  EnRouteToPickup --> Cancelled
  EnRouteToPickup --> Failed
  PickedUp --> InTransit
  PickedUp --> Failed
  InTransit --> Delivered
  InTransit --> Failed
  Failed --> Pending: requeue (attempts < 3)
  Delivered --> [*]
  Cancelled --> [*]
```

The table lives in `OrderStateMachine` and is tested exhaustively, so every (from, to) pair is asserted. Every transition increments `version` and raises an auditable `OrderStatusChanged`. Invalid transitions raise `DomainException("order.invalid_transition")` and return **409**.

Reassignment is *release + assign* in one transaction, and is only allowed before pickup. After pickup, a breakdown fails the parcel (attempt +1) so that it can be re-queued.

## Driver availability

`Offline` and `Unavailable` are set explicitly. While on duty, status is derived from workload: `Available` (no work) → `Assigned` (work, none loaded) → `OnDelivery` (carrying ≥ 1). Marking a driver unavailable releases un-picked-up work back to the queue. Loaded parcels block the change unless `failLoadedOrders` is set (as in a vehicle breakdown).

## Capacity model

- **Driver capacity** is the number of concurrently held orders (`maximum_capacity`, 1–10). An order holds capacity from `Assigned` until it is delivered, failed, cancelled or released.
- **Vehicle payload** (`capacity_kg`) caps the weight of any single order the vehicle can take.
