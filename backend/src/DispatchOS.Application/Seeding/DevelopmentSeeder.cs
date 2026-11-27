using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Simulation;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Organisations;
using DispatchOS.Domain.Simulation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchOS.Application.Seeding;

public sealed class SeedOptions
{
    public const string Section = "Seed";

    /// <summary>Must be explicitly enabled; never enabled in production configuration.</summary>
    public bool Enabled { get; set; }

    /// <summary>Password for demo accounts. Supplied via environment (Seed__DemoPassword); never committed.</summary>
    public string? DemoPassword { get; set; }

    /// <summary>Create the simulated Sydney fleet (stopped run) so the dashboard has data on first launch.</summary>
    public bool SimulatedFleet { get; set; } = true;
}

public static class DemoAccounts
{
    public const string PrimaryOrganisation = "Harbour City Logistics (Demo)";
    public const string SecondaryOrganisation = "Western Freight Co (Demo)";

    public static readonly (string Email, string Name, string Role, string Org)[] Users =
    [
        ("admin@harbourcity.demo", "Alex Admin", Roles.Administrator, PrimaryOrganisation),
        ("dispatcher@harbourcity.demo", "Dana Dispatcher", Roles.Dispatcher, PrimaryOrganisation),
        ("dispatcher2@harbourcity.demo", "Sam Second-Dispatcher", Roles.Dispatcher, PrimaryOrganisation),
        ("viewer@harbourcity.demo", "Vic Viewer", Roles.Viewer, PrimaryOrganisation),
        ("dispatcher@westernfreight.demo", "Wes Western", Roles.Dispatcher, SecondaryOrganisation),
    ];
}

/// <summary>Idempotent development seed: organisations, roles, demo users and a simulated fleet.</summary>
public sealed class DevelopmentSeeder(
    DispatchDbContext db,
    UserManager<AppUser> users,
    RoleManager<AppRole> roles,
    IServiceScopeFactory scopes,
    IOptions<SeedOptions> options,
    IHostEnvironment environment,
    TimeProvider clock,
    ILogger<DevelopmentSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Enabled) return;
        if (environment.IsProduction())
        {
            logger.LogError("Seed:Enabled is set in Production; refusing to create demo accounts.");
            return;
        }

        foreach (var role in Roles.All)
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new AppRole(role));

        var orgs = new Dictionary<string, Organisation>();
        foreach (var name in new[] { DemoAccounts.PrimaryOrganisation, DemoAccounts.SecondaryOrganisation })
        {
            var org = await db.Organisations.SingleOrDefaultAsync(x => x.Name == name, ct);
            if (org is null)
            {
                org = Organisation.Create(name, clock.GetUtcNow());
                db.Organisations.Add(org);
                await db.SaveChangesAsync(ct);
            }
            orgs[name] = org;
        }

        if (string.IsNullOrWhiteSpace(o.DemoPassword))
        {
            logger.LogWarning("Seed:DemoPassword is not set; demo users were not created. Set it via environment variable Seed__DemoPassword.");
        }
        else if (await ValidatePasswordAsync(o.DemoPassword) is { } problems)
        {
            // Do not crash the API over a demo password; explain exactly what to change.
            logger.LogError("Seed:DemoPassword (DEMO_PASSWORD) does not meet the password policy: {Problems}. Demo accounts were not created or updated.", problems);
        }
        else
        {
            foreach (var (email, name, role, orgName) in DemoAccounts.Users)
            {
                var existing = await users.FindByEmailAsync(email);
                if (existing is not null)
                {
                    await SyncDemoPasswordAsync(existing, o.DemoPassword);
                    continue;
                }
                var user = new AppUser
                {
                    Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, DisplayName = name,
                    OrganisationId = orgs[orgName].Id, CreatedAt = clock.GetUtcNow(), IsActive = true,
                };
                var result = await users.CreateAsync(user, o.DemoPassword);
                if (!result.Succeeded)
                    throw new InvalidOperationException($"Seeding {email} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
                await users.AddToRoleAsync(user, role);
                logger.LogInformation("Seeded demo user {Email} ({Role})", email, role);
            }
        }

        if (o.SimulatedFleet)
        {
            var primary = orgs[DemoAccounts.PrimaryOrganisation];
            await using var scope = scopes.CreateAsyncScope();
            var ctx = scope.ServiceProvider.GetRequiredService<RequestContext>();
            ctx.SetSystem(primary.Id, "system:seed");
            var sdb = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            if (!await sdb.SimulationRuns.AnyAsync(ct))
            {
                var sim = scope.ServiceProvider.GetRequiredService<SimulationService>();
                // Creates the simulated fleet, then pauses it so the operator chooses when it starts.
                await sim.StartAsync(new StartSimulationRequest(ScenarioKind.NormalOperations, 42, 1), ct);
                await sim.PauseAsync(ct);
                logger.LogInformation("Seeded simulated Sydney fleet (paused Normal Operations run, seed 42)");
            }
        }
    }

    /// <summary>Development convenience: DEMO_PASSWORD is the source of truth for demo accounts.</summary>
    private async Task SyncDemoPasswordAsync(AppUser user, string password)
    {
        if (await users.CheckPasswordAsync(user, password)) return;
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var reset = await users.ResetPasswordAsync(user, token, password);
        if (!reset.Succeeded)
        {
            logger.LogError("Could not update demo password for {Email}: {Errors}", user.Email, string.Join("; ", reset.Errors.Select(e => e.Description)));
            return;
        }
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        logger.LogInformation("Demo password for {Email} updated from configuration", user.Email);
    }

    private async Task<string?> ValidatePasswordAsync(string password)
    {
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var r = await validator.ValidateAsync(users, null!, password);
            if (!r.Succeeded) errors.AddRange(r.Errors.Select(e => e.Description));
        }
        return errors.Count == 0 ? null : string.Join(" ", errors);
    }
}
