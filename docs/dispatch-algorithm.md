# Dispatch algorithm

Implementation: `DispatchOS.Domain/Dispatch/DispatchScoring.cs`. It is pure, deterministic and unit-tested.

## Eligibility (hard rules, re-checked under the driver row lock at assignment time)

A driver is excluded, with a human-readable reason, if any of these hold:

- they are Offline or Unavailable;
- they are at capacity (`active ≥ maximum_capacity`);
- they have no vehicle, or the vehicle is not `Active`;
- the order's weight exceeds the vehicle's payload.

## Scoring (weighted strategy)

Every factor is normalised to [0, 1]:

| Factor | Formula |
|---|---|
| Distance | `exp(−d / 3 km)`, where `d` is the Haversine distance from the driver's **position when free** (the drop-off of their last queued order, else their current position) to the pickup |
| Workload | `1 − active / capacity` |
| Availability | Available 1.0 · Assigned 0.7 · OnDelivery 0.5 |
| Vehicle fit | 1.0 for the smallest class that can carry the load; −0.25 per class larger (so a 2 kg parcel does not tie up a truck) |
| Deadline (ETA) | projected delivery = now + 12 min × queued orders + travel(driver→pickup) + travel(pickup→drop-off); slack −30 min → 0, +30 min → 1 |

`score = Σ wᵢ·fᵢ / Σ wᵢ`, with weights chosen by priority:

| Priority | distance | workload | availability | vehicle | deadline |
|---|---|---|---|---|---|
| Urgent | 0.45 | 0.10 | 0.05 | 0.10 | 0.30 |
| High | 0.40 | 0.15 | 0.08 | 0.12 | 0.25 |
| Normal | 0.35 | 0.20 | 0.10 | 0.15 | 0.20 |
| Low | 0.25 | 0.30 | 0.10 | 0.20 | 0.15 |

Ties break on distance, then call sign (ordinal), so identical inputs always give identical choices. The selected candidate, the runners-up, the weights and the assumptions are persisted as JSON on the `Assignment` (`explanation`) and shown in the UI.

## Assumptions (stated in every API response)

- Distances are straight-line (Haversine), **not road distances**. The map labels drawn paths as straight lines.
- Road distance ≈ 1.35 × straight-line, at 28 km/h average urban speed. These are modelling assumptions, not measurements.
- Each queued order adds 12 minutes before a driver can reach a new pickup.

## Batch auto-dispatch

`BatchDispatchPlanner` orders pending work by priority (descending), then deadline, then reference. Each order takes the best remaining candidate, and candidate workload and projected position are updated as the plan grows, so a driver is never over-committed within a batch. Each planned assignment is then applied in **its own transaction**. A conflict, such as a driver filled concurrently, skips that order instead of aborting the batch. Single-order auto-assign tries up to three ranked candidates.

## Baselines and evaluation

Two baselines ship alongside the weighted strategy, and both use the driver's *current* position:

- **NearestAvailable** — the closest eligible driver.
- **LeastLoaded** — the lowest workload ratio, with distance as the tie-break.

`POST /api/v1/dispatch/strategies/compare` runs the deterministic simulator offline once per strategy on identical demand (order arrivals use an independent random stream). Measured results are recorded in [performance.md](performance.md#dispatch-strategy-comparison-offline-simulation).

## Future work (not implemented)

Min-cost matching (Hungarian or auction) over the whole pending set, multi-stop route planning with pickup/drop-off precedence, real road travel times from a routing engine, and capacity-constrained batching of orders that share a pickup.
