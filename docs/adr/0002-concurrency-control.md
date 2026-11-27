# ADR 0002 — Pessimistic driver locks + optimistic order versions + database constraints

**Status:** Accepted

## Context
Several dispatchers, the auto-dispatcher and the simulator can act on the same orders and drivers at once. Two invariants span rows:
1. A driver never holds more orders than `maximum_capacity`.
2. An order has at most one active assignment, and its status agrees with its assignment.

Optimistic concurrency on the order alone cannot protect invariant 1: two transactions assigning *different* orders to the same driver never touch the same order row.

## Decision
- **Driver row lock.** Every workflow that changes a driver's workload first runs `SELECT … FOR UPDATE` on the driver row, then re-reads the driver's capacity under the lock. Concurrent assignments to the same driver serialise, and the second one sees the first one's committed count.
- **Optimistic order version.** `orders.version` is an EF Core concurrency token, and clients send `expectedVersion`. A stale write affects zero rows, which becomes `409 order.version_mismatch` or `409 concurrency.conflict`.
- **Lock ordering.** The driver is always locked before the order is written. Reassignment locks both drivers in id order. Deadlocks (`40P01`) and serialisation failures (`40001`) are retried up to three times with a fresh change tracker.
- **Database backstops.** `CHECK (active_assignment_count <= maximum_capacity)`, a partial unique index `ux_assignments_one_active_per_order ON assignments(order_id) WHERE status = 'Active'`, and `CHECK` constraints tying order status to `assigned_driver_id`. Application bugs cannot corrupt state; violations become `409` with stable codes.

## Consequences
- Correct under READ COMMITTED; no need for SERIALIZABLE isolation and its retry storms.
- Throughput per driver is serialised, which is the semantics we want. Throughput across drivers is unaffected.
- Verified by integration tests on PostgreSQL (`ConcurrencyTests`), including a 40-request burst that must produce exactly `drivers × capacity` assignments.
