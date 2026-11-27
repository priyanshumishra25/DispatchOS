import { describe, expect, it } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { LoginPage } from "@/features/auth/LoginPage";
import { renderWithProviders } from "./render";
import { me, server } from "./server";

const unauthenticated = http.get("*/api/v1/auth/me", () => HttpResponse.json({ title: "Unauthorized" }, { status: 401 }));

describe("LoginPage", () => {
  it("validates input before calling the API", async () => {
    server.use(unauthenticated);
    renderWithProviders(<LoginPage />, { path: "/login" });
    await userEvent.click(await screen.findByRole("button", { name: /sign in/i }));
    expect(await screen.findByText("Enter a valid email")).toBeInTheDocument();
    expect(screen.getByText("Password is required")).toBeInTheDocument();
  });

  it("shows the server's message for invalid credentials", async () => {
    server.use(unauthenticated, http.post("*/api/v1/auth/login", () =>
      HttpResponse.json({ title: "Invalid email or password", code: "auth.invalid_credentials", status: 401 }, { status: 401 })));
    renderWithProviders(<LoginPage />, { path: "/login" });
    await userEvent.type(await screen.findByLabelText("Email"), "dispatcher@harbourcity.demo");
    await userEvent.type(screen.getByLabelText("Password"), "wrong");
    await userEvent.click(screen.getByRole("button", { name: /sign in/i }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Invalid email or password");
  });

  it("signs in with the CSRF header and navigates to the dashboard", async () => {
    let csrfHeader: string | null = null;
    server.use(unauthenticated, http.post("*/api/v1/auth/login", ({ request }) => {
      csrfHeader = request.headers.get("X-XSRF-TOKEN");
      return HttpResponse.json(me);
    }));
    const { router } = renderWithProviders(null, { path: "/login", routes: [{ path: "/login", element: <LoginPage /> }, { path: "/", element: <p>Dashboard</p> }] });
    await userEvent.type(await screen.findByLabelText("Email"), "dispatcher@harbourcity.demo");
    await userEvent.type(screen.getByLabelText("Password"), "Correct-Password-1");
    await userEvent.click(screen.getByRole("button", { name: /sign in/i }));
    await waitFor(() => expect(router.state.location.pathname).toBe("/"));
    expect(csrfHeader).toBe("test-token");
  });
});
