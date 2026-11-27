import { useMutation, useQuery, keepPreviousData } from "@tanstack/react-query";
import { api, unwrap } from "@/lib/api";
import { operations } from "@/features/operations/store";
import type { DriverAvailability } from "@/types";

export function useDrivers(f: { status?: DriverAvailability[]; search?: string; sort?: string; page?: number }) {
  return useQuery({
    queryKey: ["drivers", f],
    queryFn: () => unwrap(api.GET("/api/v1/drivers", { params: { query: { Status: f.status, Search: f.search || undefined, Sort: f.sort, Page: f.page, PageSize: 25 } } })),
    placeholderData: keepPreviousData,
  });
}

export function useDriver(id: string | null) {
  return useQuery({ queryKey: ["driver", id], queryFn: () => unwrap(api.GET("/api/v1/drivers/{id}", { params: { path: { id: id! } } })), enabled: !!id });
}

export function useDutyStatus() {
  return useMutation({
    mutationFn: (v: { id: string; status: "OnDuty" | "Offline" | "Unavailable"; reason?: string; failLoadedOrders?: boolean }) =>
      unwrap(api.POST("/api/v1/drivers/{id}/duty-status", { params: { path: { id: v.id } }, body: { status: v.status, reason: v.reason ?? null, expectedVersion: null, failLoadedOrders: v.failLoadedOrders ?? false } })),
    onSuccess: (d) => operations.upsertDriver(d),
  });
}
