# ADR 0004 — SignalR fed from the database stream; clients reconcile against snapshots

**Status:** Accepted

## Context
SignalR offers no exactly-once or ordered delivery across reconnects. Multiple API replicas each hold different client connections.

## Decision
- Each API replica runs a `RealtimeRelay` that LISTENs on PostgreSQL. Notifications only wake it up; it reads `stream_events` by sequence for each organisation that has local connections, and pushes the events to that organisation's SignalR group. A 2-second poll covers missed notifications. Because PostgreSQL does the fan-out, no Redis backplane is needed.
- Groups are joined server-side from the authenticated organisation claim. Clients cannot subscribe to arbitrary groups.
- Clients load `GET /realtime/snapshot`, which reads state and stream head together in one REPEATABLE READ transaction, then apply events with `sequence = last + 1`. Duplicates are dropped; a gap triggers `GET /realtime/events?after=n`; a pruned gap (`resetRequired`) triggers a re-snapshot. A periodic heartbeat carries the stream head, so an idle client still notices a missed event.
- Driver locations are ephemeral, latest-wins batches. They are not sequenced, and the relay throttles them to 500 ms per organisation.

## Consequences
- The database stays authoritative, and every client converges after reconnects, replica restarts or dropped messages.
- Stream rows are retained for 24 hours (`MaintenanceJob`). Older positions force a snapshot.
