using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>EF Core 设计时上下文工厂：供 <c>dotnet ef</c> 迁移命令直接构建模型，无需启动 WebApi。</summary>
public sealed class WcsDbContextFactory : IDesignTimeDbContextFactory<WcsDbContext>
{
    /// <summary>目标 MySQL 版本（与 Docker Compose 的 8.0 一致）。</summary>
    public static readonly MySqlServerVersion ServerVersion = new(new Version(8, 0, 36));

    /// <summary>创建仅用于 EF Core 设计时工具链的 <see cref="WcsDbContext"/> 实例。</summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>配置好 MySQL 提供程序的 <see cref="WcsDbContext"/>。</returns>
    public WcsDbContext CreateDbContext(string[] args)
    {
        // 优先读取环境变量 WCS_DB_CONNECTION，缺省回退到本地开发环境默认连接串
        var connectionString = Environment.GetEnvironmentVariable("WCS_DB_CONNECTION")
            ?? "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs";

        var options = new DbContextOptionsBuilder<WcsDbContext>()
            .UseMySql(connectionString, ServerVersion)
            .Options;

        return new WcsDbContext(options);
    }
}
