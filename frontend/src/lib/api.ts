import createClient, { type Middleware } from "openapi-fetch";
import type { paths } from "@/types/api.gen";

/** RFC 9457 problem returned by the API, with DispatchOS' stable machine-readable `code`. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly title: string;
  readonly detail?: string;
  readonly errors?: Record<string, string[]>;
  readonly correlationId?: string;

  constructor(status: number, body: Partial<ProblemBody> | undefined) {
    super(body?.detail ?? body?.title ?? `Request failed (${status})`);
    this.status = status;
    this.code = body?.code ?? (status === 401 ? "auth.unauthenticated" : `http.${status}`);
    this.title = body?.title ?? "Request failed";
    this.detail = body?.detail;
    this.errors = body?.errors;
    this.correlationId = body?.correlationId;
  }

  get isConflict() {
    return this.status === 409;
  }
}

interface ProblemBody {
  title: string;
  detail: string;
  code: string;
  errors: Record<string, string[]>;
  correlationId: string;
}

const CSRF_COOKIE = "XSRF-TOKEN";
const CSRF_HEADER = "X-XSRF-TOKEN";

function readCookie(name: string): string | undefined {
  return document.cookie
    .split("; ")
    .find((c) => c.startsWith(`${name}=`))
    ?.slice(name.length + 1);
}

let csrfPromise: Promise<void> | null = null;

/** Obtains a CSRF token (stored by the server in a readable cookie). Re-issued after login/logout. */
export async function ensureCsrf(force = false): Promise<void> {
  if (!force && readCookie(CSRF_COOKIE)) return;
  csrfPromise ??= fetch(`${origin()}/api/v1/auth/csrf`, { credentials: "same-origin" })
    .then(() => undefined)
    .finally(() => {
      csrfPromise = null;
    });
  await csrfPromise;
}

const csrfMiddleware: Middleware = {
  async onRequest({ request }) {
    if (request.method === "GET" || request.method === "HEAD") return request;
    await ensureCsrf();
    const token = readCookie(CSRF_COOKIE);
    if (token) request.headers.set(CSRF_HEADER, decodeURIComponent(token));
    return request;
  },
};

/** Same-origin absolute base (the SPA is served behind the same host as the API). */
function origin() {
  return typeof window !== "undefined" ? window.location.origin : "";
}

// fetch is resolved per call (not captured at module load) so interceptors/polyfills apply.
export const api = createClient<paths>({ baseUrl: origin(), credentials: "same-origin", fetch: (request) => globalThis.fetch(request) });
api.use(csrfMiddleware);

type Result<T> = { data?: T; error?: unknown; response: Response };

/** Unwraps an openapi-fetch result, throwing a typed ApiError for problem responses. */
export async function unwrap<T>(promise: Promise<Result<T>>): Promise<T> {
  const { data, error, response } = await promise;
  if (!response.ok) throw new ApiError(response.status, (error ?? undefined) as Partial<ProblemBody> | undefined);
  return data as T;
}

/** Human-friendly message for toasts. */
export function describeError(err: unknown): string {
  if (err instanceof ApiError) {
    if (err.errors) {
      const first = Object.values(err.errors)[0]?.[0];
      if (first) return first;
    }
    return err.detail ?? err.title;
  }
  return err instanceof Error ? err.message : "Something went wrong";
}
