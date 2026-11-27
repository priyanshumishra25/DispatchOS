using System.Net;
using System.Net.Http.Json;
using DispatchOS.Application.Realtime;
using DispatchOS.IntegrationTests.Infrastructure;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AuthAndSecurityTests(DispatchApiFactory factory)
{
    [Fact]
    public async Task Protected_endpoints_require_authentication()
    {
        var http = ApiClient.Anonymous(factory, out _);
        foreach (var url in new[] { "/api/v1/orders", "/api/v1/drivers", "/api/v1/auth/me", "/api/v1/realtime/snapshot", "/api/v1/analytics/overview" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Unsafe_requests_without_csrf_token_are_rejected()
    {
        var http = ApiClient.Anonymous(factory, out _);
        var res = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = Users.Dispatcher, password = DispatchApiFactory.Password });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("security.csrf", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Authenticated_requests_still_need_a_valid_csrf_header()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        client.Http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        client.Http.DefaultRequestHeaders.Add("X-XSRF-TOKEN", "forged");
        var r = await client.PostAsync<OrderSummaryDto>("/api/v1/orders", Fleet.NewOrder());
        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        Assert.Equal("security.csrf", r.Code);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_get_the_same_response()
    {
        var http = ApiClient.Anonymous(factory, out _);
        await ApiClient.RefreshCsrfAsync(http);
        var wrong = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = Users.Viewer, password = "Wrong-Password-1" });
        var unknown = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@nowhere.demo", password = "Wrong-Password-1" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Contains("auth.invalid_credentials", await wrong.Content.ReadAsStringAsync());
        Assert.Contains("auth.invalid_credentials", await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Auth_cookie_is_http_only_and_same_site_strict()
    {
        var http = ApiClient.Anonymous(factory, out _);
        await ApiClient.RefreshCsrfAsync(http);
        var res = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = Users.Viewer, password = DispatchApiFactory.Password });
        var cookie = res.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("dispatchos.auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Roles_are_enforced()
    {
        var viewer = await ApiClient.LoginAsync(factory, Users.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync<object>("/api/v1/orders")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync<object>("/api/v1/orders", Fleet.NewOrder())).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync<object>("/api/v1/simulations/start", new { scenario = "NormalOperations" })).Status);

        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        Assert.Equal(HttpStatusCode.Forbidden, (await dispatcher.PostAsync<object>("/api/v1/vehicles", new { registration = "X1", vehicleType = "Car" })).Status);
        Assert.Equal(HttpStatusCode.Created, (await dispatcher.PostAsync<object>("/api/v1/orders", Fleet.NewOrder())).Status);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync<object>("/api/v1/auth/me")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync<object>("/api/v1/auth/logout", null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync<object>("/api/v1/auth/me")).Status);
    }

    [Fact]
    public async Task Driver_users_can_only_progress_their_own_orders()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var email = $"driver-{Guid.NewGuid():N}@harbourcity.demo";
        var user = await admin.PostAsync<System.Text.Json.JsonElement>("/api/v1/auth/users",
            new { email, displayName = "Driver User", role = "Driver", password = DispatchApiFactory.Password });
        Assert.Equal(HttpStatusCode.Created, user.Status);
        var userId = user.Body.GetProperty("id").GetGuid();

        var vehicle = (await admin.PostAsync<Application.Features.Fleet.VehicleDto>("/api/v1/vehicles",
            new { registration = $"D{Guid.NewGuid():N}"[..8], vehicleType = "Car" })).Body!;
        var own = (await admin.PostAsync<DriverSummaryDto>("/api/v1/drivers",
            new { name = "Own Driver", callSign = $"OWN-{Guid.NewGuid():N}"[..10], maximumCapacity = 2, vehicleId = vehicle.Id, userId })).Body!;
        await admin.PostAsync<object>($"/api/v1/drivers/{own.Id}/duty-status", new { status = "OnDuty" });
        var other = await Fleet.OnDutyDriverAsync(admin);

        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var mine = await Fleet.OrderAsync(dispatcher);
        var theirs = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, mine, own);
        await Fleet.AssignAsync(dispatcher, theirs, other);

        var driver = await ApiClient.LoginAsync(factory, email);
        Assert.Equal(HttpStatusCode.OK, (await Fleet.TransitionAsync(driver, mine.Id, Application.Features.Dispatch.OrderAction.StartPickup)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Fleet.TransitionAsync(driver, theirs.Id, Application.Features.Dispatch.OrderAction.StartPickup)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Fleet.TransitionAsync(driver, mine.Id, Application.Features.Dispatch.OrderAction.Cancel, "no")).Status);
        // Drivers may report only their own location.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driver.PostAsync<object>("/api/v1/tracking/locations",
            new { locations = new[] { new { driverId = other.Id, latitude = -33.87, longitude = 151.2, timestamp = DateTimeOffset.UtcNow } } })).Status);
    }
}
