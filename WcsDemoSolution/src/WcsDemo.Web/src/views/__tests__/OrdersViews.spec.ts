import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessageBox } from 'element-plus'
import InboundOrdersView from '@/views/InboundOrdersView.vue'
import OutboundOrdersView from '@/views/OutboundOrdersView.vue'
import MoveOrdersView from '@/views/MoveOrdersView.vue'
import { useAuthStore } from '@/stores/auth'
import * as ordersApi from '@/api/orders'
import * as itemsApi from '@/api/items'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'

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
      },
    ])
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
      createdAt: '2026-11-30T10:00:00Z',
      lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: 12 }],
    })
    await flushPromises()
  })

  it('OutboundOrdersView 支持整托分配与开始拣货流转并防止重复点击', async () => {
    let resolveAllocate!: (value: Awaited<ReturnType<typeof ordersApi.allocateOutboundOrderApi>>) => void
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 2,
        orderNo: 'OUT-001',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 20, itemId: 1, quantity: 10, containerId: null, sourceLocationId: null }],
      },
      {
        id: 3,
        orderNo: 'OUT-002',
        status: 'Allocated',
        createdAt: '2026-11-30T10:01:00Z',
        lines: [{ id: 21, itemId: 1, quantity: 10, containerId: 21, sourceLocationId: 11 }],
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
      lines: [],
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
  })

  it('OutboundOrdersView 仅在 Created / Allocated 状态渲染取消按钮，Picking 状态禁止取消', async () => {
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 11,
        orderNo: 'OUT-CREATED',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 30, itemId: 1, quantity: 5, containerId: null, sourceLocationId: null }],
      },
      {
        id: 12,
        orderNo: 'OUT-ALLOCATED',
        status: 'Allocated',
        createdAt: '2026-11-30T10:01:00Z',
        lines: [{ id: 31, itemId: 1, quantity: 5, containerId: 21, sourceLocationId: 11 }],
      },
      {
        id: 13,
        orderNo: 'OUT-PICKING',
        status: 'Picking',
        createdAt: '2026-11-30T10:02:00Z',
        lines: [{ id: 32, itemId: 1, quantity: 5, containerId: 21, sourceLocationId: 11 }],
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

  it('Viewer 角色隐藏新建与流转操作按钮', async () => {
    setRoleSession('Viewer')
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      {
        id: 1,
        orderNo: 'IN-20261130-001',
        status: 'Created',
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
        lines: [{ id: 20, itemId: 1, quantity: 10, containerId: null, sourceLocationId: null }],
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
