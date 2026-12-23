using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Demo;
using Seatline.Api.Emails;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Data;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>Create one demo account per role (shown in the README so reviewers can try the app).</summary>
    public bool DemoUsers { get; init; }

    public string DemoPassword { get; init; } = string.Empty;

    /// <summary>Seed fictional demo movies and keep a rolling fortnight of screenings and seeded sales (see <see cref="DemoCatalogSeeder"/>).</summary>
    public bool DemoCatalog { get; init; }
}

/// <summary>
/// Applies pending EF Core migrations, keeps the public demo mark and seeds roles and demo data. Safe to run on every
/// start.
/// </summary>
public static partial class DatabaseInitializer
{
    public static readonly IReadOnlyList<(string Email, string DisplayName, string Role)> DemoAccounts =
    [
        ("customer@seatline.dev", "Lucía Ortega", Roles.Customer),
        ("admin@seatline.dev", "Daniel Ruiz", Roles.Admin),
        ("validator@seatline.dev", "Sara Núñez", Roles.Validator),
    ];

    /// <summary>Names the demo accounts had before they got people-like ones; only these are renamed.</summary>
    private static readonly Dictionary<string, string> LegacyDisplayNames = new(StringComparer.Ordinal)
    {
        ["customer@seatline.dev"] = "Demo Customer",
        ["admin@seatline.dev"] = "Demo Box Office",
        ["validator@seatline.dev"] = "Demo Door Staff",
    };

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var config = sp.GetRequiredService<IConfiguration>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer));
        // Read before anything else: it validates the demo settings, and ValidateOnStart only runs after this method.
        var demo = sp.GetRequiredService<IOptions<DemoOptions>>().Value;

        if (config.GetValue("Database:MigrateOnStartup", true))
        {
            var db = sp.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync(ct);
            LogMigrated(logger);
        }

        // Before anything writes: a database that may not be erased must be left as it was.
        await ApplyDemoMarkAsync(sp, demo, ct);

        // Orders paid before tickets and emails existed get theirs. Idempotent, so it runs on every start.
        var backfilled = await sp.GetRequiredService<TicketBackfill>().RunAsync(ct);
        if (backfilled.TicketedOrders > 0 || backfilled.Emails > 0)
        {
            LogBackfilled(logger, backfilled.TicketedOrders, backfilled.Emails);
        }

        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>(role));
            }
        }

        if (demo.Public)
        {
            await sp.GetRequiredService<DemoReset>().StartAsync(ct);
        }
        else
        {
            await SeedDemoAsync(sp, ct);
        }
    }

    /// <summary>
    /// Writes the public demo mark into an empty database, or removes it while the mode is off. Throws when the mode is
    /// on and the database holds data but no mark.
    /// </summary>
    private static async Task ApplyDemoMarkAsync(IServiceProvider sp, DemoOptions demo, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        if (!demo.Public)
        {
            await db.DemoStates.ExecuteDeleteAsync(ct);
            return;
        }

        if (await db.DemoStates.AnyAsync(ct))
        {
            return;
        }

        // Checked and marked under locks that stop writers, so nothing can be added between the two. The lock of the hall
        // changes goes first: one under way could hold one of these tables and wait for another.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), ct);
        await db.Database.ExecuteSqlRawAsync(
            """LOCK TABLE "AspNetUsers", "Movies", "Orders", "Auditoriums", "Seats" IN SHARE ROW EXCLUSIVE MODE""", ct);
        if (await db.DemoStates.AnyAsync(ct))
        {
            return; // another instance marked it while this one waited
        }

        if (await db.Users.AnyAsync(ct) || await db.Movies.AnyAsync(ct) || await db.Orders.AnyAsync(ct)
            || !await DemoHalls.IsOnlyUntouchedHallOneAsync(db, ct))
        {
            throw new InvalidOperationException(
                "Demo:Public is true, but this database holds users, films, orders or halls of its own and is not "
                + "marked as a demo, so the API will not start: a public demo erases its database. Set Demo:Public to "
                + "false, or point ConnectionStrings:Default at an empty database.");
        }

        db.DemoStates.Add(new DemoState
        {
            LastResetAt = sp.GetRequiredService<TimeProvider>().GetUtcNow(),
            SeedingPending = true,
            HistoryPending = true,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The demo accounts, the demo catalogue and its sales, each as far as the Seed settings ask for them. False when
    /// the catalogue or the sales failed and were skipped. <paramref name="restoreMissing"/> is for a public demo whose
    /// seeding is pending (see <see cref="DemoCatalogSeeder.SeedAsync"/>).
    /// </summary>
    public static async Task<bool> SeedDemoAsync(
        IServiceProvider sp, CancellationToken ct, bool restoreMissing = false)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer));
        var seed = config.GetSection(SeedOptions.SectionName).Get<SeedOptions>() ?? new SeedOptions();
        var clock = sp.GetRequiredService<TimeProvider>();
        if (seed.DemoUsers)
        {
            await SeedDemoUsersAsync(sp, logger, clock, seed, ct);
        }

        var complete = true;
        if (seed.DemoCatalog)
        {
            // Demo data must never block startup: a constraint violation here (e.g. another instance seeding
            // the same week at the same moment) is logged and the API starts anyway.
            var db = sp.GetRequiredService<AppDbContext>();
            try
            {
                var result = await DemoCatalogSeeder.SeedAsync(
                    db,
                    clock,
                    sp.GetRequiredService<IOptions<ScreeningOptions>>().Value,
                    ct,
                    restoreMissing);
                LogSeededCatalog(logger, result.MoviesCreated, result.ScreeningsCreated);
            }
            catch (DbUpdateException e)
            {
                db.ChangeTracker.Clear();
                LogDemoCatalogSkipped(logger, e);
                complete = false;
            }

            // Same rule for the seeded sales (each screening is its own transaction, so a failure keeps the others).
            try
            {
                var filled = await DemoSalesSeeder.SeedAsync(
                    db,
                    sp.GetRequiredService<UserManager<AppUser>>(),
                    sp.GetRequiredService<TicketDocuments>(),
                    sp.GetRequiredService<TicketEmailComposer>(),
                    clock,
                    sp.GetRequiredService<IOptions<ScreeningOptions>>().Value,
                    ct);
                LogSeededSales(logger, filled);
            }
            catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
            {
                db.ChangeTracker.Clear();
                LogDemoSalesSkipped(logger, e);
                complete = false;
            }
        }

        return complete;
    }

    private static async Task SeedDemoUsersAsync(
        IServiceProvider sp, ILogger logger, TimeProvider clock, SeedOptions seed, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(seed.DemoPassword))
        {
            throw new InvalidOperationException("Seed:DemoUsers is enabled but Seed:DemoPassword is empty.");
        }

        var userManager = sp.GetRequiredService<UserManager<AppUser>>();
        var db = sp.GetRequiredService<AppDbContext>();
        var publicDemo = sp.GetRequiredService<IOptions<DemoOptions>>().Value.Public;
        foreach (var (email, displayName, role) in DemoAccounts)
        {
            if (await userManager.FindByEmailAsync(email) is { } existing)
            {
                // Rename only while the account still carries its old placeholder name; a hand-edited name stays.
                if (LegacyDisplayNames.TryGetValue(email, out var legacy) && existing.DisplayName == legacy)
                {
                    existing.DisplayName = displayName;
                    await userManager.UpdateAsync(existing);
                }

                if (publicDemo && !await userManager.IsInRoleAsync(existing, role))
                {
                    Check(await userManager.AddToRoleAsync(existing, role), email);
                }

                continue;
            }

            var user = new AppUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName,
                CreatedAt = clock.GetUtcNow(),
            };

            // Both or neither: an account that already exists is not looked at again outside a public demo.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            Check(await userManager.CreateAsync(user, seed.DemoPassword), email);
            Check(await userManager.AddToRoleAsync(user, role), email);
            await transaction.CommitAsync(ct);
            LogSeededUser(logger, email, role);
        }

        static void Check(IdentityResult result, string email)
        {
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not seed {email}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database migrations applied")]
    private static partial void LogMigrated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Backfill: issued tickets for {Orders} paid orders and stored {Emails} unsent confirmation emails")]
    private static partial void LogBackfilled(ILogger logger, int orders, int emails);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Seeded demo catalog: {Movies} movies and {Screenings} screenings created")]
    private static partial void LogSeededCatalog(ILogger logger, int movies, int screenings);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Demo catalog seeding failed and was skipped; the API runs without the new demo screenings")]
    private static partial void LogDemoCatalogSkipped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded demo sales into {Screenings} screenings")]
    private static partial void LogSeededSales(ILogger logger, int screenings);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Demo sales seeding failed and was skipped; the API runs without the remaining demo sales")]
    private static partial void LogDemoSalesSkipped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded demo user {Email} with role {Role}")]
    private static partial void LogSeededUser(ILogger logger, string email, string role);
}
