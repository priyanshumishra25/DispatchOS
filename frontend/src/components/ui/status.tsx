import { Badge } from "./primitives";
import { driverStatusMeta, orderStatusMeta, priorityMeta } from "@/lib/domain";
import type { DriverAvailability, OrderPriority, OrderStatus } from "@/types";

export const OrderStatusBadge = ({ status }: { status: OrderStatus }) => <Badge tone={orderStatusMeta[status].tone} dot>{orderStatusMeta[status].label}</Badge>;
export const DriverStatusBadge = ({ status }: { status: DriverAvailability }) => <Badge tone={driverStatusMeta[status].tone} dot>{driverStatusMeta[status].label}</Badge>;
export const PriorityBadge = ({ priority }: { priority: OrderPriority }) => <Badge tone={priorityMeta[priority].tone}>{priorityMeta[priority].label}</Badge>;
