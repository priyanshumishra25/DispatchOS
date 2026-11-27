using DispatchOS.Domain.Common;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;

namespace DispatchOS.UnitTests.Fleet;

public class DriverTests
{
    [Fact]
    public void New_drivers_are_offline_and_cannot_accept_work()
    {
        var vehicle = Vehicle.Create(TestData.Org, "V1", VehicleType.Car, 150, TestData.Now);
        var d = Driver.Create(TestData.Org, "N", "C-1", 2, TestData.Now);
        d.AssignVehicle(vehicle);
        Assert.Equal(DriverAvailability.Offline, d.AvailabilityStatus);
        Assert.Equal("driver.not_available", Assert.Throws<DomainException>(() => d.EnsureCanAccept(1, vehicle)).Code);
    }

    [Fact]
    public void Status_is_derived_from_workload_while_on_duty()
    {
        var (d, v) = TestData.OnDutyDriver(capacity: 2);
        Assert.Equal(DriverAvailability.Available, d.AvailabilityStatus);
        d.ReserveCapacity(1, v, TestData.Now);
        Assert.Equal(DriverAvailability.Assigned, d.AvailabilityStatus);
        d.MarkLoaded(TestData.Now);
        Assert.Equal(DriverAvailability.OnDelivery, d.AvailabilityStatus);
        d.ReleaseCapacity(wasLoaded: true, TestData.Now);
        Assert.Equal(DriverAvailability.Available, d.AvailabilityStatus);
        Assert.Equal(0, d.ActiveAssignmentCount);
        Assert.Equal(0, d.LoadedOrderCount);
    }

    [Fact]
    public void Cannot_exceed_capacity()
    {
        var (d, v) = TestData.OnDutyDriver(capacity: 1);
        d.ReserveCapacity(1, v, TestData.Now);
        var ex = Assert.Throws<DomainException>(() => d.ReserveCapacity(1, v, TestData.Now));
        Assert.Equal("driver.capacity_exceeded", ex.Code);
        Assert.Equal(1, d.ActiveAssignmentCount);
    }

    [Fact]
    public void Vehicle_payload_and_status_are_enforced()
    {
        var (d, v) = TestData.OnDutyDriver(type: VehicleType.Bicycle);
        Assert.Equal("vehicle.over_capacity", Assert.Throws<DomainException>(() => d.EnsureCanAccept(50, v)).Code);
        v.SetStatus(VehicleStatus.Maintenance);
        Assert.Equal("vehicle.not_operational", Assert.Throws<DomainException>(() => d.EnsureCanAccept(1, v)).Code);
    }

    [Fact]
    public void Driver_without_vehicle_cannot_accept()
    {
        var d = Driver.Create(TestData.Org, "N", "C-1", 2, TestData.Now);
        d.GoOnDuty(TestData.Now);
        Assert.Equal("driver.no_vehicle", Assert.Throws<DomainException>(() => d.EnsureCanAccept(1, null)).Code);
    }

    [Fact]
    public void Cannot_go_offline_or_unavailable_with_active_work()
    {
        var (d, v) = TestData.OnDutyDriver();
        d.ReserveCapacity(1, v, TestData.Now);
        Assert.Equal("driver.has_active_work", Assert.Throws<DomainException>(() => d.GoOffline(TestData.Now)).Code);
        Assert.Equal("driver.has_active_work", Assert.Throws<DomainException>(() => d.MarkUnavailable("x", TestData.Now)).Code);
    }

    [Fact]
    public void Capacity_cannot_be_reduced_below_current_workload()
    {
        var (d, v) = TestData.OnDutyDriver(capacity: 3);
        d.ReserveCapacity(1, v, TestData.Now);
        d.ReserveCapacity(1, v, TestData.Now);
        Assert.Equal("driver.capacity_below_workload", Assert.Throws<DomainException>(() => d.UpdateProfile("N", 1)).Code);
    }

    [Fact]
    public void Location_updates_are_latest_wins()
    {
        var d = Driver.Create(TestData.Org, "N", "C-1", 2, TestData.Now);
        d.UpdateLocation(new GeoPoint(-33.80, 151.10), TestData.Now.AddSeconds(10));
        d.UpdateLocation(new GeoPoint(-33.90, 151.20), TestData.Now.AddSeconds(5)); // older report arrives late
        Assert.Equal(-33.80, d.LastKnownLatitude);
    }

    [Fact]
    public void Availability_changes_raise_auditable_events()
    {
        var (d, _) = TestData.OnDutyDriver();
        var change = d.DomainEvents.OfType<DriverAvailabilityChanged>().Single();
        Assert.Equal(DriverAvailability.Offline, change.From);
        Assert.Equal(DriverAvailability.Available, change.To);
        Assert.Equal("driver.available", change.Action);
    }
}
