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
})
