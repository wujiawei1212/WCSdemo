using Microsoft.EntityFrameworkCore;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemo.Infrastructure.Tests;

internal static class TestDbContexts
{
    public static WcsDbContext InMemory() =>
        new(new DbContextOptionsBuilder<WcsDbContext>()
            .UseInMemoryDatabase($"wcs-tests-{Guid.NewGuid():N}")
            .Options);

    public static WcsDbContext MySql() =>
        new(new DbContextOptionsBuilder<WcsDbContext>()
            .UseMySql(
                "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs",
                new MySqlServerVersion(new Version(8, 0, 36)))
            .Options);
}
