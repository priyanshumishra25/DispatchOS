# Concurrency and transactional correctness

The design rationale is in [ADR 0002](adr/0002-concurrency-control.md). This page maps each threat to its mechanism and to the test that proves it.

| Threat | Mechanism | Test (PostgreSQL via Testcontainers) |
|---|---|---|
| Two dispatchers assign the same order | Optimistic `orders.version` (EF concurrency token, `expectedVersion` from the client); `ux_assignments_one_active_per_order` | `ConcurrencyTests.Two_dispatchers_assigning_the_same_order_produce_exactly_one_assignment` |
| Two orders compete for a capacity-1 driver | `SELECT … FOR UPDATE` on the driver, then the capacity check under the lock; `ck_drivers_capacity_not_exceeded` | `Two_orders_competing_for_a_capacity_one_driver_cannot_both_win` |
| Client retries after a timeout | `Idempotency-Key`: the key row is inserted first in the same transaction (`ON CONFLICT DO NOTHING` waits for an in-flight twin); successful responses are replayed with `Idempotent-Replayed: true`; a different payload under the same key → 422 | `Retried_request_with_same_idempotency_key_creates_one_assignment`, `Reusing_an_idempotency_key_…` |
| Driver becomes unavailable during dispatch | Both workflows lock the driver row first; marking unavailable releases un-picked-up work | `Driver_becoming_unavailable_during_dispatch_leaves_no_work_on_an_unavailable_driver` (5 rounds) |
| Order cancelled while being assigned | Both requests carry version 1; exactly one write succeeds | `Cancellation_racing_an_assignment_yields_one_consistent_outcome` (5 rounds) |
| Stale version overwrites a newer change | Version check on orders and drivers → `409 *.version_mismatch` | `Stale_version_cannot_overwrite_a_newer_change` |
| Many near-simultaneous requests | All of the above | `Burst_of_concurrent_assignments_…`: 40 simultaneous requests, exactly 6 = 3 drivers × capacity 2 succeed, all others 409 |
| Application bug bypasses checks | `CHECK` constraints and partial unique indexes | `Database_constraints_are_the_last_line_of_defence` |
| A stale live update silently upgrades a user's decision | The UI dialog keeps the version seen when it was opened | `AssignDialog.test.tsx` (lost-update protection), Playwright `contention.spec.ts` |

After every concurrent test, `AssertInvariantsAsync` checks cross-table consistency: each driver's counter equals its active assignments and its holding orders, each order has at most one active assignment, and an active order's assignment agrees with `assigned_driver_id`. The same checks are available as SQL in `loadtest/check-invariants.sql` and are run after load tests.

## Transaction boundaries

- `TransactionRunner` defines the boundary of each command (READ COMMITTED) and retries `40001`/`40P01` up to three times with a fresh change tracker.
- `IdempotencyService` owns the transaction when an `Idempotency-Key` is present, and the command joins it.
- `SaveChangesAsync` is the last statement before commit. It writes audit, outbox and stream rows atomically with the state change and allocates the stream sequence last, so the per-organisation stream lock is held as briefly as possible.
- Batch auto-dispatch applies one transaction per assignment, so one conflict never rolls back unrelated work.

## Error contract

Conflicts return **409** ProblemDetails with a stable `code`, for example `order.version_mismatch`, `driver.capacity_exceeded`, `assignment.order_already_assigned`, `order.invalid_transition` or `concurrency.contention`. Business-rule violations return **422**, and validation failures return **400** with per-field `errors`.
