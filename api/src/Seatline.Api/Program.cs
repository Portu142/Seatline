using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.OpenApi;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Sales;
using Seatline.Api.Tickets;
using Seatline.Api.Users;

// QuestPDF draws the ticket PDFs; the Community licence covers this portfolio project.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

// Configuration is read lazily (through IConfiguration/IOptions at resolve time) so that
// integration tests can override it with WebApplicationFactory.
services.AddSingleton(TimeProvider.System);
services.AddProblemDetails();
services.AddControllers();
services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

// --- Database -------------------------------------------------------------------------------
// A taken seat is detected by the unique index, so a failed command is an expected outcome there (the service
// maps it to 409). EF would log it as an error twice: "Failed executing DbCommand" (downgraded to Debug here) and
// "An exception occurred while saving changes" (category Microsoft.EntityFrameworkCore.Update, off in
// appsettings.json). Unexpected failures still surface: the exception handler logs every unhandled exception.
services.AddDbContext<AppDbContext>((sp, options) =>
    options
        .UseNpgsql(ConnectionStrings.Normalize(
            sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")))
        .ConfigureWarnings(warnings => warnings.Log((RelationalEventId.CommandError, LogLevel.Debug))));

// --- Identity ---------------------------------------------------------------------------------
services
    .AddIdentityCore<AppUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager();

// --- JWT authentication -----------------------------------------------------------------------
services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
    {
        bearer.MapInboundClaims = false;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Value.Issuer,
            ValidAudience = jwt.Value.Audience,
            IssuerSigningKey = TokenService.SigningKey(jwt.Value),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = JwtRegisteredClaimNames.Name,
            RoleClaimType = AuthConstants.RoleClaim,
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        // Browsers cannot set headers on a WebSocket, so the hub client sends the token as ?access_token=.
        // Accepted for the hub only: anywhere else a token in a URL would end up in logs and history.
        bearer.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.Request.Path.StartsWithSegments(SeatsHub.Route)
                    && context.Request.Query["access_token"] is { Count: > 0 } token)
                {
                    context.Token = token.ToString();
                }

                return Task.CompletedTask;
            },
            // A valid signature is not enough: the session may have been closed since the token was issued.
            OnTokenValidated = async context =>
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                if (!await SessionValidator.IsCurrentAsync(db, context.Principal!, context.HttpContext.RequestAborted))
                {
                    context.Fail("The session is no longer valid.");
                }
            },
        };
    });

services.AddAuthorizationBuilder()
    .AddPolicy(AuthPolicies.Admin, policy => policy.RequireRole(Roles.Admin))
    .AddPolicy(AuthPolicies.Door, policy => policy.RequireRole(Roles.Validator, Roles.Admin));

services.AddScoped<TokenService>();
services.AddScoped<StaffAccounts>();
services.AddScoped<UserQueries>();
services.AddScoped<SeatReservationService>();
services.AddSignalR();
services.AddSingleton<ISeatChangeNotifier, SignalRSeatChangeNotifier>();
services.AddHostedService<ExpiredHoldsSweeper>();
services.AddHostedService<DemoHistoryService>();

