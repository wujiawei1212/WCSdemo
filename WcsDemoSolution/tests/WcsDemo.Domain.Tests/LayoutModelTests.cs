using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class LayoutModelTests
{
    [Fact]
    public void Warehouse_DefaultsToNoVersion()
    {
        var warehouse = new Warehouse("一号库", 3, 4, 2);

        Assert.Equal(0, warehouse.CurrentVersionNumber);

        warehouse.SetCurrentVersion(3);

        Assert.Equal(3, warehouse.CurrentVersionNumber);
    }

    [Fact]
    public void Warehouse_InvalidDimensions_Throw()
    {
        Assert.Throws<DomainException>(() => new Warehouse("一号库", 0, 4, 2));
        Assert.Throws<DomainException>(() => new Warehouse("", 3, 4, 2));
    }

    [Fact]
    public void GridCell_Update_ReplacesKindAndConnectivity()
    {
        var cell = new GridCell(1, 1, 2, 3, GridCellKind.Location,
            GridDirection.East | GridDirection.West);

        cell.Update(GridCellKind.Buffer, GridDirection.North | GridDirection.South);

        Assert.Equal(GridCellKind.Buffer, cell.Kind);
        Assert.Equal(GridDirection.North | GridDirection.South, cell.Connectivity);
    }

    [Fact]
    public void DeviceInstance_ValidatesPortAndBattery()
    {
        Assert.Throws<DomainException>(() =>
            new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 0, 1, 1, 1));
        Assert.Throws<DomainException>(() =>
            new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, initialBattery: 101));

        var device = new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 80);
        device.MoveTo(2, 3, 2);

        Assert.Equal(2, device.Row);
        Assert.Equal(3, device.Column);
        Assert.Equal(2, device.Layer);
    }

    [Fact]
    public void BufferPosition_RequiresPositiveCapacity()
    {
        Assert.Throws<DomainException>(() =>
            new BufferPosition(1, "BUF-1", 1, 3, 4, capacity: 0));
    }

    [Fact]
    public void ChargingPolicy_RejectsInvalidThresholdOrdering()
    {
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 10, criticalBatteryThreshold: 20, targetChargeLevel: 90));

        var policy = new ChargingPolicy();

        Assert.Equal(20, policy.LowBatteryThreshold);
        Assert.Equal(10, policy.CriticalBatteryThreshold);
        Assert.Equal(50, policy.ChargeInterruptibleThreshold);
        Assert.Equal(70, policy.IdleChargeTriggerThreshold);
        Assert.Equal(10, policy.IdleChargeDelayMinutes);
        Assert.Equal(90, policy.TargetChargeLevel);
        Assert.Equal(ChargingPriority.High, policy.ChargeTaskPriority);
    }

    [Fact]
    public void ChargingPolicy_ValidatesStrictThresholdOrderingAndIdleDelay()
    {
        // 边界合法：Critical == Low，IdleTrigger == Target，IdleChargeDelayMinutes == 0
        var boundary = new ChargingPolicy(
            lowBatteryThreshold: 20,
            criticalBatteryThreshold: 20,
            targetChargeLevel: 70,
            chargeInterruptibleThreshold: 50,
            idleChargeTriggerThreshold: 70,
            idleChargeDelayMinutes: 0);
        Assert.Equal(50, boundary.ChargeInterruptibleThreshold);
        Assert.Equal(70, boundary.IdleChargeTriggerThreshold);
        Assert.Equal(0, boundary.IdleChargeDelayMinutes);

        // 严格不等式：Low < Interruptible < IdleTrigger <= Target
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 50, chargeInterruptibleThreshold: 50));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 55, chargeInterruptibleThreshold: 50));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(chargeInterruptibleThreshold: 70, idleChargeTriggerThreshold: 70));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(chargeInterruptibleThreshold: 75, idleChargeTriggerThreshold: 70));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(idleChargeTriggerThreshold: 95, targetChargeLevel: 90));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(idleChargeDelayMinutes: -1));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(chargeInterruptibleThreshold: double.NaN));
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(idleChargeTriggerThreshold: double.PositiveInfinity));
    }

    [Fact]
    public void ChargingPolicy_Update_Validates()
    {
        var policy = new ChargingPolicy();

        Assert.Throws<DomainException>(() => policy.Update(30, 40, 90, false, ChargingPriority.Normal));

        policy.Update(25, 15, 95, true, ChargingPriority.Normal, 45, 75, 15);

        Assert.True(policy.AllowChargeDuringTask);
        Assert.Equal(95, policy.TargetChargeLevel);
        Assert.Equal(45, policy.ChargeInterruptibleThreshold);
        Assert.Equal(75, policy.IdleChargeTriggerThreshold);
        Assert.Equal(15, policy.IdleChargeDelayMinutes);

        Assert.Throws<DomainException>(() => policy.Update(25, 15, 95, true, ChargingPriority.Normal, 75, 75, 10));
        Assert.Throws<DomainException>(() => policy.Update(25, 15, 95, true, ChargingPriority.Normal, 45, 75, -1));
    }

    [Fact]
    public void SimulationSetting_HasSpecifiedDefaults()
    {
        var setting = new SimulationSetting();

        Assert.Equal(1.0, setting.TravelSecondsPerCell);
        Assert.Equal(2.0, setting.ForkSecondsPerOperation);
        Assert.Equal(1.5, setting.ConveyorSecondsPerSegment);
        Assert.Equal(4.0, setting.LiftSecondsPerLayer);
        Assert.Equal(0.2, setting.BatteryDrainPerCell);
        Assert.Equal(0.5, setting.ForkBatteryDrain);
        Assert.Equal(0.5, setting.ChargeRatePerSecond);
        Assert.Equal(90, setting.TargetChargeLevel);
        Assert.Equal(5, setting.StatusReportIntervalSeconds);
        Assert.Equal(0.01, setting.RandomFailureRate);
        Assert.Equal(0, setting.FailOnTaskNumber);
        Assert.Equal(60, setting.WaitTimeoutSeconds);
        Assert.Equal(1, setting.RerouteLimit);
        Assert.Equal(1.0, setting.StandbyBatteryDrainPerMinute);
    }

    [Fact]
    public void SimulationSetting_StandbyBatteryDrainPerMinute_ValidatesAndUpdates()
    {
        var disabled = new SimulationSetting(standbyBatteryDrainPerMinute: 0);
        Assert.Equal(0, disabled.StandbyBatteryDrainPerMinute);

        Assert.Throws<DomainException>(() => new SimulationSetting(standbyBatteryDrainPerMinute: -0.1));
        Assert.Throws<DomainException>(() => new SimulationSetting(standbyBatteryDrainPerMinute: double.NaN));
        Assert.Throws<DomainException>(() => new SimulationSetting(standbyBatteryDrainPerMinute: double.PositiveInfinity));

        var setting = new SimulationSetting();
        setting.Update(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1, true, 2.5);
        Assert.Equal(2.5, setting.StandbyBatteryDrainPerMinute);

        setting.Update(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1, true, 0);
        Assert.Equal(0, setting.StandbyBatteryDrainPerMinute);

        Assert.Throws<DomainException>(() =>
            setting.Update(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1, true, -1));
    }

    [Fact]
    public void SimulationSetting_RejectsNonPositiveDurations()
    {
        Assert.Throws<DomainException>(() =>
            new SimulationSetting(travelSecondsPerCell: 0));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(liftSecondsPerLayer: -1));
    }

    [Fact]
    public void SimulationSetting_RejectsInvalidRatesAndThresholds()
    {
        Assert.Throws<DomainException>(() =>
            new SimulationSetting(randomFailureRate: 1.5));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(targetChargeLevel: 101));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(waitTimeoutSeconds: 0));
    }

    [Fact]
    public void LayoutVersion_ValidatesArguments()
    {
        Assert.Throws<DomainException>(() => new LayoutVersion(1, 0, "{}"));
        Assert.Throws<DomainException>(() => new LayoutVersion(1, 1, ""));

        var version = new LayoutVersion(1, 2, """{"version":2}""");

        Assert.Equal(2, version.VersionNumber);
        Assert.NotEqual(default, version.PublishedAt);
    }

    [Fact]
    public void ChargingPolicy_DeviceOverride_ValidatesDeviceId()
    {
        Assert.Throws<DomainException>(() => new ChargingPolicy(deviceId: "   "));

        var policy = new ChargingPolicy(deviceId: "SHUTTLE-01");

        Assert.Equal("SHUTTLE-01", policy.DeviceId);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ChargingPolicy_NonFiniteThreshold_Throws(double value)
    {
        Assert.Throws<DomainException>(() => new ChargingPolicy(lowBatteryThreshold: value));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void SimulationSetting_NonFiniteValue_Throws(double value)
    {
        Assert.Throws<DomainException>(() => new SimulationSetting(travelSecondsPerCell: value));
    }

    [Fact]
    public void SimulationSetting_AutoConfirmOutboundPickup_DefaultsTrueAndCanUpdate()
    {
        var defaultSetting = new SimulationSetting();
        Assert.True(defaultSetting.AutoConfirmOutboundPickup);

        var manualSetting = new SimulationSetting(autoConfirmOutboundPickup: false);
        Assert.False(manualSetting.AutoConfirmOutboundPickup);

        defaultSetting.Update(
            1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1,
            autoConfirmOutboundPickup: false);
        Assert.False(defaultSetting.AutoConfirmOutboundPickup);

        // 旧调用签名不传第 14 个参数时默认保持 true
        defaultSetting.Update(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1);
        Assert.True(defaultSetting.AutoConfirmOutboundPickup);
    }

    [Fact]
    public void GridCell_SupportsConveyorKind()
    {
        var cell = new GridCell(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.South);

        Assert.Equal(GridCellKind.Conveyor, cell.Kind);
    }
}
