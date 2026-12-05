using System.Reflection;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using Serilog;
using WhatsAppGateway.Api.Authentication;
using WhatsAppGateway.Api.HealthChecks;
using WhatsAppGateway.Api.Middleware;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Application.Validators;
using WhatsAppGateway.Infrastructure.BackgroundServices;
using WhatsAppGateway.Infrastructure.Configuration;
using WhatsAppGateway.Infrastructure.Engine;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using WhatsAppGateway.Infrastructure.Security;
using WhatsAppGateway.Infrastructure.Webhooks;

var builder = WebApplication.CreateBuilder(args);

// ---------- Serilog ----------
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithMachineName()
    .WriteTo.Console(
        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}"));

// ---------- MVC / Controllers ----------
builder.Services.AddControllers();

// ---------- Validation ----------
// AddFluentValidationAutoValidation() (registered in Phase 1, before any
// controller existed) would intercept invalid [FromBody] models before a
// controller action ever runs, returning ASP.NET's default
// ValidationProblemDetails shape — a second, competing error format
// alongside Result<T>/AppError's {success:false,error:{code,message}},
// even though the status code happens to match. Removed for that reason:
// every Phase 4 service already injects IValidator<T> and calls it itself,
// producing a proper AppError.BadRequest(ErrorCodes.ValidationFailed, ...)
// through the one existing system. AddValidatorsFromAssembly stays — it's
// what registers IValidator<T> in DI for those services to consume.
builder.Services.AddValidatorsFromAssembly(typeof(CreateInstanceRequestValidator).Assembly);

// ---------- Options ----------
builder.Services.Configure<WhatsAppEngineOptions>(
    builder.Configuration.GetSection(WhatsAppEngineOptions.SectionName));

// Phase 7 options. WebhookSecurityOptions' key is deliberately not given a
// fallback default here — a missing/blank key must fail fast (via
// AesGcmWebhookSecretProtector's constructor) rather than silently run
// unencrypted or with a guessable key. Same dual-source pattern as the
// database connection string above: WebhookSecurity:EncryptionKeyBase64
// (or its WebhookSecurity__EncryptionKeyBase64 env-var form) first,
// falling back to the plain WEBHOOK_SECRET_ENCRYPTION_KEY env var some
// deployments may prefer (matching the existing
// API_KEY_HASH_SECRET/JWT_SECRET convention in docker-compose.yml).
var webhookEncryptionKey = builder.Configuration["WebhookSecurity:EncryptionKeyBase64"];
if (string.IsNullOrWhiteSpace(webhookEncryptionKey))
{
    webhookEncryptionKey = Environment.GetEnvironmentVariable("WEBHOOK_SECRET_ENCRYPTION_KEY");
}
builder.Services.Configure<WebhookSecurityOptions>(o => o.EncryptionKeyBase64 = webhookEncryptionKey);
builder.Services.Configure<WebhookWorkerOptions>(
    builder.Configuration.GetSection(WebhookWorkerOptions.SectionName));
builder.Services.Configure<EngineEventWorkerOptions>(
    builder.Configuration.GetSection(EngineEventWorkerOptions.SectionName));
// Phase 8.
builder.Services.Configure<MessageWorkerOptions>(
    builder.Configuration.GetSection(MessageWorkerOptions.SectionName));

// ---------- WhatsApp engine ----------
// Typed HttpClient (never `new HttpClient()` in business logic) — BaseUrl
// and Timeout come from WhatsAppEngineOptions above, which itself reads
// from ConnectionStrings-style configuration (WhatsAppEngine:BaseUrl /
// WhatsAppEngine__BaseUrl env var), never hard-coded. IWhatsAppEngine is
// what Application services actually depend on; IWhatsAppProvider is
// registered alongside it as the swap point for a future second engine
// (e.g. a Cloud API provider) — see WhatsMeowProvider's own comment.
builder.Services.AddHttpClient<WhatsMeowEngineClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<WhatsAppEngineOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
});
builder.Services.AddScoped<IWhatsAppEngine>(sp => sp.GetRequiredService<WhatsMeowEngineClient>());
builder.Services.AddScoped<IWhatsAppProvider, WhatsMeowProvider>();
builder.Services.AddHttpClient("engine-health", (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<WhatsAppEngineOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
});

// ---------- Database ----------
// GetConnectionString("Default") returns "" (not null) when the key exists
// but is blank, as it does in appsettings.json's placeholder — so a plain
// `??` chain would let an empty string slip through both checks below and
// fail later with an opaque ArgumentNullException from a third-party health
// check package instead of this clear message. IsNullOrWhiteSpace closes
// that gap for both the appsettings placeholder and the env var.
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
{
    connectionString = Environment.GetEnvironmentVariable("DATABASE_CONNECTION_STRING");
}
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "No database connection string configured. Set ConnectionStrings:Default or DATABASE_CONNECTION_STRING.");
}

