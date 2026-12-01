using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class FileLayoutSourceAndRegistrationTests
{
    [Fact]
    public async Task FileLayoutSource_LoadsDefaultLayoutJsonWithGridAndSimulationParameters()
    {
        var layoutPath = Path.Combine(AppContext.BaseDirectory, "layout.json");
        Assert.True(File.Exists(layoutPath), $"输出目录缺少示例布局文件：{layoutPath}");

        var source = new FileLayoutSource(layoutPath);
        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(1, layout!.Version);
        Assert.Equal(3, layout.Warehouse.Rows);
        Assert.Equal(4, layout.Warehouse.Columns);
        Assert.Equal(2, layout.Warehouse.Layers);
        Assert.NotNull(layout.Grid);
        Assert.NotNull(layout.Grid!.Cells);
        Assert.Equal(24, layout.Grid.Cells!.Count);
        Assert.Equal(5, layout.Devices.Count);
        Assert.Contains(layout.Devices, d => d.DeviceId == "SHUTTLE-01" && d.DeviceType == DeviceType.Shuttle);
        Assert.Contains(layout.Devices, d => d.DeviceId == "LIFT-02" && d.DeviceType == DeviceType.Lift);
        Assert.Contains(layout.Devices, d =>
            d.DeviceId == "CONVEYOR-01"
            && d.DeviceType == DeviceType.Conveyor
            && d.Layer == 1 && d.Row == 3 && d.Column == 1);
        Assert.True(layout.GridMap!.IsConveyor(new Position(3, 1, 1)));
        Assert.Equal([new Position(3, 1, 1)], layout.GridMap.ConveyorCells);
        Assert.Equal(1.0, layout.Simulation.TravelSecondsPerCell);
        Assert.Equal(90, layout.Simulation.TargetChargeLevel);
        Assert.Equal(0.01, layout.Simulation.FaultInjection.RandomFailureRate);
    }

    [Fact]
    public void ResolveLayoutFilePath_FallsBackToBaseDirectoryWhenMissingInContentRoot()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), $"wcs-sim-root-{Guid.NewGuid():N}");
        var baseDir = Path.Combine(Path.GetTempPath(), $"wcs-sim-base-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootDir);
        Directory.CreateDirectory(baseDir);

        try
        {
            var baseLayout = Path.Combine(baseDir, "layout.json");
            File.WriteAllText(baseLayout, "{}");

            // 当内容根（如仓库根目录）不存在 layout.json 时，回退到程序输出目录
            var resolvedFallback = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                "layout.json", rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(baseLayout), resolvedFallback);

            // 当内容根存在 layout.json 时，优先采用内容根路径
            var rootLayout = Path.Combine(rootDir, "layout.json");
            File.WriteAllText(rootLayout, "{}");
            var resolvedRoot = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                "layout.json", rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(rootLayout), resolvedRoot);

            // 绝对路径直接原样返回
            var resolvedAbsolute = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                baseLayout, rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(baseLayout), resolvedAbsolute);
        }
        finally
        {
            Directory.Delete(rootDir, recursive: true);
            Directory.Delete(baseDir, recursive: true);
        }
    }
}
