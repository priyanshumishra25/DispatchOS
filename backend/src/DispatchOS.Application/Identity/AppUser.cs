using Microsoft.AspNetCore.Identity;

namespace DispatchOS.Application.Identity;

public sealed class AppUser : IdentityUser<Guid>
{
    public Guid OrganisationId { get; set; }
    public string DisplayName { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AppRole : IdentityRole<Guid>
{
    public AppRole() { }
    public AppRole(string name) : base(name) => Id = Guid.CreateVersion7();
}

public static class Roles
{
    public const string Administrator = nameof(Administrator);
    public const string Dispatcher = nameof(Dispatcher);
    public const string Driver = nameof(Driver);
    public const string Viewer = nameof(Viewer);

    public static readonly IReadOnlyList<string> All = [Administrator, Dispatcher, Driver, Viewer];
}

public static class Policies
{
    /// <summary>Any authenticated, active member of an organisation.</summary>
    public const string CanView = nameof(CanView);
    /// <summary>Create orders, assign drivers, change statuses.</summary>
    public const string CanDispatch = nameof(CanDispatch);
    /// <summary>Manage fleet, users and simulations.</summary>
    public const string CanAdminister = nameof(CanAdminister);
    /// <summary>Report progress on orders assigned to the caller (drivers) or any order (dispatchers).</summary>
    public const string CanOperate = nameof(CanOperate);
}

public static class DispatchClaims
{
    public const string OrganisationId = "dispatchos:org";
    public const string DisplayName = "dispatchos:name";
}
