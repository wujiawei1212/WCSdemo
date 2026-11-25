using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>EF Core 设计时上下文工厂：迁移命令无需启动 WebApi。</summary>
public sealed class WcsDbContextFactory : IDesignTimeDbContextFactory<WcsDbContext>
{
    /// <summary>目标 MySQL 版本（与 Docker Compose 的 8.0 一致）。</summary>
    public static readonly MySqlServerVersion ServerVersion = new(new Version(8, 0, 36));

    public WcsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("WCS_DB_CONNECTION")
            ?? "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs";

        var options = new DbContextOptionsBuilder<WcsDbContext>()
            .UseMySql(connectionString, ServerVersion)
            .Options;

        return new WcsDbContext(options);
    }
}
