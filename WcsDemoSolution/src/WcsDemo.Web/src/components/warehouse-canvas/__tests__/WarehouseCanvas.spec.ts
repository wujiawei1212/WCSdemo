import { describe, it, expect, vi } from 'vitest'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { WarehouseKonvaRenderer } from '@/components/warehouse-canvas/renderer'
import { cellRect, computeFitViewport } from '@/components/warehouse-canvas/geometry'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { GRID_DIR } from '@/utils/connectivityCodec'

function worldToClient(
  worldX: number,
  worldY: number,
  rows: number,
  columns: number,
  width = 800,
  height = 540,
) {
  const vp = computeFitViewport(width, height, rows, columns)
  return {
    clientX: vp.offsetX + worldX * vp.scale,
    clientY: vp.offsetY + worldY * vp.scale,
  }
}

describe('WarehouseCanvas 组件', () => {
  it('正常挂载并渲染图例与缩放工具栏', () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
        tool: 'select',
        selectedCell: null,
        selectedDeviceId: null,
        invalidCellKeys: new Set<string>(),
      },
      global: { plugins: [ElementPlus] },
    })

    expect(wrapper.text()).toContain('库位')
    expect(wrapper.text()).toContain('过道')
    expect(wrapper.text()).toContain('充电桩')
    expect(wrapper.text()).toContain('缓冲位')
    expect(wrapper.text()).toContain('井道口')
    expect(wrapper.get('[data-testid="zoom-percent"]').text()).toContain('%')
  })

  it('缩放按钮可调整缩放比例并在点击适应后复位', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
      },
      global: { plugins: [ElementPlus] },
    })

    await nextTick()
    const initialZoom = wrapper.get('[data-testid="zoom-percent"]').text()
    expect(initialZoom).toBe('135%')
    const buttons = wrapper.findAll('.canvas-zoom-bar button')
    // buttons: [-, zoom-percent, +, 适应]
    await buttons[2].trigger('click')
    expect(wrapper.get('[data-testid="zoom-percent"]').text()).not.toBe(initialZoom)
    await buttons[3].trigger('click')
    expect(wrapper.get('[data-testid="zoom-percent"]').text()).toBe(initialZoom)
  })

  it('编辑模式下支持涂刷、擦除、框选填充、边联通切换与设备拖放事件', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
        tool: 'paint-aisle',
      },
      global: { plugins: [ElementPlus] },
    })

    const stage = wrapper.get('.canvas-stage')
    vi.spyOn(stage.element, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      width: 800,
      height: 540,
      right: 800,
      bottom: 540,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    })

    const r1c1 = cellRect(1, 1)
    const c1 = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)
    await stage.trigger('mousedown', { button: 0, ...c1 })
    await stage.trigger('mouseup')
    expect(wrapper.emitted('paint-cell')?.[0]).toEqual([{ row: 1, column: 1, kind: 'Aisle' }])

    // 橡皮擦
    await wrapper.setProps({ tool: 'eraser' })
    await stage.trigger('mousedown', { button: 0, ...c1 })
    await stage.trigger('mouseup')
    expect(wrapper.emitted('erase-cell')?.[0]).toEqual([{ row: 1, column: 1 }])

    // 矩形框选填充
    await wrapper.setProps({ tool: 'fill-rect' })
    const r2c2 = cellRect(2, 2)
    const c2 = worldToClient(r2c2.x + r2c2.width / 2, r2c2.y + r2c2.height / 2, layout.rows, layout.columns)
    await stage.trigger('mousedown', { button: 0, ...c1 })
    await stage.trigger('mousemove', c2)
    await stage.trigger('mouseup')
    expect(wrapper.emitted('batch-fill')?.[0]).toEqual([{ r1: 1, c1: 1, r2: 2, c2: 2 }])

    // 边联通切换
    await wrapper.setProps({ tool: 'connect' })
    const edgePt = worldToClient(r1c1.x + r1c1.width - 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)
    await stage.trigger('mousedown', { button: 0, ...edgePt })
    await stage.trigger('mouseup')
    expect(wrapper.emitted('toggle-edge')?.[0]).toEqual([
      { row: 1, column: 1, direction: GRID_DIR.East },
    ])

    // 从设备面板拖放新设备
    await stage.trigger('drop', {
      ...c2,
      dataTransfer: {
        getData: (type: string) => (type === 'application/wcs-device-kind' ? 'Shuttle' : ''),
      },
    })
    expect(wrapper.emitted('drop-new-device')?.[0]).toEqual([
      { kind: 'Shuttle', row: 2, column: 2 },
    ])
  })

  it('监控模式仅派发 select-cell 而不触发编辑事件', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'monitor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
        tool: 'paint-location',
      },
      global: { plugins: [ElementPlus] },
    })

    const stage = wrapper.get('.canvas-stage')
    vi.spyOn(stage.element, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      width: 800,
      height: 540,
      right: 800,
      bottom: 540,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    })

    const r1c1 = cellRect(1, 1)
    const c1 = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)
    await stage.trigger('mousedown', { button: 0, ...c1 })
    await stage.trigger('mouseup')
    await stage.trigger('drop', {
      ...c1,
      dataTransfer: {
        getData: () => 'Shuttle',
      },
    })

    expect(wrapper.emitted('select-cell')?.[0]).toEqual([{ layer: 1, row: 1, column: 1 }])
    expect(wrapper.emitted('paint-cell')).toBeUndefined()
    expect(wrapper.emitted('drop-new-device')).toBeUndefined()
  })

  it('当渲染器命中交互设备时，handlePointerDown 不派发 select-cell 以避免中断拖拽', async () => {
    const getContextSpy = vi
      .spyOn(HTMLCanvasElement.prototype, 'getContext')
      .mockImplementation((() =>
        new Proxy(
          {
            measureText: () => ({ width: 10 }),
            getImageData: () => ({ data: new Uint8ClampedArray(4) }),
          },
          {
            get: (obj, prop) => (prop in obj ? obj[prop as keyof typeof obj] : () => undefined),
          },
        )) as unknown as typeof HTMLCanvasElement.prototype.getContext)
    const hasDeviceAtSpy = vi
      .spyOn(WarehouseKonvaRenderer.prototype, 'hasDeviceAt')
      .mockReturnValue(true)

    try {
      const layout = createStarterLayout()
      const wrapper = mount(WarehouseCanvas, {
        props: {
          mode: 'editor',
          rows: layout.rows,
          columns: layout.columns,
          layer: 1,
          cells: layout.cells.filter((c) => c.layer === 1),
          devices: layout.devices,
          tool: 'select',
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      const r1c1 = cellRect(1, 1)
      const c1 = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)
      await stage.trigger('mousedown', { button: 0, ...c1 })

      expect(hasDeviceAtSpy).toHaveBeenCalled()
      expect(wrapper.emitted('select-cell')).toBeUndefined()
    } finally {
      hasDeviceAtSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('handleDrop 忽略非法设备类型并仅接受 Shuttle/Conveyor/Lift 白名单', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
      },
      global: { plugins: [ElementPlus] },
    })

    const stage = wrapper.get('.canvas-stage')
    vi.spyOn(stage.element, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      width: 800,
      height: 540,
      right: 800,
      bottom: 540,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    })
    const r1c1 = cellRect(1, 1)
    const pt = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)

    await stage.trigger('drop', {
      ...pt,
      dataTransfer: { getData: () => 'InvalidKind' },
    })
    expect(wrapper.emitted('drop-new-device')).toBeUndefined()

    await stage.trigger('drop', {
      ...pt,
      dataTransfer: { getData: () => 'Shuttle' },
    })
    expect(wrapper.emitted('drop-new-device')?.[0]).toEqual([{ kind: 'Shuttle', row: 1, column: 1 }])
  })

  it('监控模式图例展示监控状态色块且切换 mode 时触发重绘', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
      },
      global: { plugins: [ElementPlus] },
    })

    expect(wrapper.text()).not.toContain('占用')
    expect(wrapper.text()).not.toContain('预约路径')

    await wrapper.setProps({ mode: 'monitor' })
    expect(wrapper.text()).toContain('占用')
    expect(wrapper.text()).toContain('锁定')
    expect(wrapper.text()).toContain('预留')
    expect(wrapper.text()).toContain('载货')
    expect(wrapper.text()).toContain('轿厢')
    expect(wrapper.text()).toContain('预约路径')
  })
})
