import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessageBox, ElNotification } from 'element-plus'
import InboundOrdersView from '@/views/InboundOrdersView.vue'
import OutboundOrdersView from '@/views/OutboundOrdersView.vue'
import MoveOrdersView from '@/views/MoveOrdersView.vue'
import { useAuthStore } from '@/stores/auth'
import * as ordersApi from '@/api/orders'
import * as itemsApi from '@/api/items'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'
import * as layoutsApi from '@/api/layouts'
import * as tasksApi from '@/api/tasks'

vi.mock('@/api/orders', () => ({
  listInboundOrdersApi: vi.fn(),
  createInboundOrderApi: vi.fn(),
  receiveInboundOrderApi: vi.fn(),
  cancelInboundOrderApi: vi.fn(),
  listOutboundOrdersApi: vi.fn(),
  createOutboundOrderApi: vi.fn(),
  allocateOutboundOrderApi: vi.fn(),
  pickOutboundOrderApi: vi.fn(),
  cancelOutboundOrderApi: vi.fn(),
  listMoveOrdersApi: vi.fn(),
  createMoveOrderApi: vi.fn(),
}))
vi.mock('@/api/items', () => ({
  listItemsApi: vi.fn(),
  createItemApi: vi.fn(),
}))
vi.mock('@/api/locations', () => ({
  listLocationsApi: vi.fn(),
}))
vi.mock('@/api/inventory', () => ({
  listContainersApi: vi.fn(),
}))
vi.mock('@/api/layouts', () => ({
  getCurrentLayoutApi: vi.fn(),
}))
vi.mock('@/api/tasks', () => ({
  listTasksApi: vi.fn(),
  confirmTaskPickupApi: vi.fn(),
}))

function setRoleSession(role: 'Operator' | 'Viewer' | 'Admin' = 'Operator') {
  const auth = useAuthStore()
  auth.setSession({
    token: `jwt-${role.toLowerCase()}`,
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: {
      id: role === 'Viewer' ? '3' : '2',
      userName: role.toLowerCase(),
      displayName: role === 'Viewer' ? '访客' : '操作员',
      isActive: true,
      roles: [role],
    },
  })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<div />' } },
      { path: '/business/inbound', component: InboundOrdersView },
      { path: '/business/outbound', component: OutboundOrdersView },
      { path: '/business/moves', component: MoveOrdersView },
      { path: '/operations/tasks', name: 'Tasks', component: { template: '<div />' } },
    ],
  })
}

