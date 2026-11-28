using OsitoPolar.Shared.Caching;
using OsitoPolar.Shared.Resilience;
using OsitoPolar.Shared.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using OsitoPolar.EquipmentService.Domain.Repositories;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.EquipmentService.Application.Internal.CommandServices;
using OsitoPolar.EquipmentService.Application.Internal.QueryServices;
using OsitoPolar.EquipmentService.Infrastructure.Persistence.EFC.Configuration;
using OsitoPolar.EquipmentService.Infrastructure.Persistence.EFC.Repositories;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Persistence.EFC.Configuration.Extensions;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Interfaces.ASP.Configuration;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Interfaces.ASP.Configuration.Extensions;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Tokens.JWT.Configuration;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Tokens.JWT.Services;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Pipeline.Middleware.Extensions;
using MassTransit;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

// CORS Configuration
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAllPolicy",
        policy => policy.AllowAnyOrigin()
            .AllowAnyMethod()
            .AllowAnyHeader()
            .WithExposedHeaders("Retry-After"));
});

// Database Configuration
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings__DefaultConnection is not configured (set it via environment).");

builder.Services.AddDbContext<EquipmentDbContext>(options =>
{
    if (connectionString != null)
    {
        options.UseMySQL(connectionString)
            .EnableSensitiveDataLogging()
            .EnableDetailedErrors();
    }
});

// ⚠️ CRÍTICO: Register DbContext as base class for UnitOfWork and BaseRepository
// Sin esto, obtendrás error: "Unable to resolve service for type 'Microsoft.EntityFrameworkCore.DbContext'"
builder.Services.AddScoped<DbContext>(provider => provider.GetRequiredService<EquipmentDbContext>());

// Dependency Injection - Repositories
OsitoPolar.EquipmentService.Shared.Infrastructure.Idempotency.IdempotencyExtensions.AddIdempotency(builder.Services);
builder.Services.AddScoped<IEquipmentRepository, EquipmentRepository>();
builder.Services.AddScoped<OsitoPolar.EquipmentService.Shared.Domain.Repositories.IUnitOfWork, OsitoPolar.EquipmentService.Shared.Infrastructure.Persistence.EFC.Repositories.UnitOfWork>();

// Dependency Injection - Services
builder.Services.AddScoped<IEquipmentCommandService, EquipmentCommandService>();
builder.Services.AddScoped<IEquipmentQueryService, EquipmentQueryService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<OsitoPolar.EquipmentService.Application.Internal.ReadingServices.IReadingsPublisher,
    OsitoPolar.EquipmentService.Application.Internal.ReadingServices.MassTransitReadingsPublisher>();
builder.Services.AddScoped<OsitoPolar.EquipmentService.Application.Internal.ReadingServices.EquipmentReadingRecorder>();

// JWT Token Configuration - Must use same secret as IAM Service
builder.Services.Configure<TokenSettings>(builder.Configuration.GetSection("TokenSettings"));
if (string.IsNullOrWhiteSpace(builder.Configuration["TokenSettings:Secret"]))
    throw new InvalidOperationException("TokenSettings__Secret is not configured (set it via environment).");
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddTransient<ServiceTokenHandler>();

// ✅ FASE 2: HTTP Facades for Microservices Communication

// 1. EquipmentContextFacade - For OTHER services to call Equipment Service
builder.Services.AddScoped<OsitoPolar.EquipmentService.Interfaces.ACL.IEquipmentContextFacade, OsitoPolar.EquipmentService.Application.ACL.EquipmentContextFacade>();

// 2. ProfilesHttpFacade - For Equipment Service to call Profiles Service
builder.Services.AddHttpClient<OsitoPolar.EquipmentService.Shared.Interfaces.ACL.IProfilesContextFacade, OsitoPolar.EquipmentService.Application.ACL.Services.ProfilesHttpFacade>(client =>
{
    var profilesUrl = builder.Configuration["ServiceUrls:ProfilesService"]
        ?? throw new InvalidOperationException("ProfilesService URL not configured");

    client.BaseAddress = new Uri(profilesUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("User-Agent", "Equipment-Service/1.0");
}).AddOsitoResilience().AddHttpMessageHandler<ServiceTokenHandler>();

// 3. NotificationsHttpFacade - For Equipment Service to call Notifications Service
builder.Services.AddHttpClient<OsitoPolar.EquipmentService.Shared.Interfaces.ACL.INotificationContextFacade, OsitoPolar.EquipmentService.Application.ACL.Services.NotificationsHttpFacade>(client =>
{
    var notificationsUrl = builder.Configuration["ServiceUrls:NotificationsService"]
        ?? throw new InvalidOperationException("NotificationsService URL not configured");

    client.BaseAddress = new Uri(notificationsUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("User-Agent", "Equipment-Service/1.0");
}).AddOsitoResilience().AddHttpMessageHandler<ServiceTokenHandler>();

// 4. AnalyticsHttpFacade - maintenance forecast (ML risk model) from Analytics Service
builder.Services.AddHttpClient<OsitoPolar.EquipmentService.Shared.Interfaces.ACL.IAnalyticsContextFacade, OsitoPolar.EquipmentService.Application.ACL.Services.AnalyticsHttpFacade>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["ServiceUrls:AnalyticsService"] ?? "http://localhost:5008");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.Add("User-Agent", "Equipment-Service/1.0");
}).AddOsitoResilience().AddHttpMessageHandler<ServiceTokenHandler>();
builder.Services.AddScoped<OsitoPolar.EquipmentService.Application.Internal.MaintenanceForecasting.MaintenanceForecastService>();

