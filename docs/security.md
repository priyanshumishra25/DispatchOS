# Security

| Area | Implementation |
|---|---|
| Authentication | ASP.NET Core Identity (PBKDF2 hashing via the framework; no custom crypto). Lockout after 5 failures for 10 min. A password policy requires 12+ characters with upper, lower and a digit. |
| Session | HttpOnly, SameSite=Strict cookie (`dispatchos.auth`), Secure in production, 8 h sliding expiry. Security stamps are revalidated every minute, so deactivation and password changes take effect quickly. Data Protection keys are stored in PostgreSQL. |
| CSRF | Double-submit token: `GET /api/v1/auth/csrf` sets a readable `XSRF-TOKEN` cookie and the SPA echoes it in `X-XSRF-TOKEN` on every unsafe `/api` request (`CsrfMiddleware`). Tokens are re-issued after login and logout. |
| Token storage | No tokens in `localStorage` or `sessionStorage`. The only local storage is the UI theme preference. |
| Authorisation | Fallback policy: authenticated and organisation claim present. Role policies: `CanView` (all roles), `CanOperate` (Admin/Dispatcher/Driver), `CanDispatch` (Admin/Dispatcher), `CanAdminister` (Admin). Driver users can progress only their own orders and report only their own location; other orders return 404, to avoid revealing them. |
| Tenant isolation | EF global query filters on every organisation-scoped entity; explicit organisation predicates in raw SQL; SignalR groups derived server-side from claims. Covered by `TenantIsolationTests` and `RealtimeTests`. |
| Enumeration | Login returns an identical 401 for an unknown user, a wrong password or an inactive account. Logs record a SHA-256 fingerprint of the submitted email, never the email or password. |
| Rate limiting | Fixed window per IP on `/auth/login` and user creation (`RateLimiting:AuthPermitsPerMinute`, default 10). |
| Transport & headers | HSTS outside development; `X-Content-Type-Options`, `X-Frame-Options: DENY`, `Referrer-Policy`; CSP at nginx (self plus the CARTO basemap host). |
| CORS | Off by default (same-origin deployment). Explicit origins with credentials only via `Cors:AllowedOrigins`. |
| Input validation | FluentValidation on every request DTO, plus domain invariants and database constraints. |
| Secrets | No secrets in the repository. Demo accounts are seeded only when `Seed:Enabled=true` and `Seed:DemoPassword` is supplied by the environment, and the seeder refuses to run in `Production`. Compose fails fast if `DEMO_PASSWORD` is unset. |
| Logging | Structured JSON with correlation ids. Request bodies, credentials and cookies are never logged. |
| Dependencies | CI runs `dotnet list package --vulnerable --include-transitive` and `npm audit --omit=dev --audit-level=high`. |

## Known gaps

- No MFA, no password reset by email, and no SSO (OIDC). Identity supports all three; they were left out of scope.
- No account deactivation UI (the `IsActive` flag is enforced at login).
- The CSP allows `'unsafe-inline'` styles, because several UI libraries inject inline style attributes.
