# Performance

> Every number on this page was measured on the hardware below, on the date shown. These are local developer-machine results, **not** production benchmarks, and they will differ elsewhere. Raw outputs are in [`docs/results/`](results/).

## Targets (set before measuring)

| Target | Status (measured 2026-11-27) |
|---|---|
| 50 simulated drivers and hundreds of open deliveries | Met. Normal Operations runs 50 drivers; the database held 2,026 orders during the load test |
| 10 concurrent dispatcher clients | Met (10 VUs of dashboard traffic, plus order creation and contention) |
| p95 < 250 ms for ordinary indexed reads, local | Met: **p95 93.8 ms**, p50 9.2 ms (mixed dashboard reads, including the full snapshot) |
| No duplicate active assignments under contention | Met: 0 invariant violations after the load test (`loadtest/check-invariants.sql`) |
| Real-time UI without unbounded backlogs | By design: sequenced events, locations coalesced per animation frame and throttled to 500 ms per organisation server-side |

## Environment

- **Hardware:** Apple M4 Pro (12 cores), 24 GB RAM, macOS 26.5
- **Runtime:** Docker Desktop 28.5 (Linux VM with 12 vCPU, 8 GB); all services in containers via `docker compose` (nginx → API ×1, workers ×1, PostgreSQL 17.6), Development configuration
- **Background load:** Normal Operations simulation running at 5× during the test (live ticks, movement, auto-dispatch, outbox)
- **Dataset at test time:** 2,026 orders, 863 assignments, 47,915 audit rows, 64,341 stream events, 50 drivers

## Load test (k6 1.4.2, `loadtest/dispatchos.js`, 60 s)

Scenarios running concurrently:

- `dashboard_reads`: 10 VUs looping over snapshot, overview analytics, the orders page, the drivers page and open alerts (1 s think time)
- `order_creation`: 5 orders/s, constant arrival rate
- `assignment_contention`: 10 VUs × 20 iterations; each creates an order, then races to assign recent pending orders to the same 3 drivers

| Metric | Result |
|---|---|
| Requests | 4,011 (66.3 req/s) |
| Read latency | p50 9.2 ms · p95 93.8 ms |
| Write latency | p95 18.5 ms |
| Max request duration | 125 ms |
| Unexpected responses (anything other than 200/201, or 201/409/422 on contended assignment) | 0.00% |
| Assignments created / conflicts | 8 / 592 |
| Invariant violations afterwards | 0 |

Interpretation: under contention the three target drivers fill (capacity 2–4), and every further attempt is correctly rejected with 409 (`driver.capacity_exceeded`, `order.version_mismatch` or `assignment.order_already_assigned`). The throughput reflects the scripted think time and arrival rates, so it is not a saturation figure. No maximum-throughput test has been run.

**Anomaly, disclosed:** an earlier 2-minute run of the same script reported the same thresholds passing, with 0% unexpected responses and 0 invariant violations, but stretched to about 51 minutes wall time, with a maximum request duration of 29 s. It could not be reproduced. A repeat with PostgreSQL lock-wait sampling showed no lock waits or long transactions, and the repeat run above completed in 60.5 s. The likely cause is the host or Docker VM being suspended while the test ran in the background, but this is unconfirmed.

### Reproduce

```bash
docker compose up -d --build                     # DEMO_PASSWORD in .env
# start a simulation in the UI (or POST /api/v1/simulations/start)
docker run --rm --add-host=host.docker.internal:host-gateway \
  -e BASE_URL=http://host.docker.internal:8080 -e DEMO_PASSWORD=... -e DURATION=1m \
  -v "$PWD/loadtest:/scripts" grafana/k6:1.4.2 run /scripts/dispatchos.js
docker compose exec -T postgres psql -U dispatchos -d dispatchos -f - < loadtest/check-invariants.sql
```

## What made reads fast (and what was not needed)

- Projection to DTOs with `AsNoTracking` on every read path; pagination capped at 200.
- Composite and partial indexes: `(organisation_id, status)`, `(organisation_id, created_at)`, the active-driver partial index, the late-candidate partial index, and `ix_outbox_pending` on undispatched outbox rows.
- The snapshot is the heaviest read: open orders plus 6 h of completed ones, all drivers, open alerts, in one REPEATABLE READ transaction. About 22 ms when idle.
- Analytics use SQL aggregation (`FILTER`, `generate_series`, `range_agg`) instead of loading rows.
- **Redis was not added.** No read path needed caching to meet the target.

## Dispatch strategy comparison (offline simulation)

Six simulated hours (1,080 ticks), seeds 42 and 7, identical demand per strategy. Abridged from [`results/strategy-comparison-2026-11-27.txt`](results/strategy-comparison-2026-11-27.txt) (seed 42):

| Scenario | Strategy | Delivered | On time | Avg delivery (sim min) | Pending at end |
|---|---|---|---|---|---|
| Normal Operations | **Weighted** | 608 | **98.4%** | **22.9** | 1 |
| | Nearest (baseline) | 600 | 95.2% | 34.4 | 1 |
| | Least loaded (baseline) | 421 | 77.7% | 89.8 | 78 |
| Peak-Hour Surge | **Weighted** | 653 | **83.2%** | **66.2** | 79 |
| | Nearest | 604 | 72.2% | 81.4 | 129 |
| | Least loaded | 523 | 53.1% | 114.6 | 210 |
| Driver Shortage | Weighted | 196 | 55.6% | 105.0 | 380 |
| | **Nearest** | 192 | **56.2%** | 107.0 | 385 |
| High-Priority Delivery | **Weighted** | 728 | **97.8%** | **21.6** | 1 |
| | Nearest | 696 | 93.4% | 34.5 | 1 |

Findings:

- **Where it helps:** the weighted strategy beats the nearest-driver baseline when some drivers are idle and others are queued. Measuring busy drivers from their projected position avoids stacking work onto drivers who are merely close right now.
- **Where it doesn't:** under hard scarcity (Driver Shortage) it is no better than the nearest baseline. With every driver saturated, proximity is the only lever left.
- **A misleading metric:** the weighted strategy has *lower* utilisation in light scenarios, because it delivers faster. Utilisation alone is not a success metric.
- **Why the projected position was added:** before that change, the weighted strategy lost to the nearest baseline. That earlier result is why the change was made.
- **Scope:** these figures describe this synthetic model only, not real-world performance.
