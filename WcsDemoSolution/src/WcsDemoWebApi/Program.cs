using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using WcsDemo.Domain.Wcs;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Wcs;
using WcsDemo.Wms;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;
using WcsDemoWebApi.Hubs;

if (HealthCheckProbe.IsProbeCommand(args))
{
    Environment.ExitCode = await HealthCheckProbe.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) =>
{
    if (context.Configuration.GetValue<bool>("Serilog:ConsoleOnly"))
    {
        configuration
            .MinimumLevel.Warning()
            .Enrich.FromLogContext()
            .WriteTo.Console();
        return;
    }

    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext();
});

var connectionString = builder.Configuration.GetConnectionString("WcsDatabase")
    ?? throw new InvalidOperationException("缺少连接串 ConnectionStrings:WcsDatabase");

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(
            new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        options.JsonSerializerOptions.Converters.Add(new BeijingDateTimeJsonConverter());
        options.JsonSerializerOptions.Converters.Add(new BeijingDateTimeOffsetJsonConverter());
    });

builder.Services.AddOpenApi();

builder.Services.AddWcsInfrastructure(connectionString);
builder.Services.AddWcsIdentity().AddDefaultTokenProviders();
builder.Services.AddWcsWms();
builder.Services.AddWcsEngine(builder.Configuration);
builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PayloadSerializerOptions.Converters.Add(
            new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        options.PayloadSerializerOptions.Converters.Add(new BeijingDateTimeJsonConverter());
        options.PayloadSerializerOptions.Converters.Add(new BeijingDateTimeOffsetJsonConverter());
    });
builder.Services.Replace(ServiceDescriptor.Singleton<IWcsMonitorNotifier, SignalRMonitorNotifier>());

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.Configure<SimulatorApiKeyOptions>(
    builder.Configuration.GetSection(SimulatorApiKeyOptions.SectionName));
builder.Services.AddSingleton<JwtTokenService>();

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((options, jwtOptionsAccessor) =>
    {
        var jwt = jwtOptionsAccessor.Value;
        RuntimeSecurityValidator.ValidateJwtSigningKey(jwt.SigningKey, builder.Environment.EnvironmentName);

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            RoleClaimType = ClaimTypes.Role,
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/monitor"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Principal?.FindFirstValue("sub");
                if (string.IsNullOrWhiteSpace(userId))
                {
                    context.Fail("令牌缺少用户标识");
                    return;
                }

                var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
                var user = await userManager.FindByIdAsync(userId);
                if (user is null || !user.IsActive)
                    context.Fail("账号不存在或已停用");
            },
        };
    });

builder.Services.AddAuthorization(AuthPolicies.Configure);

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database")
    .AddCheck<WcsHealthCheck>("wcs");

var app = builder.Build();

RuntimeSecurityValidator.ValidateJwtSigningKey(
    app.Services.GetRequiredService<IOptions<JwtOptions>>().Value.SigningKey,
    app.Environment.EnvironmentName);

app.UseExceptionHandler();
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<MonitorHub>("/hubs/monitor");
app.MapHealthChecks("/health").AllowAnonymous();

if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    await DatabaseInitializer.MigrateAsync(app.Services);
}

if (app.Configuration.GetValue("Identity:SeedDefaultAdmin", true))
{
    await IdentitySeeder.SeedAsync(app.Services);
}

app.Run();

public partial class Program;
