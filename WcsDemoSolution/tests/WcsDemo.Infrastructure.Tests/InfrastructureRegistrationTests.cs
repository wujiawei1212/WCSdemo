using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms.Repositories;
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
    public void AddWcsInfrastructure_RegistersContextUnitOfWorkAndAllRepositories()
    {
        var services = new ServiceCollection();
        services.AddWcsInfrastructure("server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        Assert.NotNull(sp.GetService<WcsDbContext>());
        Assert.NotNull(sp.GetService<IUnitOfWork>());
        Assert.NotNull(sp.GetService<IItemRepository>());
        Assert.NotNull(sp.GetService<ILocationRepository>());
        Assert.NotNull(sp.GetService<IContainerRepository>());
        Assert.NotNull(sp.GetService<IInventoryTransactionRepository>());
        Assert.NotNull(sp.GetService<IMoveOrderRepository>());
        Assert.NotNull(sp.GetService<IInboundOrderRepository>());
        Assert.NotNull(sp.GetService<IOutboundOrderRepository>());
        Assert.NotNull(sp.GetService<ITransferTaskRepository>());
        Assert.NotNull(sp.GetService<ITaskStepRepository>());
        Assert.NotNull(sp.GetService<ITaskEventRepository>());
        Assert.NotNull(sp.GetService<IDeviceStateSnapshotRepository>());
        Assert.NotNull(sp.GetService<ILayoutRepository>());
        Assert.NotNull(sp.GetService<IOperationLogRepository>());
    }
}
