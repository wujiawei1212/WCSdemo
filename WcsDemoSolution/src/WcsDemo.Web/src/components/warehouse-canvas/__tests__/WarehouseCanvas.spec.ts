import { describe, it, expect, vi } from 'vitest'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import type Konva from 'konva'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { WarehouseKonvaRenderer } from '@/components/warehouse-canvas/renderer'
import {
  cellRect,
  computeFitViewport,
  zoomViewportAroundPoint,
} from '@/components/warehouse-canvas/geometry'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { GRID_DIR } from '@/utils/connectivityCodec'

function mockCanvas2dContext() {
  return vi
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
}

function mockStageRect(el: Element, width = 800, height = 540) {
  return vi.spyOn(el, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    width,
    height,
    right: width,
    bottom: height,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  })
}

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
    expect(wrapper.text()).toContain('输送线')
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

    // 输送线格画笔
    await wrapper.setProps({ tool: 'paint-conveyor' })
    await stage.trigger('mousedown', { button: 0, ...c1 })
    await stage.trigger('mouseup')
    expect(wrapper.emitted('paint-cell')?.[1]).toEqual([{ row: 1, column: 1, kind: 'Conveyor' }])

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

  it('监控模式左键拖拽超过阈值平移画布且不发射 select-cell，松手后清除 is-panning 且仅调用 setViewport', async () => {
    const getContextSpy = mockCanvas2dContext()
    const setViewportSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'setViewport')
    const renderSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'render')

    try {
      const layout = createStarterLayout()
      const wrapper = mount(WarehouseCanvas, {
        props: {
          mode: 'monitor',
          rows: layout.rows,
          columns: layout.columns,
          layer: 1,
          cells: layout.cells.filter((c) => c.layer === 1),
          devices: layout.devices,
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      mockStageRect(stage.element)
      const initialVp = computeFitViewport(800, 540, layout.rows, layout.columns)
      const initialRenderCount = renderSpy.mock.calls.length
      setViewportSpy.mockClear()

      await stage.trigger('mousedown', { button: 0, clientX: 200, clientY: 200 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 230, clientY: 220 }))
      await nextTick()

      expect(stage.classes()).toContain('is-panning')
      expect(setViewportSpy).toHaveBeenCalledWith({
        scale: initialVp.scale,
        offsetX: initialVp.offsetX + 30,
        offsetY: initialVp.offsetY + 20,
      })
      expect(renderSpy.mock.calls.length).toBe(initialRenderCount)

      window.dispatchEvent(new MouseEvent('mouseup', { clientX: 230, clientY: 220 }))
      await nextTick()

      expect(stage.classes()).not.toContain('is-panning')
      expect(wrapper.emitted('select-cell')).toBeUndefined()
      wrapper.unmount()
    } finally {
      renderSpy.mockRestore()
      setViewportSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('监控模式短距离左键点击发射 select-cell，从设备起手短点击不误发射且超阈值拖拽抑制设备点击', async () => {
    const getContextSpy = mockCanvas2dContext()
    const hasDeviceAtSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'hasDeviceAt')
    let capturedStage: ReturnType<WarehouseKonvaRenderer['getStage']> | null = null
    const originalRender = WarehouseKonvaRenderer.prototype.render
    const renderSpy = vi
      .spyOn(WarehouseKonvaRenderer.prototype, 'render')
      .mockImplementation(function (this: WarehouseKonvaRenderer, state) {
        capturedStage = this.getStage()
        return originalRender.call(this, state)
      })

    try {
      const layout = createStarterLayout()
      const wrapper = mount(WarehouseCanvas, {
        props: {
          mode: 'monitor',
          rows: layout.rows,
          columns: layout.columns,
          layer: 1,
          cells: layout.cells.filter((c) => c.layer === 1),
          devices: layout.devices,
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      mockStageRect(stage.element)

      // 短距离点击网格单元（位移 <= 阈值）发射 select-cell
      hasDeviceAtSpy.mockReturnValue(false)
      const r1c1 = cellRect(1, 1)
      const c1 = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)
      await stage.trigger('mousedown', { button: 0, ...c1 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: c1.clientX + 2, clientY: c1.clientY + 2 }))
      window.dispatchEvent(new MouseEvent('mouseup', { clientX: c1.clientX + 2, clientY: c1.clientY + 2 }))
      await nextTick()

      expect(wrapper.emitted('select-cell')?.[0]).toEqual([{ layer: 1, row: 1, column: 1 }])

      // 监控模式下从设备起手短点击：不误发射 select-cell，且设备 click 正常触发 select-device
      hasDeviceAtSpy.mockReturnValue(true)
      await stage.trigger('mousedown', { button: 0, ...c1 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: c1.clientX + 1, clientY: c1.clientY + 1 }))
      window.dispatchEvent(new MouseEvent('mouseup', { clientX: c1.clientX + 1, clientY: c1.clientY + 1 }))
      await nextTick()

      const deviceLayer = capturedStage!.getLayers()[2]
      const deviceGroup = deviceLayer.getChildren()[0]
      deviceGroup.fire('click', { cancelBubble: false, evt: { stopPropagation: () => undefined } })
      await nextTick()

      expect(wrapper.emitted('select-cell')?.length).toBe(1)
      expect(wrapper.emitted('select-device')?.length).toBe(1)

      // 监控模式下从设备起手超阈值拖拽：进入平移态，不发射 select-cell 且松手瞬间抑制设备 click
      await stage.trigger('mousedown', { button: 0, ...c1 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: c1.clientX + 24, clientY: c1.clientY }))
      await nextTick()
      expect(stage.classes()).toContain('is-panning')

      window.dispatchEvent(new MouseEvent('mouseup', { clientX: c1.clientX + 24, clientY: c1.clientY }))
      deviceGroup.fire('click', { cancelBubble: false, evt: { stopPropagation: () => undefined } })
      await nextTick()
      expect(stage.classes()).not.toContain('is-panning')
      expect(wrapper.emitted('select-cell')?.length).toBe(1)
      expect(wrapper.emitted('select-device')?.length).toBe(1)

      wrapper.unmount()
    } finally {
      renderSpy.mockRestore()
      hasDeviceAtSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('监控模式点击有设备的格子后松手移动鼠标不会进入拖拽状态或平移画布，拖拽设备格松手后也不粘滞', async () => {
    const getContextSpy = mockCanvas2dContext()
    const setViewportSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'setViewport')
    let capturedStage: ReturnType<WarehouseKonvaRenderer['getStage']> | null = null
    const originalRender = WarehouseKonvaRenderer.prototype.render
    const renderSpy = vi
      .spyOn(WarehouseKonvaRenderer.prototype, 'render')
      .mockImplementation(function (this: WarehouseKonvaRenderer, state) {
        capturedStage = this.getStage()
        return originalRender.call(this, state)
      })

    const attachHost = document.createElement('div')
    document.body.appendChild(attachHost)

    try {
      const layout = createStarterLayout()
      const wrapper = mount(WarehouseCanvas, {
        attachTo: attachHost,
        props: {
          mode: 'monitor',
          rows: layout.rows,
          columns: layout.columns,
          layer: 1,
          cells: layout.cells.filter((c) => c.layer === 1),
          devices: layout.devices,
        },
        global: { plugins: [ElementPlus] },
      })

      const stageEl = wrapper.get('.canvas-stage')
      mockStageRect(stageEl.element)
      const konvaContent = capturedStage!.content
      mockStageRect(konvaContent)

      const deviceLayer = capturedStage!.getLayers()[2]
      const deviceGroup = deviceLayer.getChildren()[0] as Konva.Group
      // 取设备组内可响应命中的主图形（Circle 或 Rect），模拟真实 Konva 命中与 _pointerup -> click 链路
      const hitShape = deviceGroup
        .getChildren()
        .find((node) => node.listening()) as Konva.Shape
      const intersectionSpy = vi
        .spyOn(deviceLayer, 'getIntersection')
        .mockReturnValue(hitShape)

      try {
        const initialVp = computeFitViewport(800, 540, layout.rows, layout.columns)
        const r1c1 = cellRect(1, 1)
        const devPt = worldToClient(
          r1c1.x + r1c1.width / 2,
          r1c1.y + r1c1.height / 2,
          layout.rows,
          layout.columns,
        )
        setViewportSpy.mockClear()

        // 1. 真实点击有设备的格子（在 Konva 内容容器上派发冒泡的 mousedown + mouseup）
        konvaContent.dispatchEvent(
          new MouseEvent('mousedown', {
            bubbles: true,
            cancelable: true,
            button: 0,
            clientX: devPt.clientX,
            clientY: devPt.clientY,
          }),
        )
        konvaContent.dispatchEvent(
          new MouseEvent('mouseup', {
            bubbles: true,
            cancelable: true,
            button: 0,
            clientX: devPt.clientX,
            clientY: devPt.clientY,
          }),
        )
        await nextTick()

        expect(wrapper.emitted('select-device')?.length).toBe(1)
        expect(wrapper.emitted('select-cell')).toBeUndefined()
        expect(stageEl.classes()).not.toContain('is-panning')

        // 松手后移动鼠标超过拖拽阈值：绝不能进入拖拽态或移动画布
        window.dispatchEvent(
          new MouseEvent('mousemove', {
            bubbles: true,
            clientX: devPt.clientX + 50,
            clientY: devPt.clientY + 35,
          }),
        )
        await nextTick()

        expect(stageEl.classes()).not.toContain('is-panning')
        expect(setViewportSpy).not.toHaveBeenCalled()

        // 2. 从有设备的格子起手真正拖拽平移，松手后（光标仍在同一设备上）退出拖拽态且不再粘滞
        konvaContent.dispatchEvent(
          new MouseEvent('mousedown', {
            bubbles: true,
            cancelable: true,
            button: 0,
            clientX: devPt.clientX,
            clientY: devPt.clientY,
          }),
        )
        window.dispatchEvent(
          new MouseEvent('mousemove', {
            bubbles: true,
            clientX: devPt.clientX + 30,
            clientY: devPt.clientY + 20,
          }),
        )
        await nextTick()

        expect(stageEl.classes()).toContain('is-panning')
        expect(setViewportSpy).toHaveBeenLastCalledWith({
          scale: initialVp.scale,
          offsetX: initialVp.offsetX + 30,
          offsetY: initialVp.offsetY + 20,
        })

        konvaContent.dispatchEvent(
          new MouseEvent('mouseup', {
            bubbles: true,
            cancelable: true,
            button: 0,
            clientX: devPt.clientX + 30,
            clientY: devPt.clientY + 20,
          }),
        )
        await nextTick()

        expect(stageEl.classes()).not.toContain('is-panning')
        expect(wrapper.emitted('select-device')?.length).toBe(1)

        setViewportSpy.mockClear()
        window.dispatchEvent(
          new MouseEvent('mousemove', {
            bubbles: true,
            clientX: devPt.clientX + 90,
            clientY: devPt.clientY + 60,
          }),
        )
        await nextTick()

        expect(stageEl.classes()).not.toContain('is-panning')
        expect(setViewportSpy).not.toHaveBeenCalled()
      } finally {
        intersectionSpy.mockRestore()
        wrapper.unmount()
      }
    } finally {
      attachHost.remove()
      renderSpy.mockRestore()
      setViewportSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('建模器 tool 为 pan 时展示 is-pan-ready 与拖拽提示，左键拖拽直接平移画布', async () => {
    const getContextSpy = mockCanvas2dContext()
    const setViewportSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'setViewport')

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
          tool: 'pan',
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      mockStageRect(stage.element)
      const initialVp = computeFitViewport(800, 540, layout.rows, layout.columns)
      setViewportSpy.mockClear()

      expect(stage.classes()).toContain('is-pan-ready')
      expect(wrapper.text()).toContain('拖拽可平移')

      await stage.trigger('mousedown', { button: 0, clientX: 120, clientY: 140 })
      expect(stage.classes()).toContain('is-panning')

      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 160, clientY: 125 }))
      await nextTick()

      expect(setViewportSpy).toHaveBeenCalledWith({
        scale: initialVp.scale,
        offsetX: initialVp.offsetX + 40,
        offsetY: initialVp.offsetY - 15,
      })

      window.dispatchEvent(new MouseEvent('mouseup', { clientX: 160, clientY: 125 }))
      await nextTick()
      expect(stage.classes()).not.toContain('is-panning')
      expect(wrapper.emitted('select-cell')).toBeUndefined()
      expect(wrapper.emitted('paint-cell')).toBeUndefined()

      wrapper.unmount()
    } finally {
      setViewportSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('按住 Space 键临时进入 is-pan-ready，松开或失焦恢复，聚焦输入框时不触发', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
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
    expect(stage.classes()).not.toContain('is-pan-ready')

    window.dispatchEvent(new KeyboardEvent('keydown', { code: 'Space', key: ' ', cancelable: true }))
    await nextTick()
    expect(stage.classes()).toContain('is-pan-ready')

    window.dispatchEvent(new KeyboardEvent('keyup', { code: 'Space', key: ' ' }))
    await nextTick()
    expect(stage.classes()).not.toContain('is-pan-ready')

    // 窗口失焦时重置 Space 抓手状态
    window.dispatchEvent(new KeyboardEvent('keydown', { code: 'Space', key: ' ', cancelable: true }))
    await nextTick()
    expect(stage.classes()).toContain('is-pan-ready')

    window.dispatchEvent(new Event('blur'))
    await nextTick()
    expect(stage.classes()).not.toContain('is-pan-ready')

    // 焦点位于输入框内时忽略 Space 快捷键
    const input = document.createElement('input')
    document.body.appendChild(input)
    try {
      input.focus()
      input.dispatchEvent(new KeyboardEvent('keydown', { code: 'Space', key: ' ', bubbles: true }))
      await nextTick()
      expect(stage.classes()).not.toContain('is-pan-ready')
    } finally {
      document.body.removeChild(input)
      wrapper.unmount()
    }
  })

  it('滚轮以光标位置为锚点缩放且仅调用 setViewport，拖拽期间卸载组件自动清理 window 监听', async () => {
    const getContextSpy = mockCanvas2dContext()
    const setViewportSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'setViewport')
    const renderSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'render')
    const removeListenerSpy = vi.spyOn(window, 'removeEventListener')

    try {
      const layout = createStarterLayout()
      const wrapper = mount(WarehouseCanvas, {
        props: {
          mode: 'monitor',
          rows: layout.rows,
          columns: layout.columns,
          layer: 1,
          cells: layout.cells.filter((c) => c.layer === 1),
          devices: layout.devices,
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      mockStageRect(stage.element)
      const initialVp = computeFitViewport(800, 540, layout.rows, layout.columns)
      const initialRenderCount = renderSpy.mock.calls.length
      setViewportSpy.mockClear()

      // 滚轮围绕 (200, 150) 放大 +0.1
      await stage.trigger('wheel', { deltaY: -100, clientX: 200, clientY: 150 })
      await nextTick()

      const expectedVp = zoomViewportAroundPoint(initialVp, initialVp.scale + 0.1, 200, 150)
      expect(wrapper.get('[data-testid="zoom-percent"]').text()).toBe('145%')
      expect(setViewportSpy).toHaveBeenCalledWith(expectedVp)
      expect(renderSpy.mock.calls.length).toBe(initialRenderCount)

      // 开始拖拽后直接卸载组件，验证 window 监听被清理
      await stage.trigger('mousedown', { button: 0, clientX: 200, clientY: 200 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 230, clientY: 220 }))
      await nextTick()

      setViewportSpy.mockClear()
      removeListenerSpy.mockClear()
      wrapper.unmount()

      const removedEvents = removeListenerSpy.mock.calls.map((c) => c[0])
      expect(removedEvents).toContain('mousemove')
      expect(removedEvents).toContain('mouseup')
      expect(removedEvents).toContain('keydown')
      expect(removedEvents).toContain('keyup')
      expect(removedEvents).toContain('blur')

      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 300, clientY: 300 }))
      expect(setViewportSpy).not.toHaveBeenCalled()
    } finally {
      removeListenerSpy.mockRestore()
      renderSpy.mockRestore()
      setViewportSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })

  it('绘制工具下支持 Space+拖拽、中键与 Alt+拖拽平移，缩放按钮围绕容器中心缩放', async () => {
    const getContextSpy = mockCanvas2dContext()
    const setViewportSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'setViewport')
    const renderSpy = vi.spyOn(WarehouseKonvaRenderer.prototype, 'render')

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
          tool: 'paint-location',
        },
        global: { plugins: [ElementPlus] },
      })

      const stage = wrapper.get('.canvas-stage')
      mockStageRect(stage.element, 800, 540)
      const initialVp = computeFitViewport(800, 540, layout.rows, layout.columns)
      const initialRenderCount = renderSpy.mock.calls.length
      setViewportSpy.mockClear()

      // Space + 左键拖拽平移，不触发涂刷
      window.dispatchEvent(new KeyboardEvent('keydown', { code: 'Space', key: ' ', cancelable: true }))
      await nextTick()
      await stage.trigger('mousedown', { button: 0, clientX: 100, clientY: 100 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 120, clientY: 110 }))
      window.dispatchEvent(new MouseEvent('mouseup', { clientX: 120, clientY: 110 }))
      window.dispatchEvent(new KeyboardEvent('keyup', { code: 'Space', key: ' ' }))
      await nextTick()

      expect(wrapper.emitted('paint-cell')).toBeUndefined()
      expect(setViewportSpy).toHaveBeenLastCalledWith({
        scale: initialVp.scale,
        offsetX: initialVp.offsetX + 20,
        offsetY: initialVp.offsetY + 10,
      })

      // 中键与 Alt+拖拽兼容
      await stage.trigger('mousedown', { button: 1, clientX: 100, clientY: 100 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 110, clientY: 105 }))
      window.dispatchEvent(new MouseEvent('mouseup', { clientX: 110, clientY: 105 }))
      await stage.trigger('mousedown', { button: 0, altKey: true, clientX: 100, clientY: 100 })
      window.dispatchEvent(new MouseEvent('mousemove', { clientX: 115, clientY: 100 }))
      window.dispatchEvent(new MouseEvent('mouseup', { clientX: 115, clientY: 100 }))
      await nextTick()

      const afterPanVp = {
        scale: initialVp.scale,
        offsetX: initialVp.offsetX + 45,
        offsetY: initialVp.offsetY + 15,
      }
      expect(setViewportSpy).toHaveBeenLastCalledWith(afterPanVp)

      // 工具栏 + 按钮围绕容器中心 (400, 270) 缩放且不触发全量 render
      const buttons = wrapper.findAll('.canvas-zoom-bar button')
      await buttons[2].trigger('click')
      await nextTick()

      expect(setViewportSpy).toHaveBeenLastCalledWith(
        zoomViewportAroundPoint(afterPanVp, afterPanVp.scale + 0.15, 400, 270),
      )
      expect(renderSpy.mock.calls.length).toBe(initialRenderCount)

      wrapper.unmount()
    } finally {
      renderSpy.mockRestore()
      setViewportSpy.mockRestore()
      getContextSpy.mockRestore()
    }
  })
})
