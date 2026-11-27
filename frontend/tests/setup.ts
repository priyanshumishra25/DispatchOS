import "@testing-library/jest-dom/vitest";
import { afterAll, afterEach, beforeAll, vi } from "vitest";
import { cleanup } from "@testing-library/react";
import { server } from "./unit/server";

// MapLibre needs WebGL, which jsdom lacks; map rendering is covered by the Playwright suite.
vi.mock("@/components/map/FleetMap", () => ({ FleetMap: () => null }));

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => { server.resetHandlers(); cleanup(); });
afterAll(() => server.close());

document.cookie = "XSRF-TOKEN=test-token";
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;
window.HTMLElement.prototype.scrollIntoView ??= () => {};
window.HTMLElement.prototype.hasPointerCapture ??= () => false;

// jsdom's AbortSignal is not accepted by Node's Request (used by React Router's data router during navigation).
// Test-only shim: drop the signal; aborting navigations is not under test here.
const NodeRequest = globalThis.Request;
globalThis.Request = class extends NodeRequest {
  constructor(input: RequestInfo | URL, init?: RequestInit) {
    if (init?.signal) {
      const rest: RequestInit = { ...init };
      delete rest.signal;
      super(input, rest);
    } else {
      super(input, init);
    }
  }
} as typeof Request;