describe('业务单据管理页（入库 / 出库 / 移库）', () => {
  const mountedWrappers: VueWrapper[] = []

  function mountView(component: object, router = makeRouter()) {
    const wrapper = mount(component, {
      attachTo: document.body,
      global: { plugins: [ElementPlus, router] },
    })
    mountedWrappers.push(wrapper)
    return wrapper
  }

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    setRoleSession('Operator')
    vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-001', name: '标准料箱', specification: '40x30' },
    ])
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 11, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
      { id: 12, code: 'R1-C02-L2', row: 1, column: 2, layer: 2, status: 'Free' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 21,
        barcode: 'CNT-021',
        itemId: 1,
        sku: 'SKU-001',
        itemName: '标准料箱',
        quantity: 10,
        status: 'InStock',
        locationId: 11,
        locationCode: 'R1-C01-L1',
        row: 1,
        column: 1,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
        batchNo: '20261208',
        inboundAt: '2026-12-08T08:00:00Z',
      },
    ])
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      warehouseId: 1,
      warehouseName: '演示仓',
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T09:00:00Z',
      rows: 3,
      columns: 4,
      layers: 2,
      cells: [],
      buffers: [],
      chargingStations: [],
      devices: [
        {
          deviceId: 'CONVEYOR-01',
          kind: 'Conveyor',
          port: 5401,
          row: 3,
          column: 1,
          layer: 1,
          initialBattery: null,
        },
        {
          deviceId: 'CONVEYOR-02',
          kind: 'Conveyor',
          port: 5402,
          row: 3,
          column: 4,
          layer: 1,
          initialBattery: null,
        },
      ],
    })
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
  })

  afterEach(() => {
    while (mountedWrappers.length > 0) {
      mountedWrappers.pop()?.unmount()
    }
    document.body.innerHTML = ''
  })

  it('InboundOrdersView 支持收货确认流转并防止重复点击', async () => {
    let resolveReceive!: (value: Awaited<ReturnType<typeof ordersApi.receiveInboundOrderApi>>) => void
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      {
        id: 1,
        orderNo: 'IN-20261130-001',
        status: 'Created',
        sourceConveyorId: 'CONVEYOR-01',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: null }],
      },
    ])
    vi.mocked(ordersApi.receiveInboundOrderApi).mockReturnValue(
      new Promise((resolve) => {
        resolveReceive = resolve
      }),
    )

    const wrapper = mountView(InboundOrdersView)
    await flushPromises()

    expect(wrapper.text()).toContain('IN-20261130-001')
    expect(wrapper.text()).toContain('CONVEYOR-01')
    const receiveBtn = wrapper.get('[data-testid="receive-IN-20261130-001"]')
    await receiveBtn.trigger('click')
    await flushPromises()
    await receiveBtn.trigger('click')
    await flushPromises()

    expect(ordersApi.receiveInboundOrderApi).toHaveBeenCalledTimes(1)
    expect(ordersApi.receiveInboundOrderApi).toHaveBeenCalledWith('IN-20261130-001')

    resolveReceive({
      id: 1,
      orderNo: 'IN-20261130-001',
      status: 'Receiving',
      sourceConveyorId: 'CONVEYOR-01',
      createdAt: '2026-11-30T10:00:00Z',
      lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: 12 }],
    })
    await flushPromises()
  })

  it('InboundOrdersView 新建入库单默认选中第 1 条入库输送线并随请求提交 sourceConveyorId', async () => {
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.createInboundOrderApi).mockResolvedValue({
      id: 9,
      orderNo: 'IN-NEW-001',
      status: 'Created',
      sourceConveyorId: 'CONVEYOR-01',
      createdAt: '2026-11-30T10:10:00Z',
      lines: [{ id: 90, itemId: 1, quantity: 10, targetLocationId: null }],
    })

    const wrapper = mountView(InboundOrdersView)
    await flushPromises()

    const openBtn = wrapper.findAll('button').find((b) => b.text().includes('新建入库单'))
    expect(openBtn).toBeDefined()
    await openBtn!.trigger('click')
    await flushPromises()

    expect(document.body.textContent).toContain('入库输送线')
    expect(document.body.querySelector('[data-testid="inbound-source-conveyor-select"]')).toBeTruthy()

    const submitBtn = Array.from(document.body.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === '创建入库单',
    )
    expect(submitBtn).toBeDefined()
    submitBtn!.click()
    await flushPromises()

    expect(ordersApi.createInboundOrderApi).toHaveBeenCalledWith({
      orderNo: null,
      sourceConveyorId: 'CONVEYOR-01',
      lines: [{ itemId: 1, quantity: 10 }],
    })
  })

  it('OutboundOrdersView 支持整托分配与开始拣货流转，并在拣货后强通知展示分配的出库输送线', async () => {
    const notifySpy = vi.spyOn(ElNotification, 'success').mockImplementation(() => ({ close: vi.fn() }) as never)
    const notifyFnSpy = vi.spyOn(ElNotification, 'info').mockImplementation(() => ({ close: vi.fn() }) as never)
    let resolveAllocate!: (value: Awaited<ReturnType<typeof ordersApi.allocateOutboundOrderApi>>) => void
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 2,
        orderNo: 'OUT-001',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 20, itemId: 1, quantity: 10, containerId: null, sourceLocationId: null, targetConveyorId: null }],
      },
      {
        id: 3,
        orderNo: 'OUT-002',
        status: 'Allocated',
        createdAt: '2026-11-30T10:01:00Z',
        lines: [{ id: 21, itemId: 1, quantity: 10, containerId: 21, sourceLocationId: 11, targetConveyorId: null }],
      },
    ])
    vi.mocked(ordersApi.allocateOutboundOrderApi).mockReturnValue(
      new Promise((resolve) => {
        resolveAllocate = resolve
      }),
    )
    vi.mocked(ordersApi.pickOutboundOrderApi).mockResolvedValue({
      id: 3,
      orderNo: 'OUT-002',
      status: 'Picking',
      createdAt: '2026-11-30T10:01:00Z',
      lines: [
        { id: 21, itemId: 1, quantity: 10, containerId: 21, sourceLocationId: 11, targetConveyorId: 'CONVEYOR-01' },
      ],
    })

    const wrapper = mountView(OutboundOrdersView)
    await flushPromises()

    const allocateBtn = wrapper.get('[data-testid="allocate-OUT-001"]')
    await allocateBtn.trigger('click')
    await allocateBtn.trigger('click')
    await flushPromises()
    expect(ordersApi.allocateOutboundOrderApi).toHaveBeenCalledTimes(1)
    expect(ordersApi.allocateOutboundOrderApi).toHaveBeenCalledWith('OUT-001')

    resolveAllocate({
      id: 2,
      orderNo: 'OUT-001',
      status: 'Allocated',
      createdAt: '2026-11-30T10:00:00Z',
      lines: [],
    })
    await flushPromises()

    await wrapper.get('[data-testid="pick-OUT-002"]').trigger('click')
    await flushPromises()
    expect(ordersApi.pickOutboundOrderApi).toHaveBeenCalledWith('OUT-002')
    expect(notifySpy.mock.calls.length + notifyFnSpy.mock.calls.length).toBeGreaterThanOrEqual(1)
    const callArg = (notifySpy.mock.calls[0]?.[0] ?? notifyFnSpy.mock.calls[0]?.[0]) as {
      title?: string
      message?: string
    }
    expect(callArg?.title).toContain('已分配出库输送线')
    expect(callArg?.message).toContain('CONVEYOR-01')
    expect(callArg?.message).toContain('1层 R3-C1')
  })

  it('OutboundOrdersView 醒目展示主表出库输送线标签、详情横幅与待搬离快捷确认按钮', async () => {
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 15,
        orderNo: 'OUT-GUIDE-01',
        status: 'Picking',
        createdAt: '2026-11-30T10:02:00Z',
        lines: [
          { id: 41, itemId: 1, quantity: 5, containerId: 21, sourceLocationId: 11, targetConveyorId: 'CONVEYOR-01' },
        ],
      },
    ])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([
      {
        id: 701,
        taskNo: 'TSK-701',
        type: 'Outbound',
        priority: 10,
        status: 'WaitingPickup',
        sourceCode: 'R1-C01-L1',
        targetCode: 'CONVEYOR-01',
        orderNo: 'OUT-GUIDE-01',
        parentTaskId: null,
        rerouteCount: 0,
        waitingForClearance: false,
        errorCode: null,
        createdAt: '2026-11-30T10:02:00Z',
        startedAt: '2026-11-30T10:02:05Z',
        finishedAt: null,
      },
    ])
    vi.mocked(tasksApi.confirmTaskPickupApi).mockResolvedValue({
      id: 701,
      taskNo: 'TSK-701',
      type: 'Outbound',
      priority: 10,
      status: 'Completed',
      sourceCode: 'R1-C01-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-GUIDE-01',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:02:00Z',
      startedAt: '2026-11-30T10:02:05Z',
      finishedAt: '2026-11-30T10:03:00Z',
    })

    const wrapper = mountView(OutboundOrdersView)
    await flushPromises()

    const tag = wrapper.find('.conveyor-highlight-tag')
    expect(tag.exists()).toBe(true)
    expect(tag.text()).toContain('CONVEYOR-01')
    expect(tag.text()).toContain('1层 R3-C1')
    expect(wrapper.text()).toContain('待搬离')

    // 打开详情抽屉，检查顶部醒目接货横幅与快捷确认按钮
    const detailBtn = wrapper.findAll('button').find((b) => b.text().trim() === '详情')
    expect(detailBtn).toBeDefined()
    await detailBtn!.trigger('click')
    await flushPromises()

    const banner = document.body.querySelector('[data-testid="outbound-conveyor-banner"]')
    expect(banner).toBeTruthy()
    expect(banner?.textContent).toContain('CONVEYOR-01')
    expect(banner?.textContent).toContain('1层 R3-C1')

    const confirmBtn = document.body.querySelector(
      '[data-testid="drawer-confirm-pickup-701"]',
    ) as HTMLButtonElement
    expect(confirmBtn).toBeTruthy()
    confirmBtn.click()
    await flushPromises()
    expect(tasksApi.confirmTaskPickupApi).toHaveBeenCalledWith(701)
  })

  it('OutboundOrdersView 仅在 Created / Allocated 状态渲染取消按钮，Picking 状态禁止取消', async () => {
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 11,
        orderNo: 'OUT-CREATED',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 30, itemId: 1, quantity: 5, containerId: null, sourceLocationId: null, targetConveyorId: null }],
      },
      {
        id: 12,
        orderNo: 'OUT-ALLOCATED',
        status: 'Allocated',
        createdAt: '2026-11-30T10:01:00Z',
        lines: [{ id: 31, itemId: 1, quantity: 5, containerId: 21, sourceLocationId: 11, targetConveyorId: null }],
      },
      {
        id: 13,
        orderNo: 'OUT-PICKING',
        status: 'Picking',
        createdAt: '2026-11-30T10:02:00Z',
        lines: [{ id: 32, itemId: 1, quantity: 5, containerId: 21, sourceLocationId: 11, targetConveyorId: 'CONVEYOR-01' }],
      },
    ])

    const wrapper = mountView(OutboundOrdersView)
    await flushPromises()

    expect(wrapper.find('[data-testid="cancel-OUT-CREATED"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="cancel-OUT-ALLOCATED"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="cancel-OUT-PICKING"]').exists()).toBe(false)
    const cancelButtons = wrapper.findAll('button').filter((b) => b.text().trim() === '取消')
    expect(cancelButtons).toHaveLength(2)
  })

  it('MoveOrdersView 展示业务移库与系统清障标签并支持新建业务移库单', async () => {
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([
      {
        id: 5,
        orderNo: 'MOV-001',
        status: 'Executing',
        parentTaskId: null,
        createdAt: '2026-11-30T10:00:00Z',
        lines: [
          {
            id: 50,
            containerId: 21,
            sourceLocationId: 11,
            sourceBufferId: null,
            targetLocationId: 12,
            targetBufferId: null,
          },
        ],
      },
      {
        id: 6,
        orderNo: 'MOV-CLR-002',
        status: 'Completed',
        parentTaskId: 100,
        createdAt: '2026-11-30T10:02:00Z',
        lines: [
          {
            id: 51,
            containerId: 21,
            sourceLocationId: 11,
            sourceBufferId: null,
            targetLocationId: null,
            targetBufferId: 1,
          },
        ],
      },
    ])
    vi.mocked(ordersApi.createMoveOrderApi).mockResolvedValue({
      id: 7,
      orderNo: 'MOV-003',
      status: 'Created',
      parentTaskId: null,
      createdAt: '2026-11-30T10:05:00Z',
      lines: [
        {
          id: 52,
          containerId: 21,
          sourceLocationId: 11,
          sourceBufferId: null,
          targetLocationId: 12,
          targetBufferId: null,
        },
      ],
    })

    const wrapper = mountView(MoveOrdersView)
    await flushPromises()

    expect(wrapper.text()).toContain('MOV-001')
    expect(wrapper.text()).toContain('业务移库')
    expect(wrapper.text()).toContain('清障/恢复')

    const openCreateBtn = wrapper.findAll('button').find((b) => b.text().includes('新建业务移库单'))
    expect(openCreateBtn).toBeDefined()
    await openCreateBtn!.trigger('click')
    await flushPromises()

    expect(document.body.textContent).toContain('跨层移库（L1 → L2，经提升机换层）')

    const submitBtn = Array.from(document.body.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('创建并启动移库'),
    )
    expect(submitBtn).toBeDefined()
    submitBtn!.click()
    await flushPromises()

    expect(ordersApi.createMoveOrderApi).toHaveBeenCalledWith({
      containerId: 21,
      targetLocationId: 12,
    })
  })

  it('MoveOrdersView 移库路径与详情优先展示库位/缓冲位真实编码与父任务号，且支持点击父任务跳转', async () => {
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([
      {
        id: 8,
        orderNo: 'CLR-20261215-001',
        status: 'Completed',
        parentTaskId: 100,
        parentTaskNo: 'TSK-20261215120000-PARENT01',
        createdAt: '2026-12-15T10:02:00Z',
        lines: [
          {
            id: 81,
            containerId: 21,
            sourceLocationId: 999, // 故意不在当前 locations 中，模拟历史布局重建
            sourceBufferId: null,
            targetLocationId: null,
            targetBufferId: 7,
            sourceLocationCode: 'R2-C03-L01',
            sourceBufferCode: null,
            targetLocationCode: null,
            targetBufferCode: 'BUF-L1-R3-C3',
          },
        ],
      },
    ])

    const router = makeRouter()
    await router.push('/business/moves')
    await router.isReady()

    const wrapper = mountView(MoveOrdersView, router)
    await flushPromises()

    expect(wrapper.text()).toContain('R2-C03-L01')
    expect(wrapper.text()).toContain('BUF-L1-R3-C3')
    expect(wrapper.text()).toContain('TSK-20261215120000-PARENT01')
    expect(wrapper.text()).not.toContain('库位 #999')
    expect(wrapper.text()).not.toContain('缓冲位 #7')
    expect(wrapper.text()).not.toContain('#100')

    // 打开详情抽屉，核对真实编码与父任务号
    const detailBtn = wrapper.findAll('button').find((b) => b.text().trim() === '详情')
    expect(detailBtn).toBeDefined()
    await detailBtn!.trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('R2-C03-L01')
    expect(document.body.textContent).toContain('BUF-L1-R3-C3')
    expect(document.body.textContent).toContain('TSK-20261215120000-PARENT01')

    // 点击父任务号跳转到任务中心并携带 taskNo 查询参数
    const parentBtn = wrapper.get('[data-testid="move-parent-task-8"]')
    await parentBtn.trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('Tasks')
    expect(router.currentRoute.value.query.taskNo).toBe('TSK-20261215120000-PARENT01')
  })

  it('Viewer 角色隐藏新建与流转操作按钮', async () => {
    setRoleSession('Viewer')
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      {
        id: 1,
        orderNo: 'IN-20261130-001',
        status: 'Created',
        sourceConveyorId: 'CONVEYOR-01',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: null }],
      },
    ])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 2,
        orderNo: 'OUT-001',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 20, itemId: 1, quantity: 10, containerId: null, sourceLocationId: null, targetConveyorId: null }],
      },
    ])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])

    const inboundWrapper = mountView(InboundOrdersView)
    await flushPromises()
    expect(inboundWrapper.text()).not.toContain('新建入库单')
    expect(inboundWrapper.find('[data-testid="receive-IN-20261130-001"]').exists()).toBe(false)
    expect(inboundWrapper.text()).not.toContain('取消')

    const outboundWrapper = mountView(OutboundOrdersView)
    await flushPromises()
    expect(outboundWrapper.text()).not.toContain('新建出库单')
    expect(outboundWrapper.find('[data-testid="allocate-OUT-001"]').exists()).toBe(false)
    expect(outboundWrapper.text()).not.toContain('取消')

    const moveWrapper = mountView(MoveOrdersView)
    await flushPromises()
    expect(moveWrapper.text()).not.toContain('新建业务移库单')
  })
})