builder.Services.AddDbContext<GatewayDbContext>(options =>
    options.UseNpgsql(connectionString));

// ---------- Repositories ----------
// Application depends only on the interfaces (WhatsAppGateway.Application.Repositories);
// these EF Core implementations are the only place that touches GatewayDbContext directly.
builder.Services.AddScoped<IInstanceRepository, InstanceRepository>();
builder.Services.AddScoped<IMessageRepository, MessageRepository>();
builder.Services.AddScoped<IWebhookRepository, WebhookRepository>();
builder.Services.AddScoped<IWebhookDeliveryRepository, WebhookDeliveryRepository>();
builder.Services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();

// ---------- Application services ----------
// Depend only on repository interfaces (and FluentValidation's IValidator<T>,
// auto-registered above) — no EF Core/DbContext reaches this layer.
builder.Services.AddScoped<IInstanceService, InstanceService>();
// Factory registration (same reason as IWebhookDeliveryService below) so
// MessageService's maxAttempts comes from MessageWorkerOptions:MaxAttempts —
// the same value MessageProcessingWorker uses to size its retry schedule.
builder.Services.AddScoped<IMessageService>(sp =>
{
    var maxAttempts = sp.GetRequiredService<IOptions<MessageWorkerOptions>>().Value.MaxAttempts;
    return new MessageService(
        sp.GetRequiredService<IMessageRepository>(),
        sp.GetRequiredService<IInstanceRepository>(),
        sp.GetRequiredService<IWhatsAppEngine>(),
        sp.GetRequiredService<IValidator<SendTextRequest>>(),
        sp.GetRequiredService<IValidator<SendMediaRequest>>(),
        sp.GetRequiredService<IWebhookService>(),
        maxAttempts);
});
builder.Services.AddScoped<IWebhookService, WebhookService>();
// Factory registration (rather than plain AddScoped<IWebhookDeliveryService,
// WebhookDeliveryService>()) so the constructor's maxAttempts parameter
// comes from WebhookWorkerOptions:MaxAttempts instead of silently falling
// back to the constructor's own default — the same value the worker uses
// to size its retry schedule should be the same value the service uses to
// decide when a delivery goes terminal.
builder.Services.AddScoped<IWebhookDeliveryService>(sp =>
{
    var maxAttempts = sp.GetRequiredService<IOptions<WebhookWorkerOptions>>().Value.MaxAttempts;
    return new WebhookDeliveryService(sp.GetRequiredService<IWebhookDeliveryRepository>(), maxAttempts);
});
builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<IEngineEventProcessor, EngineEventProcessor>();

// ---------- Webhook security & delivery (Phase 7) ----------
builder.Services.AddSingleton<IWebhookSecretProtector, AesGcmWebhookSecretProtector>();
// Own typed HttpClient, deliberately separate from WhatsMeowEngineClient's —
// these calls go to arbitrary third-party subscriber URLs, not the trusted
// internal engine. No BaseAddress (target URL varies per webhook); a fixed
// timeout independent of WhatsAppEngineOptions so a slow/hanging subscriber
// can never be tuned by (or confused with) engine configuration.
builder.Services.AddHttpClient<IWebhookDeliverySender, HttpWebhookDeliverySender>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});

// ---------- Background workers (Phase 7) ----------
// An explicit off switch (default on) rather than only relying on removing
// the AddHostedService calls, so an operator — or an integration test
// factory that wants a hermetic run — can disable them without a code
// change. See ApiTestFactory/GatewayApiFactory for the test-side use.
var backgroundWorkersEnabled = builder.Configuration.GetValue("BackgroundWorkers:Enabled", true);
builder.Services.AddSingleton<WorkerHeartbeat>();
if (backgroundWorkersEnabled)
{
    builder.Services.AddHostedService<WebhookDeliveryWorker>();
    builder.Services.AddHostedService<EngineEventPollingWorker>();
    builder.Services.AddHostedService<MessageProcessingWorker>();
}

// ---------- Authentication / Authorization ----------
// Standard ASP.NET Core authentication-scheme registration — none existed
// before Phase 5. All validity logic lives in ApiKeyService (Phase 4); this
// handler only calls it. No roles/policies: every protected endpoint just
// requires a valid, non-revoked, non-expired API key — nothing in the
// current domain model calls for anything more granular than that.
builder.Services.AddAuthentication(ApiKeyAuthenticationOptions.SchemeName)
    .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationOptions.SchemeName, null);
builder.Services.AddAuthorization();

