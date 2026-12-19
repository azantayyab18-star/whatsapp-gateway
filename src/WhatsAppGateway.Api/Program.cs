using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using WhatsAppGateway.Application.Configuration;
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
builder.Services.Configure<WebhookSecurityOptions>(builder.Configuration.GetSection(WebhookSecurityOptions.SectionName));
builder.Services.PostConfigure<WebhookSecurityOptions>(o => o.EncryptionKeyBase64 = webhookEncryptionKey);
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
        sp.GetRequiredService<ILogger<MessageService>>(),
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
var apiKeySecret = builder.Configuration["API_KEY_HASH_SECRET"];
if (string.IsNullOrWhiteSpace(apiKeySecret) || Encoding.UTF8.GetByteCount(apiKeySecret) < 32 ||
    apiKeySecret == "replace-with-a-different-long-random-string")
{
    throw new InvalidOperationException("Set API_KEY_HASH_SECRET to a non-placeholder secret of at least 32 bytes.");
}
builder.Services.AddSingleton(new ApiKeyOptions(apiKeySecret));
builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddSingleton<EngineEventFailures>();
builder.Services.AddScoped<IEngineEventTransaction, EngineEventTransaction>();
builder.Services.AddScoped<IEngineEventProcessor, EngineEventProcessor>();

// ---------- Webhook security & delivery (Phase 7) ----------
builder.Services.AddSingleton<AesGcmWebhookSecretProtector>();
builder.Services.AddSingleton<IWebhookSecretProtector>(sp => sp.GetRequiredService<AesGcmWebhookSecretProtector>());
// Own typed HttpClient, deliberately separate from WhatsMeowEngineClient's —
// these calls go to arbitrary third-party subscriber URLs, not the trusted
// internal engine. No BaseAddress (target URL varies per webhook); a fixed
// timeout independent of WhatsAppEngineOptions so a slow/hanging subscriber
// can never be tuned by (or confused with) engine configuration.
builder.Services.AddHttpClient<IWebhookDeliverySender, HttpWebhookDeliverySender>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(PublicWebhookTransport.Create);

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
var secret = builder.Configuration["JWT_SECRET"];
if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32 ||
    secret == "replace-with-a-long-random-string")
{
    throw new InvalidOperationException("Set JWT_SECRET to a random secret of at least 32 bytes.");
}
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
builder.Services.AddSingleton(signingKey);
var auth = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
if (builder.Environment.IsProduction() && string.IsNullOrWhiteSpace(auth.InviteCode) && !auth.AllowOpenRegistration)
{
    throw new InvalidOperationException("Set Auth:InviteCode or explicitly enable Auth:AllowOpenRegistration in Production.");
}
if (auth.AccessTokenMinutes is < 1 or > 15)
{
    throw new InvalidOperationException("Set Auth:AccessTokenMinutes between 1 and 15.");
}
builder.Services.AddSingleton(auth);
builder.Services.AddMemoryCache();
builder.Services.AddScoped<SessionValidation>();
builder.Services.AddSingleton<IAuthTokenService, SessionTokens>();
builder.Services.AddSingleton<IPasswordHashingService, AspNetIdentityPasswordHashingService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();

builder.Services.AddAuthentication("Gateway")
    .AddPolicyScheme("Gateway", null, options => options.ForwardDefaultSelector = context =>
        context.Request.Headers.Authorization.ToString().Count(c => c == '.') == 2
            ? JwtBearerDefaults.AuthenticationScheme : ApiKeyAuthenticationOptions.SchemeName)
    .AddJwtBearer(options =>
    {
        options.EventsType = typeof(SessionValidation);
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = SessionTokens.Issuer, ValidAudience = SessionTokens.Issuer,
            IssuerSigningKey = signingKey, ValidateIssuerSigningKey = true,
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(10),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 }
        };
    })
    .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationOptions.SchemeName, null);
builder.Services.AddAuthorization();
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var section = builder.Configuration.GetSection("ForwardedHeaders");
    options.ForwardLimit = section.GetValue("ForwardLimit", 1);
    var networks = section["KnownNetworks"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        ?? ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];
    foreach (var network in networks)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }

    var proxies = section["KnownProxies"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
    foreach (var proxy in proxies)
    {
        options.KnownProxies.Add(IPAddress.Parse(proxy));
    }
});
builder.AddGatewayRateLimiting();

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
        Description = "Self-hosted WhatsApp gateway for developer testing."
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
// Production runs migrations as a separate deployment step.
var migrateOnly = args.FirstOrDefault() == "migrate-database";
if (migrateOnly || app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.MigrateAsync();
}

if (migrateOnly) return;

if (args.FirstOrDefault() == "rotate-webhook-secrets")
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
    var protector = scope.ServiceProvider.GetRequiredService<AesGcmWebhookSecretProtector>();
    await using var transaction = await db.Database.BeginTransactionAsync();
    var hooks = await db.Webhooks.FromSqlRaw("""SELECT * FROM "Webhooks" FOR UPDATE""").ToListAsync();
    var rotated = 0;
    foreach (var hook in hooks.Where(hook => protector.NeedsRotation(hook.SecretHash)))
    {
        hook.SecretHash = protector.Protect(protector.Unprotect(hook.SecretHash));
        rotated++;
    }
    await db.SaveChangesAsync();
    await transaction.CommitAsync();
    Console.WriteLine($"Re-encrypted {rotated} webhook secrets.");
    return;
}

if (args.FirstOrDefault() == "promote-admin")
{
    if (args.Length != 2) throw new ArgumentException("Usage: promote-admin <registered email>");
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
    var email = args[1].Trim().ToUpperInvariant();
    var updated = await db.Users.Where(u => u.NormalizedEmail == email && u.IsActive)
        .ExecuteUpdateAsync(update => update.SetProperty(u => u.IsAdmin, true));
    Console.WriteLine(updated == 1 ? "Admin access granted. Sign in again." : "Account not found.");
    Environment.ExitCode = updated == 1 ? 0 : 1;
    return;
}

if (args.Length > 0 && args[0] == "create-api-key")
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.MigrateAsync();
    var keyName = args.Length > 1 ? args[1] : "bootstrap";
    var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
        .CreateAsync(Guid.Empty, new CreateApiKeyRequest(keyName, null), CancellationToken.None);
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

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} from {ClientIp} responded {StatusCode} in {Elapsed:0.0000} ms";
    options.EnrichDiagnosticContext = (diagnostic, context) =>
        diagnostic.Set("ClientIp", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/swagger/v1/swagger.json", "WhatsApp Gateway API v1"));
}

if (app.Configuration.GetValue<int?>("HTTPS_PORT") is > 0)
{
    app.UseHttpsRedirection();
}
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.Use(async (context, next) =>
{
    // Only send endpoints need a validated identity before the limiter runs.
    if (context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == GatewayRateLimiting.SendMessage)
    {
        var authentication = await context.AuthenticateAsync();
        if (authentication.Succeeded)
        {
            context.User = authentication.Principal!;
        }
    }

    await next(context);
});
app.UseRateLimiter();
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
