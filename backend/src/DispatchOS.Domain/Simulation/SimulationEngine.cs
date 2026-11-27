using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;

namespace DispatchOS.Domain.Simulation;

public sealed record FleetMember(Guid DriverId, Guid VehicleId, string Name, string CallSign, int Capacity,
    VehicleType VehicleType, decimal VehicleCapacityKg, string Registration, GeoPoint Start, string HomeZone);

/// <summary>
/// Deterministic fleet simulation. <see cref="Plan"/> is a pure function of
/// (scenario, seed, run id, world, engine state, strategy): it returns the actions for one tick and
/// applies them to the in-memory world and state as it goes, so later steps in the same tick see
/// earlier ones. Every iteration is over deterministically sorted collections and every random draw
/// comes from a <see cref="Pcg32"/> stream derived from (seed, tick).
/// </summary>
public static class SimulationEngine
{
    private static readonly string[] FirstNames =
        ["Olivia", "Liam", "Mia", "Noah", "Isla", "Jack", "Ava", "William", "Grace", "Oliver", "Chloe", "Leo", "Zoe", "Lucas",
         "Ruby", "Henry", "Ella", "Thomas", "Amelia", "James", "Priya", "Arjun", "Mei", "Wei", "Aisha", "Omar", "Sofia", "Mateo",
         "Hana", "Kenji", "Lena", "Nikos", "Tane", "Aroha", "Fatima", "Daniel"];
    private static readonly string[] LastNames =
        ["Nguyen", "Smith", "Williams", "Brown", "Wilson", "Taylor", "Patel", "Chen", "Kumar", "Martin", "Anderson", "Lee",
         "Walker", "Harris", "Kelly", "Singh", "Wang", "Murphy", "Rossi", "Papadopoulos", "Ali", "Khan", "Garcia", "Tran"];
    private static readonly string[] Businesses =
        ["Harbourside Café", "Paddington Florist", "Glebe Books", "Coastal Pharmacy", "Opal Electronics", "Wattle Bakery",
         "Eastside Hardware", "Jacaranda Studio", "Bluegum Grocers", "Southern Cross Dental", "Kookaburra Print Co", "Ironbark Gym"];
    private static readonly string[] FailureReasons =
        ["Customer not home", "Address inaccessible", "Recipient refused delivery", "Parcel damaged in transit", "No safe place to leave parcel"];

    public static IReadOnlyList<FleetMember> GenerateFleet(ScenarioDefinition scenario, int seed, Guid runId)
    {
        var rng = new Pcg32(unchecked((ulong)seed), 0xF1EE7UL);
        var types = new (VehicleType Item, double Weight)[]
            { (VehicleType.Bicycle, 0.12), (VehicleType.Motorcycle, 0.18), (VehicleType.Car, 0.38), (VehicleType.Van, 0.27), (VehicleType.Truck, 0.05) };
        var fleet = new List<FleetMember>(scenario.DriverCount);
        for (var i = 0; i < scenario.DriverCount; i++)
        {
            var zone = SydneyGeography.Zones[i % SydneyGeography.Zones.Count];
            var type = rng.Weighted(types);
            var capacity = type switch
            {
                VehicleType.Bicycle => 2,
                VehicleType.Motorcycle => 2,
                VehicleType.Car => 3,
                VehicleType.Van => 4,
                _ => 2,
            };
            fleet.Add(new FleetMember(
                DeterministicIds.For(runId, "driver", i), DeterministicIds.For(runId, "vehicle", i),
                $"{rng.Pick(FirstNames)} {rng.Pick(LastNames)}", $"SYD-{i + 1:D2}", capacity, type,
                Vehicle.DefaultCapacityKg(type), $"SIM{i + 1:D3}", SydneyGeography.RandomPoint(zone, rng), zone.Name));
        }
        return fleet;
    }

