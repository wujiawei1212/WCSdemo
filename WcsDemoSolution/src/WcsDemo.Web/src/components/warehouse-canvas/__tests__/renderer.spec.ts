import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type Konva from 'konva'
import { WarehouseKonvaRenderer } from '@/components/warehouse-canvas/renderer'
import { CELL_SIZE, cellRect } from '@/components/warehouse-canvas/geometry'
import type { CanvasRenderState } from '@/components/warehouse-canvas/types'
import { GRID_DIR } from '@/utils/connectivityCodec'

function createCanvas2dStub(canvas: HTMLCanvasElement): CanvasRenderingContext2D {
  const noop = () => undefined
  const target: Record<string, unknown> = {
    canvas,
    measureText: (text: string) => ({ width: text.length * 6 }),
    getImageData: (_x: number, _y: number, w: number, h: number) => ({
      data: new Uint8ClampedArray(Math.max(1, w * h * 4)),
    }),
    createLinearGradient: () => ({ addColorStop: noop }),
    createRadialGradient: () => ({ addColorStop: noop }),
    createPattern: () => ({}),
  }

  return new Proxy(target, {
    get(obj, prop) {
      if (prop in obj) return obj[prop as string]
      return noop
    },
    set(obj, prop, value) {
      obj[prop as string] = value
      return true
    },
  }) as unknown as CanvasRenderingContext2D
}

function createBaseState(overrides: Partial<CanvasRenderState> = {}): CanvasRenderState {
  return {
    mode: 'editor',
    rows: 3,
    columns: 4,
    layer: 1,
    cells: [
      { layer: 1, row: 1, column: 1, kind: 'Aisle', connectivity: GRID_DIR.East | GRID_DIR.South },
      { layer: 1, row: 1, column: 2, kind: 'Location', connectivity: GRID_DIR.West },
      { layer: 1, row: 2, column: 1, kind: 'ChargingStation', connectivity: GRID_DIR.North },
    ],
    devices: [
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 9001,
        row: 1,
        column: 1,
        layer: 1,
        initialBattery: 85,
      },
    ],
    tool: 'select',
    selectedCell: null,
    selectedDeviceId: null,
    invalidCellKeys: new Set<string>(),
    readOnly: false,
    fillPreviewRect: null,
    ...overrides,
  }
}

