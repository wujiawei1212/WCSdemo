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

// 容器健康检查探针入口：检测到 --healthcheck 参数时短路完整 WebHost 启动流程，直接探测本地 /health 并退出。
if (HealthCheckProbe.IsProbeCommand(args))
{
    Environment.ExitCode = await HealthCheckProbe.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) =>
{
    // Serilog:ConsoleOnly 供集成测试或 CLI 工具抑制文件日志写入、仅保留控制台 Warning 及以上输出。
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

// REST 与 SignalR 必须保持完全一致的 JSON 契约：camelCase 命名、字符串枚举（禁止整数值）、统一 UTC+8 北京时间。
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
// AddWcsEngine 默认注册空通知器，在 WebApi 宿主中替换为基于 SignalR 的实时广播器。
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
            // 取消默认 5 分钟时钟偏移容忍，确保令牌过期即刻生效。
            ClockSkew = TimeSpan.Zero,
            RoleClaimType = ClaimTypes.Role,
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // 浏览器 WebSocket / SSE 握手无法自定义 Authorization 请求头，SignalR 客户端通过查询参数传递 JWT。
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
                // 每次验签后回查数据库确认账号未被停用或删除，使管理员停用账号操作立即使既有令牌失效。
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

// 在构建完成后再次校验签名密钥，拦截通过后期配置覆盖注入弱密钥或占位密钥的情况。
RuntimeSecurityValidator.ValidateJwtSigningKey(
    app.Services.GetRequiredService<IOptions<JwtOptions>>().Value.SigningKey,
    app.Environment.EnvironmentName);

// 异常处理器必须位于请求管道最前端，以统一兜底后续认证、日志及端点异常并返回 ProblemDetails。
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

// 迁移与默认管理员种子可通过配置关闭，供测试宿主或受控部署环境按需跳过。
if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    await DatabaseInitializer.MigrateAsync(app.Services);
}

if (app.Configuration.GetValue("Identity:SeedDefaultAdmin", true))
{
    await IdentitySeeder.SeedAsync(app.Services);
}

app.Run();

/// <summary>供 WebApplicationFactory 集成测试定位入口程序集。</summary>
public partial class Program;
