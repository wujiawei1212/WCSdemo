using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class InfrastructureRegistrationTests
{
    [Fact]
    public void AddWcsInfrastructure_EmptyConnectionString_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddWcsInfrastructure(" "));
    }

    [Fact]
    public void AddWcsInfrastructure_RegistersContextAndUnitOfWork()
    {
        var services = new ServiceCollection();
        services.AddWcsInfrastructure("server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<WcsDbContext>());
        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
    }
}
