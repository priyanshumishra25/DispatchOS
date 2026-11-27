import { render } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, RouterProvider } from "react-router";
import type { ReactNode } from "react";
import { Toaster } from "sonner";
import { TooltipProvider } from "@/components/ui/overlay";

export function renderWithProviders(ui: ReactNode, { path = "/", routes }: { path?: string; routes?: { path: string; element: ReactNode }[] } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  const router = createMemoryRouter(routes ?? [{ path: "*", element: ui }], { initialEntries: [path] });
  return {
    client,
    router,
    ...render(
      <QueryClientProvider client={client}>
        <TooltipProvider><RouterProvider router={router} /><Toaster /></TooltipProvider>
      </QueryClientProvider>,
    ),
  };
}