// --- Cinema options ---------------------------------------------------------------------------
services.AddOptions<HoldOptions>()
    .BindConfiguration(HoldOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
services.AddSingleton<IValidateOptions<ScreeningOptions>, ScreeningOptionsValidator>();
services.AddOptions<ScreeningOptions>()
    .BindConfiguration(ScreeningOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

services.AddOptions<PricingOptions>()
    .BindConfiguration(PricingOptions.SectionName)
    .ValidateOnStart();

services.AddOptions<CancellationOptions>()
    .BindConfiguration(CancellationOptions.SectionName)
    .Validate(o => o.Window >= TimeSpan.Zero, "Cancellations:Window must not be negative.")
    .ValidateOnStart();

// --- Public demo ------------------------------------------------------------------------------
services.AddSingleton<IValidateOptions<DemoOptions>, DemoOptionsValidator>();
services.AddOptions<DemoOptions>()
    .BindConfiguration(DemoOptions.SectionName)
    .ValidateOnStart();
services.AddSingleton<DemoPrivacy>();
services.AddSingleton<DemoPause>();
services.AddSingleton<DemoReset>();
services.AddHostedService<DemoResetService>();

// --- Payments ---------------------------------------------------------------------------------
services.AddPayments();
services.AddScoped<CheckoutService>();
services.AddScoped<CounterSaleService>();
services.AddScoped<PaymentEventHandler>();
services.AddScoped<OrderLifecycle>();
services.AddScoped<CouponRules>();

// --- Tickets ----------------------------------------------------------------------------------
services.AddOptions<TicketOptions>()
    .BindConfiguration(TicketOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
services.AddSingleton<TicketCodes>();
services.AddSingleton<QrImages>();
services.AddScoped<TicketDocuments>();
services.AddScoped<ScreeningReschedule>();
services.AddScoped<HallChanges>();
services.AddScoped<TicketBackfill>();

// --- Door ------------------------------------------------------------------------------------
services.AddHttpContextAccessor();
services.AddScoped<RequestLanguage>();
services.AddScoped<DoorValidation>();
services.AddScoped<OccupancyQueries>();
services.AddScoped<DoorTickets>();
services.AddScoped<OfflineScans>();
// Also over https: the list repeats nothing of the request that could be used to guess a secret in it.
services.AddResponseCompression(options => options.EnableForHttps = true);
services.AddScoped<SalesQueries>();
services.AddScoped<OverviewQueries>();
services.AddScoped<SeatSalesQueries>();
services.AddScoped<ActivityQueries>();
services.AddScoped<AdminEmailQueries>();
services.AddSingleton<IOccupancyNotifier, SignalROccupancyNotifier>();

// --- Confirmation emails (transactional outbox) ------------------------------------------------
services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
services.AddOptions<EmailOptions>()
    .BindConfiguration(EmailOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
services.AddSingleton<ITicketEmailRenderer, TicketEmailRenderer>();
services.AddSingleton<ICancellationEmailRenderer, CancellationEmailRenderer>();
services.AddSingleton<IRescheduleEmailRenderer, RescheduleEmailRenderer>();
services.AddSingleton<TicketEmailComposer>();
services.AddSingleton<IValidateOptions<SmtpOptions>, SmtpOptionsValidator>();
services.AddOptions<SmtpOptions>()
    .BindConfiguration(SmtpOptions.SectionName)
    .ValidateOnStart();
services.AddSingleton<ISmtpSender, MailKitSmtpSender>();
services.AddSingleton<TicketEmailMessageBuilder>();
services.AddScoped<IEmailUndeliverableHandler>(sp => sp.GetRequiredService<PaymentEventHandler>());

// The outbox sender runs only while sending is switched on. Decided when the hosted services are resolved (after
// Build), from the final configuration, so test overrides of Email:Enabled are honoured.
services.AddSingleton<EmailOutboxSender>();
services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<IOptions<EmailOptions>>().Value.Enabled
    ? sp.GetRequiredService<EmailOutboxSender>()
    : new EmailSendingDisabled());

// The simulated payment endpoints exist only while the simulated gateway is active, the Stripe webhook only while
// Stripe is. Decided from the built configuration (MVC options are resolved after Build), so test overrides of
// Stripe:SecretKey are honoured.
services.AddOptions<Microsoft.AspNetCore.Mvc.MvcOptions>().Configure<IConfiguration>((mvc, config) =>
    mvc.Conventions.Add(PaymentServiceCollectionExtensions.IsSimulated(config)
        ? (Microsoft.AspNetCore.Mvc.ApplicationModels.IApplicationModelConvention)
            new RemoveControllerConvention<StripeWebhookController>()
        : new RemoveControllerConvention<SimulatedPaymentsController>()));

// --- Rate limiting (login / register / refresh per IP; holds and door scans per user, see RateLimitPartitions) ---
services.AddRateLimiter(options => options.RejectionStatusCode = StatusCodes.Status429TooManyRequests);
services.AddOptions<RateLimiterOptions>().Configure<IConfiguration, DemoPrivacy>((options, config, privacy) =>
{
    var permitsPerMinute = config.GetValue("RateLimiting:AuthRequestsPerMinute", 20);
    options.AddPolicy(AuthConstants.AuthRateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
            }));

    var holdsPerMinute = config.GetValue("RateLimiting:HoldRequestsPerMinute", 30);
    options.AddPolicy(HoldOptions.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            RateLimitPartitions.ForUser(context, privacy),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = holdsPerMinute,
                Window = TimeSpan.FromMinutes(1),
            }));

    var doorScansPerMinute = config.GetValue("RateLimiting:DoorRequestsPerMinute", 120);
    options.AddPolicy(DoorValidation.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            RateLimitPartitions.ForUser(context, privacy),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = doorScansPerMinute,
                Window = TimeSpan.FromMinutes(1),
            }));

    var offlineScansPerMinute = config.GetValue("RateLimiting:OfflineScanRequestsPerMinute", 30);
    options.AddPolicy(OfflineScans.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            RateLimitPartitions.ForUser(context, privacy),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = offlineScansPerMinute,
                Window = TimeSpan.FromMinutes(1),
            }));
});

// --- CORS for the React app -------------------------------------------------------------------
services.AddCors();
services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>().Configure<IConfiguration>((options, config) =>
{
    var origins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    options.AddDefaultPolicy(policy => policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
});

// --- Health -----------------------------------------------------------------------------------
services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

// Behind Render/Fly/Railway the TLS terminates at the proxy.
services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
// No answer of the API is a page to be framed, nor of another type than the one it says.
app.Use((context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.XFrameOptions = "DENY";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Task.CompletedTask;
    });
    return next(context);
});
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Seatline API v1");
        options.RoutePrefix = "swagger";
        options.DocumentTitle = "Seatline API";
    });
}

// Only the door's list, which every phone downloads each minute: some 210 KB, under 40 compressed.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api/door/tickets"),
    list => list.UseResponseCompression());
app.UseCors();
app.UseMiddleware<DemoPauseMiddleware>();
app.UseAuthentication();
app.UseRateLimiter(); // after authentication so the "holds" and door policies know the user
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(context.Response.Body, new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => e.Value.Status.ToString()),
        });
    },
});
app.MapControllers();
app.MapHub<SeatsHub>(SeatsHub.Route);

app.Logger.LogInformation(
    PaymentServiceCollectionExtensions.IsSimulated(app.Configuration)
        ? "Payments: simulated gateway"
        : "Payments: Stripe (test mode)");

await DatabaseInitializer.InitializeAsync(app.Services);

await app.RunAsync();

/// <summary>Entry point; partial so integration tests can reference it via WebApplicationFactory.</summary>
public partial class Program;