describe('WarehouseKonvaRenderer', () => {
  let host: HTMLDivElement

  beforeEach(() => {
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(function (
      this: HTMLCanvasElement,
      type: string,
    ) {
      if (type === '2d') {
        return createCanvas2dStub(this)
      }
      return null
    } as unknown as typeof HTMLCanvasElement.prototype.getContext)

    host = document.createElement('div')
    document.body.appendChild(host)
  })

  afterEach(() => {
    host.remove()
    vi.restoreAllMocks()
  })

  it('仅在 select、monitor 或只读模式下启用 deviceLayer 拾取', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    const stage = renderer.getStage()
    const deviceLayer = stage.getLayers()[2]

    renderer.render(createBaseState({ mode: 'editor', tool: 'select', readOnly: false }))
    expect(deviceLayer.listening()).toBe(true)

    renderer.render(createBaseState({ mode: 'editor', tool: 'paint-location', readOnly: false }))
    expect(deviceLayer.listening()).toBe(false)

    renderer.render(createBaseState({ mode: 'monitor', tool: 'paint-location', readOnly: false }))
    expect(deviceLayer.listening()).toBe(true)

    // 监控模式也应启用拾取，paint-location 禁用
    renderer.render(createBaseState({ mode: 'editor', tool: 'paint-location', readOnly: true }))
    expect(deviceLayer.listening()).toBe(true)

    renderer.destroy()
  })

  it('hasDeviceAt 依据 deviceLayer 拾取状态与交集命中返回结果', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    const stage = renderer.getStage()
    vi.spyOn(stage.container(), 'getBoundingClientRect').mockReturnValue({
      left: 10,
      top: 20,
      width: 800,
      height: 600,
      right: 810,
      bottom: 620,
      x: 10,
      y: 20,
      toJSON: () => ({}),
    })
    const deviceLayer = stage.getLayers()[2]
    const intersectionSpy = vi
      .spyOn(deviceLayer, 'getIntersection')
      .mockReturnValue({} as unknown as Konva.Shape)

    renderer.render(createBaseState({ mode: 'editor', tool: 'select' }))
    expect(renderer.hasDeviceAt(110, 120)).toBe(true)
    expect(intersectionSpy).toHaveBeenCalledWith({ x: 100, y: 100 })

    // 非 select 编辑工具下 deviceLayer.listening() 为 false，直接返回 false
    renderer.render(createBaseState({ mode: 'editor', tool: 'paint-aisle' }))
    expect(renderer.hasDeviceAt(110, 120)).toBe(false)

    renderer.destroy()
  })

  it('设备 mousedown 阻止向宿主容器冒泡，click 触发 onSelectDevice', () => {
    const onSelectDevice = vi.fn()
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice,
      onMoveDevice: vi.fn(),
    })
    renderer.render(createBaseState({ mode: 'editor', tool: 'select' }))

    const hostMouseDown = vi.fn()
    host.addEventListener('mousedown', hostMouseDown)

    const deviceLayer = renderer.getStage().getLayers()[2]
    const deviceGroup = deviceLayer.getChildren()[0] as Konva.Group

    const nativeDown = new MouseEvent('mousedown', { bubbles: true, cancelable: true })
    const stopPropagationSpy = vi.spyOn(nativeDown, 'stopPropagation')

    deviceGroup.fire('mousedown', { evt: nativeDown })
    expect(stopPropagationSpy).toHaveBeenCalledTimes(1)

    const nativeClick = new MouseEvent('click', { bubbles: true, cancelable: true })
    deviceGroup.fire('click', { evt: nativeClick })
    expect(onSelectDevice).toHaveBeenCalledWith('SHUTTLE-01')

    renderer.destroy()
  })

  it('monitor 模式下设备 mousedown 不阻断冒泡以允许从设备节点起手拖拽平移', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    renderer.render(createBaseState({ mode: 'monitor' }))

    const deviceLayer = renderer.getStage().getLayers()[2]
    const deviceGroup = deviceLayer.getChildren()[0] as Konva.Group

    const nativeDown = new MouseEvent('mousedown', { bubbles: true, cancelable: true })
    const stopPropagationSpy = vi.spyOn(nativeDown, 'stopPropagation')
    const konvaEvt = { evt: nativeDown, cancelBubble: false }

    deviceGroup.fire('mousedown', konvaEvt)
    expect(stopPropagationSpy).not.toHaveBeenCalled()
    expect(konvaEvt.cancelBubble).toBe(false)

    renderer.destroy()
  })

  it('设备 click 仅阻止 Konva 内部冒泡而不阻止原生 mouseup 冒泡，避免中断画布平移收尾', () => {
    const onSelectDevice = vi.fn()
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice,
      onMoveDevice: vi.fn(),
    })
    renderer.render(createBaseState({ mode: 'monitor' }))

    const deviceLayer = renderer.getStage().getLayers()[2]
    const deviceGroup = deviceLayer.getChildren()[0] as Konva.Group

    // Konva 在原生 DOM mouseup 处理器内合成并派发 click，evt.evt 即原生 mouseup 事件
    const nativeMouseUp = new MouseEvent('mouseup', { bubbles: true, cancelable: true })
    const stopPropagationSpy = vi.spyOn(nativeMouseUp, 'stopPropagation')
    const konvaEvt = { evt: nativeMouseUp, cancelBubble: false }

    deviceGroup.fire('click', konvaEvt)
    expect(konvaEvt.cancelBubble).toBe(true)
    expect(stopPropagationSpy).not.toHaveBeenCalled()
    expect(onSelectDevice).toHaveBeenCalledWith('SHUTTLE-01')

    renderer.destroy()
  })

  it('shouldSuppressClick 返回 true 时阻止设备 click 触发 onSelectDevice', () => {
    const onSelectDevice = vi.fn()
    let suppress = true
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice,
      onMoveDevice: vi.fn(),
      shouldSuppressClick: () => suppress,
    })
    renderer.render(createBaseState({ mode: 'monitor' }))

    const deviceLayer = renderer.getStage().getLayers()[2]
    const deviceGroup = deviceLayer.getChildren()[0] as Konva.Group

    const suppressedClick = new MouseEvent('click', { bubbles: true, cancelable: true })
    deviceGroup.fire('click', { evt: suppressedClick })
    expect(onSelectDevice).not.toHaveBeenCalled()

    suppress = false
    const allowedClick = new MouseEvent('click', { bubbles: true, cancelable: true })
    deviceGroup.fire('click', { evt: allowedClick })
    expect(onSelectDevice).toHaveBeenCalledWith('SHUTTLE-01')

    renderer.destroy()
  })

  it('拖拽设备到其他格触发 onMoveDevice；同格或越界拖拽不触发并回弹到格子中心', () => {
    const onMoveDevice = vi.fn()
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice,
    })
    renderer.render(createBaseState({ mode: 'editor', tool: 'select' }))

    const deviceLayer = renderer.getStage().getLayers()[2]
    const getGroup = () => deviceLayer.getChildren()[0] as Konva.Group
    const r1c1 = cellRect(1, 1)
    const center11 = { x: r1c1.x + CELL_SIZE / 2, y: r1c1.y + CELL_SIZE / 2 }

    // 1. 同格轻微偏移后松手：不应调用 onMoveDevice，且位置回弹到 (1,1) 中心
    let group = getGroup()
    group.position({ x: center11.x + 8, y: center11.y + 8 })
    group.fire('dragend', {})
    expect(onMoveDevice).not.toHaveBeenCalled()
    group = getGroup()
    expect(group.x()).toBe(center11.x)
    expect(group.y()).toBe(center11.y)

    // 2. 越界拖拽：不应调用 onMoveDevice，且位置回弹到 (1,1) 中心
    group.position({ x: 2, y: 2 })
    group.fire('dragend', {})
    expect(onMoveDevice).not.toHaveBeenCalled()
    group = getGroup()
    expect(group.x()).toBe(center11.x)
    expect(group.y()).toBe(center11.y)

    // 3. 拖拽到 (1,2)：应调用 onMoveDevice('SHUTTLE-01', 1, 2)
    const r1c2 = cellRect(1, 2)
    group.position({ x: r1c2.x + CELL_SIZE / 2, y: r1c2.y + CELL_SIZE / 2 })
    group.fire('dragend', {})
    expect(onMoveDevice).toHaveBeenCalledWith('SHUTTLE-01', 1, 2)

    renderer.destroy()
  })

  it('监控模式渲染 inHoist 轿厢标记、载货方块、电量弧线、库位叠加与预约调试框', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })

    renderer.render(
      createBaseState({
        mode: 'monitor',
        liveDevices: [
          {
            deviceId: 'SHUTTLE-01',
            kind: 'Shuttle',
            state: 'Busy',
            row: 1,
            column: 1,
            layer: 1,
            batteryLevel: 65,
            isLoaded: true,
            inHoist: true,
            hoistId: 'LIFT-01',
          },
        ],
        locationOverlays: [
          { row: 1, column: 2, status: 'Occupied', containerBarcode: 'BOX-001' },
        ],
        reservations: [
          { row: 1, column: 1, deviceId: 'SHUTTLE-01', kind: 'Physical' },
          { row: 2, column: 1, deviceId: 'SHUTTLE-01', kind: 'Window' },
        ],
        showReservations: true,
      }),
    )

    const stage = renderer.getStage()
    const overlayLayer = stage.getLayers()[1]
    const deviceLayer = stage.getLayers()[2]

    // 1 个库位占用色块 + 2 个预约框
    expect(overlayLayer.getChildren().length).toBe(3)

    // 穿梭车组内含：inHoist 外虚线环 + 主圆 + 电量弧 + 载货方块 + in-hoist-badge + 编号文本
    const shuttleGroup = deviceLayer.getChildren()[0] as Konva.Group
    expect(shuttleGroup.findOne('.in-hoist-badge')).toBeDefined()
    expect(shuttleGroup.find('Arc').length).toBe(1)
    expect(shuttleGroup.find('Rect').length).toBeGreaterThanOrEqual(1)
    expect(shuttleGroup.find('Circle').length).toBe(2)

    renderer.destroy()
  })

  it('renderGrid 仅绘制当前 layer 的网格单元（防御性过滤）', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    const state = createBaseState({
      layer: 1,
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'Aisle', connectivity: GRID_DIR.None },
        { layer: 2, row: 1, column: 2, kind: 'Location', connectivity: GRID_DIR.None },
      ],
    })
    renderer.render(state)
    const gridLayer = renderer.getStage().getLayers()[0]
    const texts = gridLayer
      .find('Text')
      .map((n) => (n as Konva.Text).text())
    expect(texts).toContain('1-1')
    expect(texts).not.toContain('1-2')
    renderer.destroy()
  })

  it('监控模式渲染告警光圈、充电光圈、提升机当前层徽标、缓冲位暂存数与 Exclusive 预约框', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    renderer.render(
      createBaseState({
        mode: 'monitor',
        layer: 2,
        cells: [
          { layer: 2, row: 1, column: 1, kind: 'Buffer', connectivity: GRID_DIR.East },
          { layer: 2, row: 1, column: 2, kind: 'HoistAccess', connectivity: GRID_DIR.West },
        ],
        locationOverlays: [{ row: 1, column: 1, status: 'Occupied', bufferOccupiedCount: 1 }],
        reservations: [{ row: 1, column: 2, deviceId: 'LIFT-01', kind: 'Exclusive' }],
        showReservations: true,
        liveDevices: [
          {
            deviceId: 'SHUTTLE-01',
            kind: 'Shuttle',
            state: 'Busy',
            row: 1,
            column: 1,
            layer: 2,
            batteryLevel: 14,
            chargingState: 'NotCharging',
            isLoaded: true,
            inHoist: false,
            hoistId: null,
            isLowBattery: true,
            isWaitingAlert: true,
          },
          {
            deviceId: 'SHUTTLE-02',
            kind: 'Shuttle',
            state: 'Charging',
            row: 1,
            column: 2,
            layer: 2,
            batteryLevel: 50,
            chargingState: 'Charging',
            isLoaded: false,
            inHoist: false,
            hoistId: null,
          },
          {
            deviceId: 'LIFT-01',
            kind: 'Lift',
            state: 'Busy',
            row: 1,
            column: 2,
            layer: 2,
            batteryLevel: null,
            isLoaded: false,
            inHoist: false,
            hoistId: null,
            hoistLayer: 2,
          },
        ],
      }),
    )

    const overlayLayer = renderer.getStage().getLayers()[1]
    const deviceLayer = renderer.getStage().getLayers()[2]
    expect(overlayLayer.find('.buffer-badge').length).toBeGreaterThan(0)
    expect(deviceLayer.find('.alert-halo').length).toBeGreaterThan(0)
    expect(deviceLayer.find('.charging-halo').length).toBeGreaterThan(0)
    expect(deviceLayer.find('.lift-layer-badge').length).toBeGreaterThan(0)

    const exclusiveRect = overlayLayer
      .find('Rect')
      .find((n) => (n as Konva.Rect).stroke() === '#7c3aed') as Konva.Rect | undefined
    expect(exclusiveRect).toBeDefined()
    expect(exclusiveRect?.dash()).toEqual([3, 3])

    renderer.destroy()
  })

  it('监控模式设备同层位移触发平滑动画并在重绘与销毁时清理 Tween', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    const liveDevice = {
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle' as const,
      state: 'Busy' as const,
      row: 1,
      column: 1,
      layer: 1,
      batteryLevel: 80,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
    }
    renderer.render(createBaseState({ mode: 'monitor', layer: 1, liveDevices: [liveDevice] }))
    renderer.render(
      createBaseState({
        mode: 'monitor',
        layer: 1,
        liveDevices: [{ ...liveDevice, row: 1, column: 2 }],
      }),
    )

    const deviceLayer = renderer.getStage().getLayers()[2]
    const group = deviceLayer.getChildren()[0] as Konva.Group
    const r1c1 = cellRect(1, 1)
    expect(group.x()).toBe(r1c1.x + CELL_SIZE / 2)

    renderer.destroy()
  })

  it('监控模式渲染输送线载货琥珀色方块与待搬离橙色外框和角标', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })

    renderer.render(
      createBaseState({
        mode: 'monitor',
        layer: 1,
        cells: [
          { layer: 1, row: 1, column: 1, kind: 'Conveyor', connectivity: GRID_DIR.East },
          { layer: 1, row: 2, column: 1, kind: 'Conveyor', connectivity: GRID_DIR.East },
        ],
        liveDevices: [
          {
            deviceId: 'CONVEYOR-01',
            kind: 'Conveyor',
            state: 'Idle',
            row: 1,
            column: 1,
            layer: 1,
            batteryLevel: null,
            isLoaded: true,
            inHoist: false,
            hoistId: null,
            waitingPickup: true,
          },
          {
            deviceId: 'CONVEYOR-02',
            kind: 'Conveyor',
            state: 'Idle',
            row: 2,
            column: 1,
            layer: 1,
            batteryLevel: null,
            isLoaded: false,
            inHoist: false,
            hoistId: null,
            waitingPickup: false,
          },
        ],
      }),
    )

    const deviceLayer = renderer.getStage().getLayers()[2]
    const conv1Group = deviceLayer.getChildren()[0] as Konva.Group
    const conv2Group = deviceLayer.getChildren()[1] as Konva.Group

    const cargo = conv1Group.findOne('.conveyor-cargo') as Konva.Rect | undefined
    expect(cargo).toBeDefined()
    expect(cargo?.fill()).toBe('#f59e0b')
    expect(cargo?.stroke()).toBe('#92400e')

    const ring = conv1Group.findOne('.waiting-pickup-ring') as Konva.Rect | undefined
    expect(ring).toBeDefined()
    expect(ring?.stroke()).toBe('#ea580c')

    const badge = conv1Group.findOne('.waiting-pickup-badge') as Konva.Group | undefined
    expect(badge).toBeDefined()
    const badgeTexts = badge?.find('Text').map((n) => (n as Konva.Text).text()) ?? []
    expect(badgeTexts).toContain('待搬')

    // 空闲无货的输送线不渲染货物块与待搬离标识
    expect(conv2Group.findOne('.conveyor-cargo')).toBeUndefined()
    expect(conv2Group.findOne('.waiting-pickup-ring')).toBeUndefined()
    expect(conv2Group.findOne('.waiting-pickup-badge')).toBeUndefined()

    renderer.destroy()
  })
})
