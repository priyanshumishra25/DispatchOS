# Testing

| Suite | Tooling | Count | What it proves |
|---|---|---|---|
| Backend unit | xUnit | 86 | State-machine table (every pair), aggregate rules, capacity model, scoring and tie-breaks, PCG32 known-answer, simulation determinism, every scenario runs, the engine never over-commits |
| Backend integration | xUnit + Testcontainers (PostgreSQL 17.6) + WebApplicationFactory | 41 | Auth, CSRF, roles, tenant isolation, the full lifecycle with audit, **seven concurrency scenarios** plus DB constraint backstops, idempotency, outbox processing/retry/parking/dedup, late-delivery monitor, SignalR isolation/sequencing/catch-up, simulation ticks and lease fencing, analytics |
| Architecture | NetArchTest | 5 | Domain has no framework dependencies; layering; aggregates expose no public setters; endpoints don't return entities |
| Frontend unit/component | Vitest + React Testing Library + MSW | 22 | At-risk rules on both clocks; realtime store (duplicates, gap recovery, re-snapshot, version guards); login and CSRF; explainable assign dialog; 409 handling; lost-update protection; order form validation and idempotency key; KPI derivation; connection status |
| End-to-end | Playwright (Chromium) against the running stack | 2 | Dispatcher workflow: create → assign → live update driven by the simulator → complete → audit trail. Two browser sessions racing to assign: one wins, the other gets 409 and recovers |
| Load | k6 | 3 scenarios | Latency targets and invariants under concurrent load ([performance.md](performance.md)) |

## Running

```bash
# Backend (Docker must be running for Testcontainers)
cd backend && dotnet test

# Frontend
cd frontend && npm test && npm run typecheck && npm run lint

# End-to-end (stack running, e.g. docker compose up -d --build)
cd frontend && E2E_BASE_URL=http://localhost:8080 E2E_PASSWORD=<DEMO_PASSWORD> npx playwright test
```

## Notes

- Integration tests share one PostgreSQL container and run sequentially in one collection, which keeps them deterministic. Each test creates its own drivers and orders through the public API.
- Background workers are disabled in the test host, so tests drive the outbox, monitors and simulation ticks explicitly. No sleeping is used to wait for workers.
- Concurrency tests release requests together through a semaphore from independent authenticated clients, then assert cross-table invariants.
- Frontend component tests mock HTTP with MSW. That is for isolation only: every behaviour they cover also exists in the backend and is exercised end to end.
- MapLibre needs WebGL, so it is mocked in jsdom. The map is exercised in Playwright with SwiftShader.

## Last verified run (2026-11-27)

Backend 86 + 41 + 5 passed · frontend 22 passed · Playwright 2 passed (against the Docker Compose stack) · frontend typecheck, lint and production build clean · backend build with warnings-as-errors clean.
