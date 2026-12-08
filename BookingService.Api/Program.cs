using System.Reflection;
using System.Text.Json.Serialization;
using BookingService.Api.Endpoints;
using BookingService.Api.Health;
using BookingService.Api.Middleware;
using BookingService.Api.Observability;
using BookingService.Api.RateLimiting;
using BookingService.Application;
using BookingService.Application.Purchases;
using BookingService.Infrastructure;
using BookingService.Infrastructure.Persistence;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "BookingService API (Sap-atitos)",
        Version = "v1",
        Description = "Backend API responsible for purchase sessions, seat holds, payment and ticket issuance."
    });

    var apiXml = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var apiXmlPath = Path.Combine(AppContext.BaseDirectory, apiXml);
    if (File.Exists(apiXmlPath))
    {
        options.IncludeXmlComments(apiXmlPath);
    }

    var appXml = "BookingService.Application.xml";
    var appXmlPath = Path.Combine(AppContext.BaseDirectory, appXml);
    if (File.Exists(appXmlPath))
    {
        options.IncludeXmlComments(appXmlPath);
    }

    options.SupportNonNullableReferenceTypes();
    options.NonNullableReferenceTypesAsRequired();
    options.UseAllOfToExtendReferenceSchemas();
});

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Swashbuckle builds schemas from the MVC JSON options, not the Minimal API ones above.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// By default a binding failure (malformed JSON, bad header) only throws in Development; elsewhere it answers
// an empty 400 before reaching GlobalExceptionMiddleware. Throwing always keeps the common error format.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

// The purchaseId cookie only crosses origins with credentials, which need explicit origins
// (Cors:AllowedOrigins). Without them, any origin may call the API but the cookie works only same-origin.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins).AllowCredentials();
        }
        else
        {
            policy.AllowAnyOrigin();
        }

        policy.AllowAnyHeader()
              .AllowAnyMethod();
    });
});

// Behind the gateway the client IP (the key of the purchase rate limit) comes from X-Forwarded-For, trusted only
// from loopback and ForwardedHeaders:KnownNetworks (the Traefik network, CIDR). With no forward limit the middleware
// walks back through trusted hops and stops at the first untrusted one, so a client cannot choose its own IP.
var knownNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    options.ForwardLimit = null;
    foreach (var network in knownNetworks)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

builder.Services.AddPurchaseRateLimit(builder.Configuration);

// Payment:CaptureTimeout and Payment:CaptureAttempts set both the payment margin of "Pagar" and the timeout
// of the Payment client, so they are bound once, here.
builder.Services
    .AddObservability(builder.Configuration)
    .AddApplication(
        builder.Configuration.GetSection("Purchase").Get<PurchaseSessionOptions>(),
        builder.Configuration.GetSection("Payment").Get<PaymentOptions>())
    .AddInfrastructure(builder.Configuration)
    .AddReadinessChecks(builder.Configuration);

var app = builder.Build();

// ponytail: warning, not a hard fail: `dotnet swagger tofile` boots this host without a connection string.
if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("DefaultConnection")))
{
    app.Logger.LogWarning("ConnectionStrings:DefaultConnection is not set; using the in-memory store. Sales will be lost on restart.");
}

if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Redis")))
{
    app.Logger.LogWarning("ConnectionStrings:Redis is not set; seat reservations are kept in memory and are not shared between instances.");
}

// First, so everything after it sees the client IP instead of the gateway's.
app.UseForwardedHeaders();

// Behind the gateway the service lives under a prefix that Traefik keeps (e.g. /booking). UsePathBase
// moves it from Path to PathBase, so routes match with or without it (internal domain, local runs).
var pathBase = app.Configuration["PathBase"];
if (!string.IsNullOrWhiteSpace(pathBase))
{
    app.UsePathBase(pathBase);
}

// Routing has to run after UsePathBase, or endpoints are matched against the prefixed path.
app.UseRouting();

app.UseGlobalExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Not only in Development: nothing else applies migrations to the deployed database, and the hosted services
// (outbox relay, events.lifecycle consumer) start after this and need the current schema. EF Core takes a
// database lock while migrating, so concurrent replicas wait instead of racing. An unreachable database stops
// the start, rather than serving on an old schema. Skipped in Testing, whose hosts fake an unreachable one.
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetService<BookingDbContext>()?.Database.Migrate();
}

app.UseCors();

// After routing, which picks the endpoint's policy, and after CORS, so preflights are not counted and a 429
// still carries the CORS headers the front end needs to read it.
app.UseRateLimiter();

app.MapGet("/", () => Results.Ok(new { status = "BookingService API Online", version = "0.0.1" }))
    .WithTags("System")
    .WithName("GetApiRoot")
    .WithSummary("Root API status")
    .WithDescription("Returns basic API identification and online status.")
    .Produces(StatusCodes.Status200OK);

app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithTags("System")
    .WithName("GetHealthStatus")
    .WithSummary("Health check probe")
    .WithDescription("Liveness probe: the process answers. Readiness, which checks PostgreSQL and Redis, is GET /health/ready.")
    .Produces(StatusCodes.Status200OK);

app.MapReadiness();

app.MapTicketEndpoints();
app.MapPurchaseEndpoints();

app.Run();
