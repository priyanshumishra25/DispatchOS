import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Navigate, useLocation } from "react-router";
import type { ReactNode } from "react";
import { api, ApiError, ensureCsrf, unwrap } from "@/lib/api";
import { operations } from "@/features/operations/store";
import type { Me } from "@/types";

export const meQueryKey = ["auth", "me"] as const;

export function useMe() {
  return useQuery({
    queryKey: meQueryKey,
    queryFn: async () => {
      try {
        return await unwrap(api.GET("/api/v1/auth/me"));
      } catch (e) {
        if (e instanceof ApiError && e.status === 401) return null;
        throw e;
      }
    },
    staleTime: 5 * 60_000,
    retry: false,
  });
}

export function useLogin() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { email: string; password: string }) => {
      await ensureCsrf(true);
      const me = await unwrap(api.POST("/api/v1/auth/login", { body: input }));
      return me;
    },
    onSuccess: (me) => qc.setQueryData(meQueryKey, me),
  });
}

export function useLogout() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/auth/logout")),
    onSettled: () => {
      operations.stop();
      qc.clear();
      qc.setQueryData(meQueryKey, null);
    },
  });
}

export function hasRole(me: Me | null | undefined, ...roles: string[]) {
  return !!me && me.roles.some((r) => roles.includes(r));
}

export const canDispatch = (me: Me | null | undefined) => hasRole(me, "Administrator", "Dispatcher");
export const canAdminister = (me: Me | null | undefined) => hasRole(me, "Administrator");

export function RequireAuth({ children }: { children: ReactNode }) {
  const { data: me, isLoading } = useMe();
  const location = useLocation();
  if (isLoading) return <div className="grid h-full place-items-center text-sm text-muted">Loading…</div>;
  if (!me) return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  return <>{children}</>;
}
