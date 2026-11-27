# ADR 0003 — Transactional outbox and a gap-free per-organisation event stream

**Status:** Accepted

## Context
State changes must reliably produce side effects (alerts, notifications) and real-time client updates. Publishing after commit can lose events if the process dies; publishing before commit can announce changes that never happened.

## Decision
`DispatchDbContext.SaveChangesAsync` collects domain events from tracked aggregates and writes, **in the same transaction** as the state change:
1. one `audit_events` row per auditable event;
2. `outbox_messages` rows for events that need durable asynchronous handling;
3. `stream_events` rows for real-time clients, numbered from `organisation_event_streams.last_sequence` using an upsert with `RETURNING`.

The sequence allocation is the transaction's last write. The row lock it takes makes sequence order equal to commit order within an organisation, so a reader tailing `sequence > n` sees a gap-free prefix. `pg_notify` is called in the same transaction and is delivered only on commit.

**Outbox processing.** Workers claim batches with `FOR UPDATE SKIP LOCKED` plus a time-bounded lock (`locked_by`, `locked_until`). Each handler runs in a transaction that also inserts into `processed_messages (message_id, handler)`, so a redelivered message is not reapplied. Failures back off exponentially (2^n s with jitter, capped at 5 min) and are parked (`failed_at`) after `OutboxMaxAttempts`.

## Consequences
- At-least-once delivery with idempotent handlers gives effectively-once side effects.
- Event-producing transactions in one organisation serialise briefly on the stream row. This is acceptable at fleet scale. A very high-throughput tenant would need sharded streams or a log store.
- No broker is required. Kafka or RabbitMQ would only become justified for cross-service consumers or volumes PostgreSQL cannot absorb.