// ---------- Health checks ----------
// Stale-after thresholds are a multiple of each worker's own configured
// poll interval (read directly from configuration here, since the options
// DI container isn't built yet) rather than a fixed constant — so
// retuning WebhookWorker:PollIntervalSeconds doesn't make this health
// check start reporting Unhealthy for a worker that's actually behaving
// exactly as configured.
var webhookWorkerOptionsForHealth =
    builder.Configuration.GetSection(WebhookWorkerOptions.SectionName).Get<WebhookWorkerOptions>()
    ?? new WebhookWorkerOptions();
var engineEventWorkerOptionsForHealth =
    builder.Configuration.GetSection(EngineEventWorkerOptions.SectionName).Get<EngineEventWorkerOptions>()
    ?? new EngineEventWorkerOptions();
var messageWorkerOptionsForHealth =
    builder.Configuration.GetSection(MessageWorkerOptions.SectionName).Get<MessageWorkerOptions>()
    ?? new MessageWorkerOptions();

builder.Services.AddHealthChecks()
    .AddNpgSql(connectionString, name: "postgres")
    .AddCheck<EngineHealthCheck>("whatsapp-engine")
    .AddTypeActivatedCheck<WorkerHealthCheck>(
        "webhook-delivery-worker",
        args: new object[]
        {
            "webhook-delivery", TimeSpan.FromSeconds(Math.Max(30, webhookWorkerOptionsForHealth.PollIntervalSeconds * 4))
        })
    .AddTypeActivatedCheck<WorkerHealthCheck>(
        "engine-event-worker",
        args: new object[]
        {
            "engine-events", TimeSpan.FromSeconds(Math.Max(30, engineEventWorkerOptionsForHealth.PollIntervalSeconds * 4))
        })
    .AddTypeActivatedCheck<WorkerHealthCheck>(
        "message-processing-worker",
        args: new object[]
        {
            "message-processing", TimeSpan.FromSeconds(Math.Max(30, messageWorkerOptionsForHealth.PollIntervalSeconds * 4))
        });

// ---------- Swagger ----------
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "WhatsApp Gateway API",
        Version = "v1",
        Description = "Private, self-hosted WhatsApp gateway for Bimbo — transactional messaging (order confirmations, rider updates, OTPs)."
    });

    options.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "API key as: Bearer YOUR_API_KEY"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "ApiKey" }
            },
            Array.Empty<string>()
        }
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

var app = builder.Build();

// ---------- Database migrations / bootstrap ----------
// Database:MigrateOnStartup (env Database__MigrateOnStartup=true) applies
// pending EF migrations before serving traffic: on in docker-compose for
// local/dev use, off by default so tests and production deploys keep
// running migrations as an explicit step.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.MigrateAsync();
}

// `create-api-key [name]` (e.g. `docker compose run --rm api create-api-key admin`)
// mints an API key, prints the plaintext once, and exits without serving.
// This closes the bootstrap gap noted in ApiKeysController: key management
// requires a key, so the very first one has to come from the host itself.
if (args.Length > 0 && args[0] == "create-api-key")
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.MigrateAsync();
    var keyName = args.Length > 1 ? args[1] : "bootstrap";
    var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
        .CreateAsync(new CreateApiKeyRequest(keyName, null), CancellationToken.None);
    if (created.IsSuccess)
    {
        Console.WriteLine($"API key '{created.Value!.Name}' created. Store it now; it is not shown again:");
        Console.WriteLine(created.Value.PlaintextKey);
    }
    else
    {
        Console.Error.WriteLine($"Could not create API key: {created.Error!.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/swagger/v1/swagger.json", "WhatsApp Gateway API v1"));
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
// Predicate-filtered so /health's behavior is exactly what it was before
// Phase 6 (Postgres only) — HealthEndpointTests (Phase 2) asserts this
// endpoint's aggregate status using a Testcontainers factory that never
// runs a Go engine, so folding the engine check into the same aggregate
// would break a currently-passing test for a reason unrelated to what it's
// actually testing. /health/engine and /health/workers are new and separate
// for the same reason.
var nonAggregateHealthChecks = new HashSet<string>
    { "whatsapp-engine", "webhook-delivery-worker", "engine-event-worker", "message-processing-worker" };
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = check => !nonAggregateHealthChecks.Contains(check.Name)
});
app.MapHealthChecks("/health/engine", new HealthCheckOptions
{
    Predicate = check => check.Name == "whatsapp-engine"
});
app.MapHealthChecks("/health/workers", new HealthCheckOptions
{
    Predicate = check => check.Name is "webhook-delivery-worker" or "engine-event-worker" or "message-processing-worker"
});

app.Run();

// Exposed for WebApplicationFactory in integration tests.
public partial class Program { }
