import { useMutation, useQuery, useQueryClient, keepPreviousData } from "@tanstack/react-query";
import { toast } from "sonner";
import { api, ApiError, describeError, unwrap } from "@/lib/api";
import { newIdempotencyKey } from "@/lib/utils";
import { operations } from "@/features/operations/store";
import type { OrderAction, OrderPriority, OrderStatus, DispatchStrategy } from "@/types";

export interface OrderFilters {
  status?: OrderStatus[];
  priority?: OrderPriority;
  search?: string;
  delayed?: boolean;
  simulated?: boolean;
  sort?: string;
  page?: number;
  pageSize?: number;
}

export function useOrders(f: OrderFilters) {
  return useQuery({
    queryKey: ["orders", f],
    queryFn: () => unwrap(api.GET("/api/v1/orders", { params: { query: { Status: f.status, Priority: f.priority, Search: f.search || undefined, Delayed: f.delayed, Simulated: f.simulated, Sort: f.sort, Page: f.page, PageSize: f.pageSize } } })),
    placeholderData: keepPreviousData,
  });
}

export function useOrder(id: string | null) {
  return useQuery({
    queryKey: ["order", id],
    queryFn: () => unwrap(api.GET("/api/v1/orders/{id}", { params: { path: { id: id! } } })),
    enabled: !!id,
  });
}

export function useRecommendations(orderId: string | null, strategy: DispatchStrategy = "Weighted") {
  return useQuery({
    queryKey: ["recommendations", orderId, strategy],
    queryFn: () => unwrap(api.GET("/api/v1/dispatch/recommendations/{orderId}", { params: { path: { orderId: orderId! }, query: { strategy } } })),
    enabled: !!orderId,
    staleTime: 5_000,
  });
}

/** Explains conflicts in operator language; the server message is authoritative. */
export function conflictToast(err: unknown, fallback = "The order changed while you were working on it.") {
  if (err instanceof ApiError && err.isConflict) {
    toast.error("Conflict — your view was out of date", { description: err.detail ?? fallback });
  } else {
    toast.error(describeError(err));
  }
}

export function useTransition() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: { orderId: string; action: OrderAction; reason?: string; expectedVersion?: number; idempotencyKey?: string }) =>
      unwrap(api.POST("/api/v1/orders/{id}/transitions", {
        params: { path: { id: v.orderId } },
        headers: { "Idempotency-Key": v.idempotencyKey ?? newIdempotencyKey() },
        body: { action: v.action, reason: v.reason ?? null, expectedVersion: v.expectedVersion ?? null },
      })),
    onSuccess: (order) => {
      operations.upsertOrder(order);
      void qc.invalidateQueries({ queryKey: ["order", order.id] });
    },
  });
}

export function useAssign() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: { orderId: string; driverId: string; expectedVersion: number; idempotencyKey: string }) =>
      unwrap(api.POST("/api/v1/assignments", {
        headers: { "Idempotency-Key": v.idempotencyKey },
        body: { orderId: v.orderId, driverId: v.driverId, expectedVersion: v.expectedVersion },
      })),
    onSuccess: (r) => {
      operations.upsertOrder(r.order);
      operations.upsertDriver(r.driver);
      void qc.invalidateQueries({ queryKey: ["order", r.order.id] });
    },
  });
}

export function useReassign() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: { orderId: string; driverId: string; expectedVersion: number; reason?: string; idempotencyKey: string }) =>
      unwrap(api.POST("/api/v1/orders/{id}/reassign", {
        params: { path: { id: v.orderId } },
        headers: { "Idempotency-Key": v.idempotencyKey },
        body: { driverId: v.driverId, expectedVersion: v.expectedVersion, reason: v.reason ?? null },
      })),
    onSuccess: (r) => {
      operations.upsertOrder(r.order);
      void qc.invalidateQueries({ queryKey: ["order", r.order.id] });
    },
  });
}

export function useAutoAssign() {
  return useMutation({
    mutationFn: (v: { orderId: string; expectedVersion: number }) =>
      unwrap(api.POST("/api/v1/dispatch/auto-assign", { headers: { "Idempotency-Key": newIdempotencyKey() }, body: { orderId: v.orderId, expectedVersion: v.expectedVersion, strategy: "Weighted" } })),
    onSuccess: (r) => operations.upsertOrder(r.order),
  });
}