    public static TickPlan Plan(ScenarioDefinition scenario, int seed, Guid runId, SimWorld world, EngineState state,
        DispatchStrategyKind strategy = DispatchStrategyKind.Weighted)
    {
        var rng = Pcg32.ForTick(seed, world.Tick);
        // Demand (order arrivals) draws from its own stream so it is identical regardless of dispatch
        // decisions ("common random numbers") — strategy comparisons then differ only by dispatch.
        var demand = Pcg32.ForTick(seed, world.Tick, salt: 0xDE3A9D);
        var actions = new List<SimAction>();
        var drivers = world.Drivers.OrderBy(d => d.CallSign, StringComparer.Ordinal).ToList();

        if (!state.Bootstrapped)
        {
            var onDuty = (int)Math.Round(drivers.Count * scenario.OnDutyFraction);
            foreach (var d in drivers.Take(onDuty).Where(d => !d.OnDuty))
                Emit(new SetOnDutyAction(d.Id, d.CallSign));
            for (var i = 0; i < scenario.InitialOrders; i++)
                CreateOrder(demand, initial: true);
            state.Bootstrapped = true;
            return new TickPlan(actions);
        }

        ReturnDriversFromBreaks();
        Breakdowns();
        RandomUnavailability();
        Movement();
        Requeue();
        Arrivals();
        Dispatch();
        return new TickPlan(actions);

        // ---- steps ---------------------------------------------------------------------------

        void ReturnDriversFromBreaks()
        {
            foreach (var d in drivers.Where(d => d.Status == DriverAvailability.Unavailable))
            {
                var s = state.For(d.CallSign);
                if (!s.BrokenDown && s.UnavailableUntilTick > 0 && world.Tick >= s.UnavailableUntilTick)
                {
                    s.UnavailableUntilTick = 0;
                    Emit(new SetOnDutyAction(d.Id, d.CallSign));
                }
            }
        }

        void Breakdowns()
        {
            if (world.Tick != scenario.BreakdownTick) return;
            var victims = drivers.Where(d => d.OnDuty && world.LoadedCount(d.Id) > 0).Take(scenario.BreakdownCount).ToList();
            if (victims.Count < scenario.BreakdownCount)
                victims.AddRange(drivers.Where(d => d.OnDuty && world.ActiveCount(d.Id) > 0 && !victims.Contains(d))
                    .Take(scenario.BreakdownCount - victims.Count));
            foreach (var d in victims)
            {
                state.For(d.CallSign).BrokenDown = true;
                state.Stats.Breakdowns++;
                Emit(new DriverUnavailableAction(d.Id, d.CallSign, "Vehicle breakdown", FailLoaded: true, Breakdown: true));
            }
        }

        void RandomUnavailability()
        {
            foreach (var d in drivers.Where(d => d.OnDuty))
            {
                if (world.LoadedCount(d.Id) > 0 || !rng.Chance(scenario.UnavailabilityProbability)) continue;
                state.For(d.CallSign).UnavailableUntilTick = world.Tick + rng.Next(30, 90);
                state.Stats.Unavailability++;
                Emit(new DriverUnavailableAction(d.Id, d.CallSign, "Unscheduled break", FailLoaded: false, Breakdown: false));
            }
        }

        void Movement()
        {
            var kmPerTick = scenario.DriverSpeedKmh * SimulationRun.SimulatedSecondsPerTick / 3600.0;
            var moves = new List<DriverMove>();
            var progress = new List<SimAction>();
            foreach (var d in drivers.Where(d => d.OnDuty))
            {
                var task = CurrentTask(d.Id);
                if (task is null) continue;
                if (task.Status == OrderStatus.Assigned)
                {
                    progress.Add(new AdvanceOrderAction(task.Id, task.ReferenceNumber, SimOrderStep.StartPickup, null));
                    task.Status = OrderStatus.EnRouteToPickup;
                }

                var s = state.For(d.CallSign);
                if (world.Tick < s.DelayedUntilTick) continue;
                if (rng.Chance(scenario.DelayProbability))
                {
                    s.DelayedUntilTick = world.Tick + rng.Next(6, 20);
                    state.Stats.Delays++;
                    continue;
                }

                var loaded = OrderStateMachine.IsLoaded(task.Status);
                var target = loaded ? task.Dropoff : task.Pickup;
                var next = GeoMath.StepTowards(d.Position, target, kmPerTick * (0.85 + 0.3 * rng.NextDouble()));
                d.Latitude = Math.Round(next.Latitude, 6);
                d.Longitude = Math.Round(next.Longitude, 6);
                moves.Add(new DriverMove(d.Id, d.Latitude, d.Longitude));
                if (next != target) continue;

                if (!loaded)
                {
                    progress.Add(new AdvanceOrderAction(task.Id, task.ReferenceNumber, SimOrderStep.ConfirmPickup, null));
                    progress.Add(new AdvanceOrderAction(task.Id, task.ReferenceNumber, SimOrderStep.StartTransit, null));
                    task.Status = OrderStatus.InTransit;
                }
                else if (rng.Chance(scenario.FailureProbability))
                {
                    var reason = rng.Pick(FailureReasons);
                    progress.Add(new AdvanceOrderAction(task.Id, task.ReferenceNumber, SimOrderStep.Fail, reason));
                    task.Status = OrderStatus.Failed;
                    task.Attempts++;
                    state.Stats.Failed++;
                }
                else
                {
                    progress.Add(new AdvanceOrderAction(task.Id, task.ReferenceNumber, SimOrderStep.Deliver, null));
                    task.Status = OrderStatus.Delivered;
                    state.Stats.Delivered++;
                    if (world.SimTime <= task.SimDeliverBy) state.Stats.DeliveredOnTime++;
                    state.Stats.TotalDeliveryMinutes += (world.SimTime - task.SimCreatedAt).TotalMinutes;
                }
            }
            if (moves.Count > 0) Emit(new MoveDriversAction(moves));
            actions.AddRange(progress);
        }

        void Requeue()
        {
            foreach (var o in world.Orders.Where(o => o.Managed && o.Status == OrderStatus.Failed && o.Attempts < DeliveryOrder.MaxDeliveryAttempts)
                         .OrderBy(o => o.ReferenceNumber, StringComparer.Ordinal).ToList())
            {
                o.Status = OrderStatus.Pending;
                o.DriverId = null;
                state.Stats.Requeued++;
                Emit(new AdvanceOrderAction(o.Id, o.ReferenceNumber, SimOrderStep.Requeue, null));
            }
        }

        void Arrivals()
        {
            var n = demand.Poisson(scenario.ArrivalRateAt(world.Tick));
            for (var i = 0; i < n; i++) CreateOrder(demand, initial: false);
            if (scenario.UrgentBurstEvery > 0 && world.Tick % scenario.UrgentBurstEvery == 0)
                for (var i = 0; i < scenario.UrgentBurstSize; i++)
                    CreateOrder(demand, initial: false, forcedPriority: OrderPriority.Urgent, forcedZone: "Sydney CBD");
        }

        void Dispatch()
        {
            var pending = world.Orders.Where(o => o.Managed && o.Status == OrderStatus.Pending && o.SimCreatedAt < world.SimTime)
                .Select(o => new DispatchOrder(o.Id, o.ReferenceNumber, o.Pickup, o.Dropoff, o.Priority, o.WeightKg, o.SimDeliverBy))
                .ToList();
            if (pending.Count == 0) return;
            var candidates = drivers.Select(d => new DispatchCandidate(d.Id, d.CallSign, d.Position, d.Status,
                world.ActiveCount(d.Id), d.Capacity, d.VehicleType, d.VehicleCapacityKg, d.VehicleOperational,
                LastQueuedDropoff(d.Id))).ToList();
            var plan = BatchDispatchPlanner.Plan(pending, candidates, world.SimTime, strategy, maxAssignments: 40);

            var contended = 0;
            foreach (var p in plan)
            {
                var order = world.Orders.First(o => o.Id == p.Decision.Order.OrderId);
                var assign = new AssignOrderAction(order.Id, p.DriverId, p.Decision.Selected!, p.Decision);
                if (scenario.ContendingDispatchers > 1 && contended < scenario.ContendedOrdersPerTick && p.Decision.Ranked.Count > 1)
                {
                    contended++;
                    var rivals = p.Decision.Ranked.Take(scenario.ContendingDispatchers).Select(r => r.DriverId).ToList();
                    state.Stats.ContendedAttempts += rivals.Count;
                    Emit(new ContendedAssignAction(order.Id, rivals, assign));
                }
                else
                {
                    Emit(assign);
                }
                order.Status = OrderStatus.Assigned;
                order.DriverId = p.DriverId;
                order.AssignSeq = ++state.AssignSeq;
                state.Stats.Assigned++;
                state.Stats.TotalPickupKm += p.Decision.Selected!.PickupDistanceKm;
                var drv = drivers.First(d => d.Id == p.DriverId);
                if (drv.Status == DriverAvailability.Available) drv.Status = DriverAvailability.Assigned;
            }
        }

        // ---- helpers -------------------------------------------------------------------------

        GeoPoint? LastQueuedDropoff(Guid driverId) =>
            world.Orders.Where(o => o.DriverId == driverId && OrderStateMachine.HoldsDriverCapacity(o.Status))
                .OrderByDescending(o => o.AssignSeq).ThenByDescending(o => o.ReferenceNumber, StringComparer.Ordinal)
                .Select(o => (GeoPoint?)o.Dropoff).FirstOrDefault();

        SimOrder? CurrentTask(Guid driverId) =>
            world.Orders.Where(o => o.DriverId == driverId && OrderStateMachine.HoldsDriverCapacity(o.Status))
                .OrderByDescending(o => OrderStateMachine.IsLoaded(o.Status))
                .ThenByDescending(o => o.Status == OrderStatus.EnRouteToPickup)
                .ThenBy(o => o.AssignSeq)
                .ThenBy(o => o.ReferenceNumber, StringComparer.Ordinal)
                .FirstOrDefault();

        void CreateOrder(Pcg32 r, bool initial, OrderPriority? forcedPriority = null, string? forcedZone = null)
        {
            var n = ++state.OrdersCreated;
            var pickupZone = forcedZone is null ? r.Pick(SydneyGeography.Zones) : SydneyGeography.ByName(forcedZone);
            var dropZone = r.Chance(0.6) ? pickupZone : SydneyGeography.ByName(r.Pick(pickupZone.Neighbours));
            var pickup = SydneyGeography.RandomPoint(pickupZone, r);
            var dropoff = SydneyGeography.RandomPoint(dropZone, r);
            var priority = forcedPriority ?? r.Weighted(scenario.PriorityMix);
            var weight = Math.Round((decimal)r.Weighted<double>([(r.NextDouble() * 4 + 0.2, 0.55), (r.NextDouble() * 20 + 4, 0.25),
                (r.NextDouble() * 100 + 20, 0.15), (r.NextDouble() * 600 + 100, 0.05)]), 1);
            var sla = ScenarioCatalog.SlaMinutes(priority);
            var deadline = world.SimTime.AddMinutes(initial ? r.Next(Math.Min(45, sla), sla + 120) : sla);
            var customer = r.Chance(0.35) ? r.Pick(Businesses) : $"{r.Pick(FirstNames)} {r.Pick(LastNames)}";
            var id = DeterministicIds.For(runId, "order", n);
            var reference = $"SIM-{n:D5}";
            Emit(new CreateOrderAction(id, reference, customer,
                new Location(SydneyGeography.RandomAddress(pickupZone, r), pickup.Latitude, pickup.Longitude, pickupZone.Name),
                new Location(SydneyGeography.RandomAddress(dropZone, r), dropoff.Latitude, dropoff.Longitude, dropZone.Name),
                priority, weight, deadline));
            world.Orders.Add(new SimOrder
            {
                Id = id, ReferenceNumber = reference, Status = OrderStatus.Pending, Pickup = pickup, Dropoff = dropoff,
                Priority = priority, WeightKg = weight, SimDeliverBy = deadline, SimCreatedAt = world.SimTime,
            });
            state.Stats.Created++;
        }

        void Emit(SimAction a)
        {
            actions.Add(a);
            ApplyToWorld(a);
        }

        void ApplyToWorld(SimAction a)
        {
            switch (a)
            {
                case SetOnDutyAction on:
                {
                    var d = drivers.First(x => x.Id == on.DriverId);
                    d.Status = world.ActiveCount(d.Id) > 0 ? DriverAvailability.Assigned : DriverAvailability.Available;
                    break;
                }
                case DriverUnavailableAction un:
                {
                    var d = drivers.First(x => x.Id == un.DriverId);
                    foreach (var o in world.Orders.Where(o => o.DriverId == d.Id && OrderStateMachine.HoldsDriverCapacity(o.Status)))
                    {
                        if (OrderStateMachine.IsLoaded(o.Status)) { o.Status = OrderStatus.Failed; o.Attempts++; state.Stats.Failed++; }
                        else { o.Status = OrderStatus.Pending; o.DriverId = null; }
                    }
                    d.Status = DriverAvailability.Unavailable;
                    if (un.Breakdown) d.VehicleOperational = false;
                    break;
                }
            }
        }
    }
}
