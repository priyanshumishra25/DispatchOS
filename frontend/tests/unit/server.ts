import { setupServer } from "msw/node";
import { http, HttpResponse } from "msw";
import type { Driver, Me, Order } from "@/types";

export const me: Me = {
  userId: "u1", email: "dispatcher@harbourcity.demo", displayName: "Dana Dispatcher", roles: ["Dispatcher"],
  organisation: { id: "org1", name: "Harbour City Logistics (Demo)" }, driverId: null,
};

export function order(overrides: Partial<Order> = {}): Order {
  return {
    id: "o1", referenceNumber: "DO-1", customerName: "Ada", status: "Pending", priority: "Normal", weightKg: 2,
    pickup: { address: "1 George St", latitude: -33.87, longitude: 151.2, zone: "Sydney CBD" },
    dropoff: { address: "10 Crown St", latitude: -33.88, longitude: 151.21, zone: "Surry Hills" },
    assignedDriverId: null, createdAt: new Date().toISOString(), scheduledPickupAt: null,
    deliverBy: new Date(Date.now() + 3600_000).toISOString(), assignedAt: null, pickedUpAt: null, deliveredAt: null,
    updatedAt: new Date().toISOString(), isDelayed: false, attemptCount: 0, lastFailureReason: null, isSimulated: false,
    simulatedDeliverBy: null, version: 1, ...overrides,
  };
}

export function driver(overrides: Partial<Driver> = {}): Driver {
  return {
    id: "d1", name: "Sam Driver", callSign: "SYD-01", availabilityStatus: "Available", maximumCapacity: 3, activeAssignmentCount: 0,
    loadedOrderCount: 0, assignedVehicleId: "v1", lastKnownLatitude: -33.87, lastKnownLongitude: 151.2,
    lastLocationUpdate: new Date().toISOString(), isSimulated: false, version: 1, ...overrides,
  };
}

export const server = setupServer(
  http.get("*/api/v1/auth/csrf", () => HttpResponse.json({ token: "test-token", headerName: "X-XSRF-TOKEN" })),
  http.get("*/api/v1/auth/me", () => HttpResponse.json(me)),
);
