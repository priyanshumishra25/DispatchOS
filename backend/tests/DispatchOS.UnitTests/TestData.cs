using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;

namespace DispatchOS.UnitTests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly Guid Org = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Location Cbd = new("1 George St, Sydney", -33.8735, 151.2070, "Sydney CBD");
    public static readonly Location SurryHills = new("10 Crown St, Surry Hills", -33.8860, 151.2110, "Surry Hills");

    public static DeliveryOrder Order(decimal weight = 2, OrderPriority priority = OrderPriority.Normal, string reference = "T-1") =>
        DeliveryOrder.Create(Org, reference, "Customer", Cbd, SurryHills, priority, weight, Now.AddHours(2), Now);

    public static (Driver Driver, Vehicle Vehicle) OnDutyDriver(int capacity = 2, VehicleType type = VehicleType.Car)
    {
        var vehicle = Vehicle.Create(Org, "TEST1", type, Vehicle.DefaultCapacityKg(type), Now);
        var driver = Driver.Create(Org, "Test Driver", "T-01", capacity, Now);
        driver.AssignVehicle(vehicle);
        driver.GoOnDuty(Now);
        return (driver, vehicle);
    }
}