// ===========================
// MassTransit + RabbitMQ Configuration
// ===========================
builder.Services.AddMassTransit(x =>
{
    // One queue per service+consumer ("equipment-<Message>") so same-named consumers in other services never share it.
    x.SetEndpointNameFormatter(new DefaultEndpointNameFormatter("equipment-", includeNamespace: false));
    x.AddConsumer<OsitoPolar.EquipmentService.Application.Internal.ReadingServices.EquipmentTemperatureObservedConsumer>();

    // Configure RabbitMQ
    x.UsingRabbitMq((context, cfg) =>
    {
        var rabbitMqHost = builder.Configuration["RabbitMQ:Host"] ?? "localhost";
        var rabbitMqPort = builder.Configuration["RabbitMQ:Port"] ?? "5672";
        var rabbitMqUser = builder.Configuration["RabbitMQ:Username"] ?? "guest";
        var rabbitMqPass = builder.Configuration["RabbitMQ:Password"] is { Length: > 0 } rmqPass ? rmqPass : "guest";

        cfg.Host($"rabbitmq://{rabbitMqHost}:{rabbitMqPort}", h =>
        {
            h.Username(rabbitMqUser);
            h.Password(rabbitMqPass);
        });

        // Configure message retry policy
        cfg.UseMessageRetry(r => r.Incremental(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)));

        // Auto-configure all consumers
        cfg.ConfigureEndpoints(context);
    });
});

Console.WriteLine("✅ MassTransit + RabbitMQ configured for Equipment Service");

// Controllers
builder.Services.AddControllers(options =>
{
    options.Conventions.Add(new KebabCaseRouteNamingConvention());
})
    .AddJsonOptions(o => OsitoPolar.EquipmentService.Shared.Contracts.ApiJson.Configure(o.JsonSerializerOptions));
OsitoPolar.EquipmentService.Shared.Contracts.ApiContractExtensions.AddApiContract(builder.Services);

// Swagger/OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "OsitoPolar Equipment Service API",
        Version = "v1",
        Description = "Equipment Microservice - Equipment Management & Rental"
    });
    options.EnableAnnotations();
});

builder.Services.AddOsitoHealth().AddDbContextReadyCheck<EquipmentDbContext>();

builder.Services.AddLookupCache();

var app = builder.Build();

// Verify database connection on startup
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var context = services.GetRequiredService<EquipmentDbContext>();
    try
    {
        if (builder.Configuration.GetValue<bool>("Database:UseMigrations")) context.Database.Migrate(); // baseline first, see SCHEMA-CHANGES.md
        else
        {
            context.Database.EnsureCreated();
            // Databases created by an older model never get new tables/columns from EnsureCreated: add them (additive, idempotent, never throws).
            if (builder.Configuration.GetValue("Database:AutoUpgrade", true))
                OsitoPolar.Shared.Schema.SchemaUpgrader.UpgradeAsync(context, scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SchemaUpgrader")).GetAwaiter().GetResult();
        }
        Console.WriteLine("✅ Database connection successful and schema ensured");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"❌ Database connection failed: {ex.Message}");
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

OsitoPolar.EquipmentService.Shared.Contracts.ApiContractExtensions.UseApiExceptionHandler(app);
app.UseCors("AllowAllPolicy");

// JWT Authorization Middleware - validates tokens and sets HttpContext.Items["User"]
app.UseRequestAuthorization();

// Optional Idempotency-Key on POST (after auth so the caller is known)
OsitoPolar.EquipmentService.Shared.Infrastructure.Idempotency.IdempotencyExtensions.UseIdempotency(app,
    ctx => (ctx.Items["User"] as OsitoPolar.EquipmentService.Shared.Domain.Model.User)?.Id ?? 0);

app.UseAuthorization();

app.MapControllers();
app.MapOsitoHealth();

Console.WriteLine("🚀 Equipment Service running on port 5003");

app.Run();
