using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wms.Tests;

/// <summary>WMS 布局校验器单测：覆盖第一层边界输送线、单层多充电桩与跨层/单层可达性规则。</summary>
public sealed class WmsLayoutValidatorTests
{
    /// <summary>构造 3×4×N 标准合法布局草稿：第 1 层 (3,1) 为边界输送线格，其余与双提升机布局一致。</summary>
    private static LayoutDraft CreateValidBoundaryConveyorDraft(
        int layers = 2,
        bool includeLifts = true)
    {
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= layers; layer++)
        {
            cells.Add(new LayoutCellDraft(
                layer, 1, 1,
                includeLifts ? GridCellKind.HoistAccess : GridCellKind.Aisle,
                GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(
                layer, 1, 4,
                includeLifts ? GridCellKind.HoistAccess : GridCellKind.Aisle,
                GridDirection.South | GridDirection.West));

            cells.Add(new LayoutCellDraft(layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new LayoutCellDraft(
                layer, 3, 1,
                layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle,
                GridDirection.North | GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.West));
        }

        var devices = new List<LayoutDeviceDraft>
        {
            new("SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
            new("CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1, null),
        };
        if (includeLifts)
        {
            devices.Add(new("LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1, null));
            devices.Add(new("LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1, null));
        }

        return new LayoutDraft("测试主仓", 3, 4, layers, cells, devices);
    }

    [Fact]
    public void Validate_MultipleChargingStationsPerLayer_AutoGeneratesCoordinateCodes()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        var idx12 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 2);
        var idx13 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 3);
        var idx14 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 4);
        cells[idx12] = cells[idx12] with { Kind = GridCellKind.ChargingStation };
        cells[idx13] = cells[idx13] with { Kind = GridCellKind.Aisle };
        cells[idx14] = cells[idx14] with { Kind = GridCellKind.ChargingStation };

        var validated = WmsLayoutValidator.Validate(draft with { Cells = cells });

        Assert.Equal(2, validated.ChargingStations.Count);
        Assert.Equal("CHG-L1-R1-C2", validated.ChargingStations[0].Code);
        Assert.Equal("CHG-L1-R1-C4", validated.ChargingStations[1].Code);
    }

    [Fact]
    public void Validate_MultipleChargingStationsPerLayer_PreservesExplicitCodesAndSortsByCoord()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        var idx12 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 2);
        cells[idx12] = cells[idx12] with { Kind = GridCellKind.ChargingStation };

        var stations = new List<LayoutChargingStationDraft>
        {
            new("CUSTOM-RIGHT", 1, 1, 3),
            new("CUSTOM-LEFT", 1, 1, 2),
        };

        var validated = WmsLayoutValidator.Validate(draft with { Cells = cells, ChargingStations = stations });

        Assert.Equal(2, validated.ChargingStations.Count);
        Assert.Equal("CUSTOM-LEFT", validated.ChargingStations[0].Code);
        Assert.Equal("CUSTOM-RIGHT", validated.ChargingStations[1].Code);
    }

    [Fact]
    public void Validate_ZeroChargingStationsOnLayer_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        var idx13 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 3);
        cells[idx13] = cells[idx13] with { Kind = GridCellKind.Aisle };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("充电桩", ex.Message);
    }

    [Fact]
    public void Validate_ConveyorCellNotOnLayer1_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 2, includeLifts: true);
        var cells = draft.Cells.ToList();
        var idxL2 = cells.FindIndex(c => c.Layer == 2 && c.Row == 3 && c.Column == 1);
        cells[idxL2] = cells[idxL2] with { Kind = GridCellKind.Conveyor };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("第一层", ex.Message);
    }

    [Fact]
    public void Validate_ConveyorCellInInterior_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        // (1, 2, 2) 位于 3×4 网格内部非边界位置
        var idx22 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 2);
        cells[idx22] = cells[idx22] with { Kind = GridCellKind.Conveyor };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("边界", ex.Message);
    }

    [Fact]
    public void Validate_ConveyorCellWithNoConnectivity_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        var idx31 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 1);
        cells[idx31] = cells[idx31] with { Connectivity = GridDirection.None };
        var idx21 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 1);
        cells[idx21] = cells[idx21] with { Connectivity = cells[idx21].Connectivity & ~GridDirection.South };
        var idx32 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 2);
        cells[idx32] = cells[idx32] with { Connectivity = cells[idx32].Connectivity & ~GridDirection.West };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("特殊格", ex.Message);
    }

    [Fact]
    public void Validate_ConveyorDeviceNotOnLayer1_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 2, includeLifts: true);
        var devices = draft.Devices
            .Select(d => d.DeviceId == "CONVEYOR-01" ? d with { Layer = 2 } : d)
            .ToList();

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = devices }));
        Assert.Contains("第一层", ex.Message);
    }

    [Fact]
    public void Validate_ConveyorDeviceOnNonConveyorCell_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 2, includeLifts: true);
        // 把 CONVEYOR-01 放在 (1,1,1) HoistAccess 格上而非 Conveyor 格上
        var devices = draft.Devices
            .Select(d => d.DeviceId == "CONVEYOR-01" ? d with { Row = 1, Column = 1, Layer = 1 } : d)
            .ToList();

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = devices }));
        Assert.Contains("输送线", ex.Message);
    }

    [Fact]
    public void Validate_OrphanConveyorCellWithoutDevice_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var devices = draft.Devices.Where(d => d.Kind != DeviceKind.Conveyor).ToList();

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = devices }));
        Assert.Contains("输送线", ex.Message);
    }

    [Fact]
    public void Validate_DuplicateConveyorDeviceAtSameCoord_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var devices = new List<LayoutDeviceDraft>(draft.Devices)
        {
            new("CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 1, 1, null),
        };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = devices }));
        Assert.Contains("输送线", ex.Message);
    }

    [Fact]
    public void Validate_SingleLayerWithoutLift_WithBoundaryConveyor_Succeeds()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);

        var validated = WmsLayoutValidator.Validate(draft);

        Assert.Equal(1, validated.NormalizedDraft.Layers);
        Assert.Single(validated.Devices, d => d.Kind == DeviceKind.Conveyor);
    }

    [Fact]
    public void Validate_SingleLayerWithoutLift_WithIsolatedLocation_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 1, includeLifts: false);
        var cells = draft.Cells.ToList();
        var idx24 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 4);
        cells[idx24] = cells[idx24] with { Connectivity = GridDirection.None };
        var idx14 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 4);
        cells[idx14] = cells[idx14] with { Connectivity = GridDirection.West };
        var idx23 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 3);
        cells[idx23] = cells[idx23] with { Connectivity = GridDirection.North | GridDirection.South | GridDirection.West };
        var idx34 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 4);
        cells[idx34] = cells[idx34] with { Connectivity = GridDirection.West };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("不可达", ex.Message);
    }

    [Fact]
    public void Validate_MultiLayerWithConveyor_DisconnectedFromLift_ThrowsDomainException()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 2, includeLifts: true);
        var cells = draft.Cells.ToList();
        var devices = draft.Devices.Where(d => d.DeviceId != "LIFT-02").ToList();
        for (var layer = 1; layer <= 2; layer++)
        {
            var idx14 = cells.FindIndex(c => c.Layer == layer && c.Row == 1 && c.Column == 4);
            cells[idx14] = cells[idx14] with { Kind = GridCellKind.Aisle };
        }

        // 第 1 层不设库位（改为巷道），仅第 2 层有库位且连通第 2 层井道口；
        // 同时断开第 1 层 Row 1 与 Row 2 之间全部南北连接，使第 1 层输送线 (3,1) 无法到达第 1 层井道口 (1,1)
        for (var col = 1; col <= 4; col++)
        {
            var r1 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == col);
            cells[r1] = cells[r1] with { Connectivity = cells[r1].Connectivity & ~GridDirection.South };
            var r2 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == col);
            cells[r2] = cells[r2] with
            {
                Kind = GridCellKind.Aisle,
                Connectivity = cells[r2].Connectivity & ~GridDirection.North,
            };
        }

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells, Devices = devices }));
        Assert.Contains("不可达", ex.Message);
        Assert.Contains("L2-", ex.Message);
    }

    [Fact]
    public void Validate_LegacyLayoutWithoutConveyor_FallsBackToHoistAccessReachability()
    {
        var draft = CreateValidBoundaryConveyorDraft(layers: 2, includeLifts: true);
        var cells = draft.Cells
            .Select(c => c.Kind == GridCellKind.Conveyor ? c with { Kind = GridCellKind.Aisle } : c)
            .ToList();
        var devices = draft.Devices.Where(d => d.Kind != DeviceKind.Conveyor).ToList();

        var validated = WmsLayoutValidator.Validate(draft with { Cells = cells, Devices = devices });

        Assert.Equal(2, validated.NormalizedDraft.Layers);
    }

    [Fact]
    public void Validate_LocationOnlyReachableByTraversingHoistAccessOnSameLayer_ThrowsDomainException()
    {
        // 2×3×2 布局：第 1 层 Conveyor 在 (1,1)，HoistAccess 在 (1,2)，Location 在 (1,3)
        // Row 2 的 (2,2) 与 (2,3) 断开，使第 1 层库位 (1,3) 只能通过同层横穿 (1,2) HoistAccess 到达
        var cells = new List<LayoutCellDraft>
        {
            // Layer 1
            new(1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(1, 1, 2, GridCellKind.HoistAccess, GridDirection.West | GridDirection.East),
            new(1, 1, 3, GridCellKind.Location, GridDirection.West | GridDirection.South),
            new(1, 2, 1, GridCellKind.ChargingStation, GridDirection.North | GridDirection.East),
            new(1, 2, 2, GridCellKind.Aisle, GridDirection.West),
            new(1, 2, 3, GridCellKind.Aisle, GridDirection.North),

            // Layer 2（全层通过非井道口连通，唯一问题是第 1 层 (1,3) 需同层借道 (1,2)）
            new(2, 1, 1, GridCellKind.Aisle, GridDirection.East | GridDirection.South),
            new(2, 1, 2, GridCellKind.HoistAccess, GridDirection.West | GridDirection.East),
            new(2, 1, 3, GridCellKind.Location, GridDirection.West | GridDirection.South),
            new(2, 2, 1, GridCellKind.ChargingStation, GridDirection.North | GridDirection.East),
            new(2, 2, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(2, 2, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
        };

        var draft = new LayoutDraft(
            WarehouseName: "禁同层借道井道仓",
            Rows: 2,
            Columns: 3,
            Layers: 2,
            Cells: cells,
            ChargingStations:
            [
                new LayoutChargingStationDraft("CHG-L1", 1, 2, 1),
                new LayoutChargingStationDraft("CHG-L2", 2, 2, 1),
            ],
            Buffers: [],
            Devices:
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 100),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, 5301, 1, 2, 1, null),
            ]);

        var ex = Assert.Throws<DomainException>(() => WmsLayoutValidator.Validate(draft));
        Assert.Contains("不可达", ex.Message);
        Assert.Contains("L1-R1-C3", ex.Message);
    }

    [Fact]
    public void Validate_HoistAccessWithoutNonHoistNeighbor_ThrowsDomainException()
    {
        // (1,1) 与 (1,2) 均为 HoistAccess，且 (1,1) 仅向东连到 (1,2)（无任何非 HoistAccess 邻格）
        var cells = new List<LayoutCellDraft>
        {
            new(1, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
            new(1, 1, 2, GridCellKind.HoistAccess, GridDirection.West | GridDirection.South),
            new(1, 1, 3, GridCellKind.ChargingStation, GridDirection.South),
            new(1, 2, 1, GridCellKind.Conveyor, GridDirection.East),
            new(1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(1, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.West),
        };

        var draft = new LayoutDraft(
            WarehouseName: "无外侧邻格井道仓",
            Rows: 2,
            Columns: 3,
            Layers: 1,
            Cells: cells,
            ChargingStations: [new LayoutChargingStationDraft("CHG-L1", 1, 1, 3)],
            Buffers: [],
            Devices:
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 2, 1, 100),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, 5201, 2, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-02", DeviceKind.Lift, 5302, 1, 2, 1, null),
            ]);

        var ex = Assert.Throws<DomainException>(() => WmsLayoutValidator.Validate(draft));
        Assert.Contains("非井道口邻格", ex.Message);
        Assert.Contains("L1-R1-C1", ex.Message);
    }
}
