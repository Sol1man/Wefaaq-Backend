using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using Wefaaq.Api.Auth;
using Wefaaq.Api.Extensions;
using Wefaaq.Api.Middleware;
using Wefaaq.Bll.Interfaces;
using Wefaaq.Bll.Mappings;
using Wefaaq.Bll.Services;
using Wefaaq.Bll.Validators;
using Wefaaq.Dal;
using Wefaaq.Dal.Repositories;
using Wefaaq.Dal.RepositoriesInterfaces;

// Configure builder to disable file watching in production (fixes Railway inotify limit)
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Directory.GetCurrentDirectory(),
    // Disable file watching to avoid Railway's inotify instance limit
    WebRootPath = "wwwroot"
});

// Manually configure appsettings without file watching in production
var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
var isDevelopment = environment == "Development";

builder.Configuration
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: isDevelopment)
    .AddJsonFile($"appsettings.{environment}.json", optional: true, reloadOnChange: isDevelopment)
    .AddEnvironmentVariables();

// Add services to the container
builder.Services.AddControllers()
    .AddApplicationPart(typeof(Program).Assembly)
    .AddControllersAsServices()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    });

// Configure DbContext with SQL Server
// Get connection string from environment variable (Railway) or appsettings.json (local)
var connectionString = Environment.GetEnvironmentVariable("CONNECTION_STRING")
    ?? builder.Configuration.GetConnectionString("DefaultConnection");

builder.Services.AddDbContext<WefaaqContext>(options =>
    options.UseSqlServer(
        connectionString,
        sqlOptions => sqlOptions.EnableRetryOnFailure()
    )
);

// Register repositories
builder.Services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
builder.Services.AddScoped<IClientRepository, ClientRepository>();
builder.Services.AddScoped<IOrganizationRepository, OrganizationRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();

// Register services
builder.Services.AddScoped<IClientService, ClientService>();
builder.Services.AddScoped<IOrganizationService, OrganizationService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IClientDeletionService, ClientDeletionService>();
builder.Services.AddScoped<IClientBranchService, ClientBranchService>();
builder.Services.AddScoped<IExternalWorkerService, ExternalWorkerService>();
builder.Services.AddScoped<IUserPaymentService, UserPaymentService>();
builder.Services.AddScoped<IPasswordEncryptionService, PasswordEncryptionService>();
builder.Services.AddScoped<IClientOperationService, ClientOperationService>();
builder.Services.AddScoped<ICostService, CostService>();
builder.Services.AddScoped<IEmployeeSalaryService, EmployeeSalaryService>();
builder.Services.AddScoped<IRentService, RentService>();
builder.Services.AddScoped<IUserPermissionService, UserPermissionService>();

// Add AutoMapper
builder.Services.AddAutoMapper(typeof(MappingProfile));

// Add FluentValidation
builder.Services.AddValidatorsFromAssemblyContaining<ClientCreateDtoValidator>();

// Configure Firebase Authentication and JWT Bearer
builder.Services.AddFirebaseAuthentication(builder.Configuration);

// Add claims transformation for role injection
builder.Services.AddScoped<IClaimsTransformation, RoleClaimsTransformation>();

// Add authorization policies
builder.Services.AddAuthorizationPolicies();

// Configure Swagger/OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Wefaaq API",
        Version = "v1",
        Description = "API for managing clients and organizations"
    });

    // Add JWT Bearer security definition
    options.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Enter 'Bearer' [space] and then your Firebase ID token"
    });

    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] { }
        }
    });

    // Include XML comments if available
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

// Add CORS policy
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        // In production, specifically allow Vercel frontend; in development, allow any origin
        if (isDevelopment)
        {
            policy.AllowAnyOrigin()
                  .AllowAnyMethod()
                  .AllowAnyHeader();
        }
        else
        {
            policy.WithOrigins(
                      "https://wefaaq-admin.vercel.app",
                      "http://localhost:4200",  // Local development fallback
                      "http://localhost:5173"   // Vite dev server fallback
                  )
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline
// Enable Swagger in all environments for testing
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Wefaaq API v1");
    options.RoutePrefix = string.Empty; // Set Swagger UI at the app's root
});

app.UseCors("AllowAll");

// Performance diagnostics: log total wall-clock time for every HTTP request.
// Combined with EF Core command logging, this lets us see whether time is spent
// in SQL execution, network round-trips, or controller logic.
app.UseRequestTiming();

// Global exception handler - catches unhandled exceptions and returns proper JSON responses
app.UseGlobalExceptionHandler();

// Disable HTTPS redirection in production (Railway handles SSL at proxy level)
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.UseAutoWrapperConfig(apiVersion: "1.0");

app.MapControllers();

// Liveness probe for Railway's healthcheck. Railway only switches traffic to a new deploy
// once this answers — and it can only answer after the migrations below have run — so a
// deploy whose migration fails never replaces the version that is serving.
app.MapGet("/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();

// Apply pending EF migrations on startup, in every environment — deploying is all it takes,
// no hand-run SQL. Set Database__MigrateOnStartup=false (env var) to skip it.
// Seeding stays development-only.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<WefaaqContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
    {
        try
        {
            DatabaseMigrator.Migrate(db, logger);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "[Migrations] Database migration failed");

            // Outside development, never serve requests against a schema the code doesn't
            // match: stop here, so the deploy fails visibly and the previous one keeps running.
            if (!app.Environment.IsDevelopment())
            {
                throw;
            }
        }
    }
    else
    {
        logger.LogWarning("[Migrations] Skipped — Database:MigrateOnStartup is false");
    }

    if (app.Environment.IsDevelopment())
    {
        try
        {
            DataSeeder.SeedData(db);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while seeding the database.");
        }
    }

    // Client and branch balances are derived from client operations (WefaaqContext.ClientBalances).
    // Every save keeps them in step; this pass repairs anything written before that — or outside
    // the API. A failure here only leaves stale balances until the next save, so it never blocks
    // startup.
    try
    {
        var changes = await db.SyncClientBalancesAsync();
        foreach (var change in changes)
        {
            logger.LogInformation("[Balances] {Target} {Id}: {Old} -> {New}",
                change.Target, change.Id, change.OldBalance, change.NewBalance);
        }
        logger.LogInformation("[Balances] Synced with client operations — {Count} balance(s) corrected", changes.Count);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "[Balances] Could not sync client balances with client operations");
    }
}

// Railway port configuration (only in production)
if (!app.Environment.IsDevelopment())
{
    var port = Environment.GetEnvironmentVariable("PORT") ?? "5000";
    app.Urls.Add($"http://0.0.0.0:{port}");
}

app.Run();
