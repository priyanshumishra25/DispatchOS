# ADR 0005 — HttpOnly cookie authentication with double-submit CSRF tokens

**Status:** Accepted

## Decision
ASP.NET Core Identity issues an HttpOnly, SameSite=Strict, Secure (in production) cookie. The SPA is served from the same origin as the API: Vite's proxy in development, nginx in containers. Unsafe requests to `/api` must carry `X-XSRF-TOKEN`, which matches an antiforgery cookie pair issued by `GET /api/v1/auth/csrf` and re-issued after login and logout. No tokens are stored in `localStorage`. Data Protection keys are persisted in PostgreSQL so cookies survive restarts and work across replicas.

## Consequences
- XSS cannot exfiltrate a bearer token. CSRF is blocked by both SameSite=Strict and the header token.
- A cross-origin deployment would need CORS with credentials and `SameSite=None`. That is supported through `Cors:AllowedOrigins`, but it is not the default.
