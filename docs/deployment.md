# Deployment

> **Status:** DispatchOS has been built and verified locally with Docker Compose. **No cloud deployment has been performed.** The Azure plan below is a design, not a record of a deployment.

## Local (Docker Compose)

```bash
cp .env.example .env          # set DEMO_PASSWORD (12+ chars, upper/lower/digit)
docker compose up -d --build  # http://localhost:8080
WORKER_REPLICAS=2 docker compose up -d --scale workers=2   # optional: competing workers
OTEL_EXPORTER_OTLP_ENDPOINT=http://aspire-dashboard:18889 docker compose --profile observability up -d   # traces/metrics at :18888
```

| Service | Image | Notes |
|---|---|---|
| `postgres` | postgres:17.6-alpine | Volume `pgdata` |
| `api` | `backend/Dockerfile` target `api` | Applies migrations and the dev seed on start (opt-in via configuration); workers disabled in this process |
| `workers` | target `workers` | Outbox, monitors, simulation; scale freely |
| `frontend` | `frontend/Dockerfile` | nginx: SPA plus a same-origin proxy for `/api`, `/hubs` (WebSockets), `/health` |

## Configuration

| Setting (env var form) | Purpose |
|---|---|
| `ConnectionStrings__Postgres` | Required |
| `Database__MigrateOnStartup` | `true` for local/demo. In production, run migrations as a separate release step |
| `Seed__Enabled`, `Seed__DemoPassword` | Demo data. **Never enable in production**; the seeder refuses when `ASPNETCORE_ENVIRONMENT=Production` |
| `Workers__Enabled` | Run background jobs inside the API process (single-container hosting) |
| `Workers__SimulationEnabled` | Disable the simulator entirely |
| `Cors__AllowedOrigins__0` | Only for cross-origin hosting |
| `OpenApi__Enabled` | Expose `/openapi/v1.json` and `/docs` |
| `RateLimiting__AuthPermitsPerMinute` | Login rate limit per IP |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Enables OTLP export of traces and metrics |

## Database migrations in production

```bash
cd backend
dotnet tool restore
dotnet ef migrations bundle -p src/DispatchOS.Application -o efbundle --self-contained -r linux-x64
./efbundle --connection "$CONNECTION_STRING"
```

## Azure (cost-conscious design, not yet deployed)

| Component | Service | Why |
|---|---|---|
| API | Azure Container Apps (min 1 replica, sticky sessions **off**: no backplane needed) | WebSockets supported; scale on HTTP concurrency |
| Workers | Container Apps (min 1, scale to 2+) | Leases make replicas safe |
| Frontend | Same Container App as an nginx sidecar, or Static Web Apps with a linked backend | Must stay same-origin for SameSite=Strict cookies |
| Database | Azure Database for PostgreSQL Flexible Server, Burstable B1ms to start | PostgreSQL 17, `range_agg`, LISTEN/NOTIFY (direct connection, not through PgBouncer transaction pooling, for the relay) |
| Secrets | Key Vault references in Container Apps | Connection string; no demo password in production |
| Observability | Application Insights through the OTLP/Azure Monitor exporter | Same OpenTelemetry instrumentation |
| Images | GitHub Actions → Azure Container Registry (Basic) | |

**Required secrets:** `ConnectionStrings__Postgres` and the registry credentials (or an OIDC federated identity for GitHub Actions). Optional: the Application Insights connection string.

**Before going live:**
- Set `ASPNETCORE_ENVIRONMENT=Production`, so cookies are Secure and HSTS is on.
- Disable the seed and provision the first administrator with a one-off command.
- Enable PostgreSQL backups and point-in-time restore.
- Turn on TLS end to end.
