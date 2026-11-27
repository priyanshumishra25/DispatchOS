using System.Security.Claims;
using DispatchOS.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using DispatchOS.Application.Common;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using FluentValidation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Api.Endpoints;

public sealed record LoginRequest(string Email, string Password);
public sealed record CsrfTokenDto(string Token, string HeaderName);
public sealed record OrganisationDto(Guid Id, string Name);
public sealed record MeDto(Guid UserId, string Email, string DisplayName, IReadOnlyList<string> Roles, OrganisationDto Organisation, Guid? DriverId);
public sealed record CreateUserRequest(string Email, string DisplayName, string Role, string Password);
public sealed record UserDto(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles, bool IsActive, DateTimeOffset CreatedAt);

internal sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(256);
    }
}

internal sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Role).Must(r => Roles.All.Contains(r)).WithMessage($"Role must be one of: {string.Join(", ", Roles.All)}.");
        RuleFor(x => x.Password).NotEmpty().MinimumLength(12).MaximumLength(256);
    }
}

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/auth").WithTags("Auth");

        g.MapGet("/csrf", (HttpContext http, IAntiforgery af, IHostEnvironment env) =>
                TypedResults.Ok(new CsrfTokenDto(CsrfMiddleware.Issue(http, af, env.IsProduction()), CsrfMiddleware.HeaderName)))
            .AllowAnonymous()
            .WithSummary("Issue a CSRF token (also set as the XSRF-TOKEN cookie). Required for all unsafe API requests.");

        g.MapPost("/login", async Task<IResult> (LoginRequest r, HttpContext http, SignInManager<AppUser> signIn,
                UserManager<AppUser> users, IAntiforgery af, IHostEnvironment env, DispatchDbContext db, ILogger<LoginRequest> log) =>
            {
                var user = await users.FindByEmailAsync(r.Email.Trim());
                // Identical response for unknown user, wrong password and inactive account (no account enumeration).
                if (user is null || !user.IsActive)
                {
                    log.LogWarning("Failed login for {EmailHash}: unknown or inactive account", Hash(r.Email));
                    return InvalidCredentials();
                }
                var result = await signIn.CheckPasswordSignInAsync(user, r.Password, lockoutOnFailure: true);
                if (result.IsLockedOut)
                {
                    log.LogWarning("Locked-out login attempt for user {UserId}", user.Id);
                    return Results.Problem(title: "Account temporarily locked", detail: "Too many failed attempts. Try again later.",
                        statusCode: 423, extensions: new Dictionary<string, object?> { ["code"] = "auth.locked_out" });
                }
                if (!result.Succeeded)
                {
                    log.LogWarning("Failed login for user {UserId}", user.Id);
                    return InvalidCredentials();
                }

                var principal = await signIn.CreateUserPrincipalAsync(user);
                await http.SignInAsync(IdentityConstants.ApplicationScheme, principal,
                    new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IsPersistent = false });
                http.User = principal; // so the new CSRF token is bound to the signed-in identity
                CsrfMiddleware.Issue(http, af, env.IsProduction());
                log.LogInformation("User {UserId} signed in", user.Id);
                return TypedResults.Ok(await BuildMeAsync(user, principal, db));
            })
            .AllowAnonymous()
            .RequireRateLimiting("auth")
            .Validate<LoginRequest>()
            .Produces<MeDto>()
            .ProducesProblem(401).ProducesProblem(423).ProducesProblem(429);

        g.MapPost("/logout", async (HttpContext http, IAntiforgery af, IHostEnvironment env) =>
            {
                await http.SignOutAsync(IdentityConstants.ApplicationScheme);
                http.User = new ClaimsPrincipal(new ClaimsIdentity());
                CsrfMiddleware.Issue(http, af, env.IsProduction());
                return TypedResults.NoContent();
            })
            .AllowAnonymous();

        g.MapGet("/me", async Task<IResult> (ClaimsPrincipal principal, UserManager<AppUser> users, DispatchDbContext db) =>
            {
                var user = await users.GetUserAsync(principal);
                return user is null ? Results.Unauthorized() : TypedResults.Ok(await BuildMeAsync(user, principal, db));
            })
            .RequireAuthorization(Policies.CanView)
            .Produces<MeDto>();

        g.MapGet("/users", async (DispatchDbContext db, RequestContext ctx, UserManager<AppUser> users, CancellationToken ct) =>
            {
                var org = ctx.RequiredOrganisationId;
                var list = await db.Users.AsNoTracking().Where(u => u.OrganisationId == org).OrderBy(u => u.Email).ToListAsync(ct);
                var result = new List<UserDto>();
                foreach (var u in list)
                    result.Add(new UserDto(u.Id, u.Email!, u.DisplayName, (await users.GetRolesAsync(u)).ToList(), u.IsActive, u.CreatedAt));
                return TypedResults.Ok(result);
            })
            .RequireAuthorization(Policies.CanAdminister);

        g.MapPost("/users", async Task<IResult> (CreateUserRequest r, RequestContext ctx, UserManager<AppUser> users, TimeProvider clock) =>
            {
                var user = new AppUser
                {
                    Id = Guid.CreateVersion7(), UserName = r.Email.Trim(), Email = r.Email.Trim(), EmailConfirmed = true,
                    DisplayName = r.DisplayName.Trim(), OrganisationId = ctx.RequiredOrganisationId, IsActive = true, CreatedAt = clock.GetUtcNow(),
                };
                var created = await users.CreateAsync(user, r.Password);
                if (!created.Succeeded)
                {
                    if (created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
                        throw DomainException.Conflict("user.duplicate_email", "A user with this email already exists.");
                    return Results.ValidationProblem(created.Errors.GroupBy(e => e.Code).ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()),
                        extensions: new Dictionary<string, object?> { ["code"] = "user.invalid" });
                }
                await users.AddToRoleAsync(user, r.Role);
                return TypedResults.Created($"/api/v1/auth/users/{user.Id}",
                    new UserDto(user.Id, user.Email, user.DisplayName, [r.Role], true, user.CreatedAt));
            })
            .RequireAuthorization(Policies.CanAdminister)
            .RequireRateLimiting("auth")
            .Validate<CreateUserRequest>()
            .Produces<UserDto>(201);
    }

    private static async Task<MeDto> BuildMeAsync(AppUser user, ClaimsPrincipal principal, DispatchDbContext db)
    {
        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == user.OrganisationId);
        var driverId = await db.Drivers.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.UserId == user.Id && d.OrganisationId == user.OrganisationId).Select(d => (Guid?)d.Id).SingleOrDefaultAsync();
        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        return new MeDto(user.Id, user.Email!, user.DisplayName, roles, new OrganisationDto(org.Id, org.Name), driverId);
    }

    private static IResult InvalidCredentials() =>
        Results.Problem(title: "Invalid email or password", statusCode: 401,
            extensions: new Dictionary<string, object?> { ["code"] = "auth.invalid_credentials" });

    /// <summary>Logs a non-reversible fingerprint instead of the submitted email (avoids logging PII).</summary>
    private static string Hash(string email) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..12];
}
