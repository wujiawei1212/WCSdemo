using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Testcontainers.MySql;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

/// <summary>
/// 真实 MySQL 集成测试标记：
/// 优先使用环境变量 <c>WCS_TEST_MYSQL_CONNECTION</c>（CI MySQL 服务容器或本地 MySQL），
/// 其次使用本地 Docker Daemon（Testcontainers.MySql）；两者均不可用时显式跳过。
/// </summary>
public sealed class MySqlIntegrationFactAttribute : FactAttribute
{
    public MySqlIntegrationFactAttribute()
    {
        if (!MySqlTestEnvironment.IsAvailable)
        {
            Skip = "未配置 WCS_TEST_MYSQL_CONNECTION 且本机未检测到可用 Docker Daemon，跳过真实 MySQL 集成测试（CI 环境强制执行）";
        }
    }
}

internal static class MySqlTestEnvironment
{
    public const string EnvVarName = "WCS_TEST_MYSQL_CONNECTION";

    public static string? ConfiguredConnectionString =>
        Environment.GetEnvironmentVariable(EnvVarName);

    public static bool HasDockerSocket => CheckDockerEndpointExists();

    public static bool IsAvailable =>
        !string.IsNullOrWhiteSpace(ConfiguredConnectionString) || HasDockerSocket;

    private static bool CheckDockerEndpointExists()
    {
        var dockerHost = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (!string.IsNullOrWhiteSpace(dockerHost))
            return true;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return File.Exists(@"\\.\pipe\docker_engine");

        return File.Exists("/var/run/docker.sock");
    }
}

/// <summary>为每个集成测试类分配独立隔离的 MySQL 8 数据库并在测试结束后清理。</summary>
public sealed class MySqlTestFixture : IAsyncLifetime
{
    private MySqlContainer? _container;
    private string? _adminConnectionString;
    private string? _databaseName;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        if (!MySqlTestEnvironment.IsAvailable)
            return;

        var configured = MySqlTestEnvironment.ConfiguredConnectionString;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var adminBuilder = new MySqlConnectionStringBuilder(configured)
            {
                Database = string.Empty,
            };
            _adminConnectionString = adminBuilder.ConnectionString;
            _databaseName = $"wcsdemo_it_{Guid.NewGuid():N}";

            await using var conn = new MySqlConnection(_adminConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
            await cmd.ExecuteNonQueryAsync();

            var builder = new MySqlConnectionStringBuilder(configured)
            {
                Database = _databaseName,
            };
            ConnectionString = builder.ConnectionString;
            return;
        }

        _container = new MySqlBuilder("mysql:8.0.36")
            .WithDatabase("wcsdemo_it")
            .WithUsername("wcs")
            .WithPassword("wcs_test_pwd")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();
    }

    public ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWcsInfrastructure(ConnectionString);
        services.AddWcsIdentity();
        return services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_adminConnectionString) && !string.IsNullOrWhiteSpace(_databaseName))
        {
            try
            {
                await using var conn = new MySqlConnection(_adminConnectionString);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"DROP DATABASE IF EXISTS `{_databaseName}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // 测试清理失败不覆盖真实断言结果
            }
        }
    }
}
