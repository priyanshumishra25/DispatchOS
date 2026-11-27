import type { components } from "./api.gen";

type S = components["schemas"];
export type Order = S["OrderSummaryDto"];
export type OrderDetail = S["OrderDetailDto"];
export type OrderStatus = S["OrderStatus"];
export type OrderPriority = S["OrderPriority"];
export type OrderAction = S["OrderAction"];
export type Driver = S["DriverSummaryDto"];
export type DriverDetail = S["DriverDetailDto"];
export type DriverAvailability = S["DriverAvailability"];
export type Vehicle = S["VehicleDto"];
export type VehicleType = S["VehicleType"];
export type VehicleStatus = S["VehicleStatus"];
export type Alert = S["AlertDto"];
export type Me = S["MeDto"];
export type Snapshot = S["OperationsSnapshotDto"];
export type SimulationStatus = S["SimulationStatusDto"];
export type Scenario = S["ScenarioDto"];
export type ScenarioKind = S["ScenarioKind"];
export type Recommendation = S["DispatchRecommendationDto"];
export type CandidateScore = S["CandidateScoreDto"];
export type AuditEvent = S["AuditEventDto"];
export type Overview = S["OverviewDto"];
export type Trends = S["TrendsDto"];
export type Utilisation = S["UtilisationDto"];
export type StrategyComparison = S["StrategyComparisonDto"];
export type Zone = S["ZoneDto"];
export type Diagnostics = S["DiagnosticsDto"];
export type DispatchStrategy = S["DispatchStrategyKind"];
export type User = S["UserDto"];

export interface RealtimeEnvelope {
  eventId: string;
  sequence: number;
  type: string;
  occurredAt: string;
  correlationId: string;
  payload: Record<string, unknown>;
}
