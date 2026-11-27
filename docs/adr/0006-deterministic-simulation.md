# ADR 0006 — A deterministic, database-driven simulation engine

**Status:** Accepted

## Decision
- The engine (`SimulationEngine.Plan`) is a pure function of (scenario, seed, run id, world, engine state). Randomness comes from a PCG32 generator seeded per tick, which keeps the stream specified by our code rather than by `System.Random`'s implementation (a known-answer test guards it). Order arrivals draw from a separate stream, so every dispatch strategy faces identical demand.
- The live runner loads the world from PostgreSQL each tick and applies the plan **through the same application services as the API**, so simulated activity obeys every invariant, writes audit rows and produces events.
- Ownership is a lease on the `simulation_runs` row. Ticks advance by compare-and-set on `tick` fenced by `lease_owner`. Actions are applied at-least-once and are idempotent: order ids are deterministic, and lifecycle steps are rejected by the state machine if already applied.
- Simulated time is independent of wall-clock time: 20 simulated seconds per tick, with ticks every 2 s at 1× speed.

## Consequences
- Same seed + scenario, with no manual intervention, gives the same decisions. Manual dispatcher actions intentionally change the trajectory, and the contention scenario's race winners are, by design, decided by real concurrency.
- An offline mode of the same engine powers strategy comparison with no database writes.
