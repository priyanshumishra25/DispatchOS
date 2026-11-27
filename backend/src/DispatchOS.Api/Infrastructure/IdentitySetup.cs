using System.Security.Claims;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DispatchOS.Api.Infrastructure;

/// <summary>Adds organisation and display-name claims to the authentication cookie principal.</summary>
public sealed class DispatchClaimsFactory(UserManager<AppUser> users, RoleManager<AppRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(DispatchClaims.OrganisationId, user.OrganisationId.ToString()));
        identity.AddClaim(new Claim(DispatchClaims.DisplayName, user.DisplayName));
        return identity;
    }
}

public static class IdentitySetup
{
    public const string CookieName = "dispatchos.auth";

    public static IServiceCollection AddDispatchIdentity(this IServiceCollection services, IHostEnvironment env)
    {
        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 12;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireDigit = true;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<DispatchDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<DispatchClaimsFactory>()
            .AddDefaultTokenProviders();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = CookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = env.IsProduction() ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
            // An API never redirects to a login page.
            o.Events = new CookieAuthenticationEvents
            {
                OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; },
                OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; },
            };
        });
        // Deactivated users and changed passwords take effect within a minute.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireClaim(DispatchClaims.OrganisationId).Build())
            .AddPolicy(Policies.CanView, p => p.RequireAuthenticatedUser().RequireClaim(DispatchClaims.OrganisationId)
                .RequireRole(Roles.All.ToArray()))
            .AddPolicy(Policies.CanDispatch, p => p.RequireRole(Roles.Administrator, Roles.Dispatcher))
            .AddPolicy(Policies.CanOperate, p => p.RequireRole(Roles.Administrator, Roles.Dispatcher, Roles.Driver))
            .AddPolicy(Policies.CanAdminister, p => p.RequireRole(Roles.Administrator));

        services.AddAntiforgery(o =>
        {
            o.HeaderName = CsrfMiddleware.HeaderName;
            o.Cookie.Name = "dispatchos.af";
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = env.IsProduction() ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        });
        return services;
    }
}
