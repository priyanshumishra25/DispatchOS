# Simulation

The simulator exists so that DispatchOS can be demonstrated without a real fleet. **Every simulated entity is labelled** (`IsSimulated`, a violet *Simulated* badge), and movement is synthetic straight-line interpolation, never presented as GPS.

## Model

- **Geography:** 11 operational zones in Sydney (CBD, Surry Hills, Pyrmont, Newtown, Bondi Junction, Mascot, Chatswood, North Sydney, Macquarie Park, Parramatta, Strathfield). Points are uniform within a small radius around land-based centres and clamped to a bounding box. Drop-offs are in the same or a neighbouring zone 60/40. Straight-line paths between zones can cross water.
- **Clock:** each tick is 20 simulated seconds. Ticks run every 2 s at 1× speed, 0.4 s at 5× and 0.2 s at 10×, so 1× runs ten times faster than real time. The simulated clock is stored per run and independent of wall-clock time.
- **Drivers:** 50 per scenario, with a deterministic vehicle mix (bicycles to trucks) and capacities of 2–4 orders. They move at 20.7 km/h straight-line, which is 28 km/h road speed divided by the 1.35 detour factor, with ±15% jitter per tick. Each driver works their orders sequentially.
- **Orders:** Poisson arrivals. The priority mix is 15% Low, 60% Normal, 20% High and 5% Urgent. Delivery deadlines are 40, 75, 150 or 300 simulated minutes by priority. Weights are mostly parcels, with some bulky items.
- **Incidents:** traffic delays (a driver is stuck for 6–20 ticks); unscheduled breaks (unpicked work is released and the driver returns after 30–90 ticks); failed delivery attempts (4% at the door, then re-queued up to 3 attempts); vehicle breakdowns (loaded parcels fail, the vehicle goes to Maintenance, a critical alert is raised).
- **Dispatch:** each tick the engine plans assignments for pending simulated orders with the same scorer the API uses.

## Scenarios

| Scenario | What changes | What it demonstrates |
|---|---|---|
| Normal Operations | 150-order backlog, ~76 orders per simulated hour, 90% on shift | Steady flow, live movement, ~98% on time with the weighted strategy |
| Peak-Hour Surge | Arrivals rise to ~324/h for one simulated hour; everyone on shift | Saturation, growth of the at-risk queue, recovery |
| Driver Shortage | 40% on shift, more breaks | Prioritisation under scarcity: low-priority work goes late |
| High-Priority Delivery | Bursts of 3 urgent CBD orders every 25 ticks | Priority-weighted scoring pulls the closest capable drivers |
| Vehicle Breakdown | 3 loaded vehicles break down at tick 40 | Failure → re-queue → reassignment, critical alerts |
| Dispatch Contention | 4 virtual dispatchers race on 2 orders per tick | Exactly one assignment wins; the rest receive 409 and are counted (`stats.conflicts`) |

## Reproducibility

`Pcg32` is seeded per (seed, tick). Order arrivals use an independent stream, so they don't depend on dispatch decisions. With the same seed and scenario and no manual intervention, the engine produces the same decisions; `SimulationEngineTests.Same_seed_produces_identical_runs` compares trace hashes, and a known-answer test pins the generator. Intended exceptions:

- manual dispatcher actions change the world the engine sees on the next tick;
- the *winner* of each contention race is decided by real concurrency.

## Live execution and ownership

The runner claims a run's lease with a conditional `UPDATE`, renewed on each committed tick and expiring after 15 s. Each tick loads the world from PostgreSQL, plans, and applies actions through the regular services. It then advances `tick` with a compare-and-set fenced by `lease_owner`. Actions are idempotent, so a crash mid-tick is safe: order ids are deterministic and repeated lifecycle steps are rejected. Two worker replicas never advance the same run (`SimulationIntegrationTests.Paused_runs_are_not_advanced_and_lease_fencing_blocks_other_workers`).

Starting a run replaces the organisation's previous simulated dataset. Real orders held by simulated drivers are released back to the queue (audited), and non-simulated data is otherwise untouched. Audit rows are retained.

## Measuring simulated work

Simulated orders store their deadline, creation time and delivery time on the simulation clock. Analytics use those for fulfilment time and on-time rate, and late detection compares simulated deadlines with the run's simulated clock, so pausing or changing speed never makes orders spuriously late. When a run resumes, wall-clock deadlines of in-flight simulated orders are shifted by the pause length.
