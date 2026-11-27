# ADR 0001 — Modular monolith with two hosts

**Status:** Accepted

## Context
DispatchOS has nine functional modules (identity, orders, fleet, dispatch, tracking, notifications, analytics, audit, simulation). The hard problems are transactional: an assignment touches an order, a driver's capacity, an assignment record, an audit row and an outbound event, and all must change together. A team of one to a few engineers maintains it.

## Decision
One deployable codebase organised into feature modules, compiled into four projects:

| Project | Responsibility |
|---|---|
| `DispatchOS.Domain` | Aggregates, state machine, dispatch scoring, simulation engine. No framework references (enforced by architecture tests). |
| `DispatchOS.Application` | Feature services, EF Core persistence, outbox, background jobs. |
| `DispatchOS.Api` | HTTP endpoints, auth, SignalR hub and relay. |
| `DispatchOS.Workers` | Thin host for background jobs (outbox, monitors, simulation). |

The API and the worker are separate processes sharing one PostgreSQL database. Either can be scaled horizontally.

## Consequences
- Cross-module invariants are enforced in single ACID transactions instead of sagas.
- No message broker or service mesh to operate; PostgreSQL provides the outbox, leases and LISTEN/NOTIFY fan-out.
- Module boundaries are conventions plus architecture tests, not network boundaries. Splitting a module out later needs its tables and events treated as a public contract first.
- There is deliberately no separate "Infrastructure" project: EF Core *is* the unit of work and repository, and wrapping it in generic repositories would add indirection without adding behaviour.
