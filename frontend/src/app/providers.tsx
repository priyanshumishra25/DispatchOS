import { MutationCache, QueryCache, QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Toaster, toast } from "sonner";
import type { ReactNode } from "react";
import { ApiError } from "@/lib/api";
import { TooltipProvider } from "@/components/ui/overlay";
import { meQueryKey } from "@/features/auth/auth";

function onAuthLost(client: QueryClient, error: unknown) {
  if (error instanceof ApiError && error.status === 401) client.setQueryData(meQueryKey, null);
}

export function createQueryClient() {
  const client: QueryClient = new QueryClient({
    queryCache: new QueryCache({ onError: (e) => onAuthLost(client, e) }),
    mutationCache: new MutationCache({ onError: (e) => onAuthLost(client, e) }),
    defaultOptions: {
      queries: {
        staleTime: 15_000,
        refetchOnWindowFocus: false,
        retry: (count, error) => !(error instanceof ApiError && error.status < 500) && count < 2,
      },
    },
  });
  return client;
}

export function Providers({ children, client }: { children: ReactNode; client: QueryClient }) {
  return (
    <QueryClientProvider client={client}>
      <TooltipProvider>
        {children}
        <Toaster theme="system" position="bottom-right" toastOptions={{ classNames: { toast: "!bg-surface !text-text !border-border !rounded-xl" } }} />
      </TooltipProvider>
    </QueryClientProvider>
  );
}

export { toast };
