import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { ref } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import LiveMonitorView from '@/views/LiveMonitorView.vue'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { ApiError } from '@/types/api'
import type { RealtimeStatus } from '@/composables/useRealtime'
import { formatDateTime } from '@/utils/formatters'
import * as layoutsApi from '@/api/layouts'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'
import * as itemsApi from '@/api/items'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'
import * as tasksApi from '@/api/tasks'

const realtimeHandlers = new Map<string, Set<(payload: unknown) => void>>()
const unsubscribeSpy = vi.fn()
const realtimeStatusRef = ref<RealtimeStatus>('disconnected')
const connectMock = vi.fn(async () => {
  realtimeStatusRef.value = 'connected'
})
const onMock = vi.fn((event: string, handler: (payload: unknown) => void) => {
  if (!realtimeHandlers.has(event)) {
    realtimeHandlers.set(event, new Set())
  }
  realtimeHandlers.get(event)!.add(handler)
  return () => {
    unsubscribeSpy()
    realtimeHandlers.get(event)?.delete(handler)
  }
})

vi.mock('@/api/layouts', () => ({ getCurrentLayoutApi: vi.fn() }))
vi.mock('@/api/locations', () => ({
  listLocationsApi: vi.fn(),
  updateLocationManualApi: vi.fn(),
}))
vi.mock('@/api/inventory', () => ({ listContainersApi: vi.fn() }))
vi.mock('@/api/items', () => ({ listItemsApi: vi.fn() }))
vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
  resetDeviceApi: vi.fn(),
  updateConveyorStateApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({ listChargingPoliciesApi: vi.fn() }))
vi.mock('@/api/tasks', () => ({
  listTasksApi: vi.fn(),
  confirmTaskPickupApi: vi.fn(),
}))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: realtimeStatusRef,
    connect: connectMock,
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: onMock,
  }),
}))

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/warehouse/monitor', name: 'LiveMonitor', component: LiveMonitorView },
      { path: '/warehouse/modeler', name: 'LayoutModeler', component: { template: '<div />' } },
      { path: '/operations/tasks', name: 'Tasks', component: { template: '<div />' } },
    ],
  })
}

function setAuthenticatedSession(role: 'Viewer' | 'Operator' | 'Admin' = 'Viewer') {
  const auth = useAuthStore()
  auth.setSession({
    token: `jwt-${role.toLowerCase()}`,
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '1', userName: role.toLowerCase(), displayName: role, isActive: true, roles: [role] },
  })
}

describe('LiveMonitorView 实时监控大屏', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    realtimeHandlers.clear()
    realtimeStatusRef.value = 'disconnected'
    connectMock.mockImplementation(async () => {
      realtimeStatusRef.value = 'connected'
    })
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
    setAuthenticatedSession('Viewer')
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('已发布布局时渲染楼层切换、预约调试开关与实时设备面板', async () => {
    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 10,
        barcode: 'CNT-001',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '测试物料',
        quantity: 5,
        status: 'InStock',
        locationId: 1,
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
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Busy',
        batteryLevel: 18,
        chargingState: 'NotCharging',
        row: 2,
        column: 2,
        layer: 1,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([
      {
        resourceKey: 'Cell(1,2,3)',
        resourceType: 'Cell',
        deviceId: 'SHUTTLE-01',
        taskId: 1,
        kind: 'Window',
        direction: 'East',
        acquiredAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('v3')
    expect(wrapper.text()).toContain('SHUTTLE-01')
    expect(wrapper.text()).toContain('载货')
    expect(wrapper.text()).toContain('显示预约路径')

    // 选中设备后详情面板展示「最近上报」时间
    await wrapper.get('.device-mini-item').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('最近上报')
    expect(wrapper.text()).toContain(formatDateTime('2026-11-30T10:05:00Z'))

    wrapper.unmount()
  })

  it('未发布布局（404）时优雅展示空状态引导前往建模器', async () => {
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockRejectedValue(new ApiError(404, '未发布布局'))
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('尚未发布仓库布局')
    expect(wrapper.text()).toContain('前往仓库建模器')

    wrapper.unmount()
  })

  it('操作员选中故障设备后可发送清故障复位指令', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'operator', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-02',
        kind: 'Shuttle',
        port: 5102,
        isConnected: true,
        state: 'Fault',
        batteryLevel: 65,
        chargingState: 'NotCharging',
        row: 1,
        column: 2,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])
    vi.mocked(devicesApi.clearDeviceFaultApi).mockResolvedValue('清障复位指令已下发')

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    await wrapper.get('.device-mini-item').trigger('click')
    await flushPromises()

    const clearBtn = wrapper.findAll('button').find((b) => b.text().includes('发送清故障复位'))
    expect(clearBtn).toBeDefined()
    await clearBtn!.trigger('click')
    await flushPromises()

    expect(devicesApi.clearDeviceFaultApi).toHaveBeenCalledWith('SHUTTLE-02')
    wrapper.unmount()
  })

  it('在 refreshSnapshot 完成前卸载组件时不会泄漏 SignalR 监听或定时轮询', async () => {
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval')
    let resolveLayout!: (value: Awaited<ReturnType<typeof layoutsApi.getCurrentLayoutApi>>) => void
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolveLayout = resolve
        }),
    )
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    wrapper.unmount()

    const starter = createStarterLayout()
    resolveLayout({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    await flushPromises()

    expect(connectMock).not.toHaveBeenCalled()
    expect(onMock).not.toHaveBeenCalled()
    expect(setIntervalSpy).not.toHaveBeenCalled()
  })

  it('在 startRealtime 连接完成前卸载组件时清理 store 订阅且不注册页面监听或定时器', async () => {
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval')
    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    let resolveConnect!: () => void
    connectMock.mockImplementationOnce(
      () =>
        new Promise<void>((resolve) => {
          resolveConnect = resolve
        }),
    )

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    // 等待 refreshSnapshot 完成，进入 startRealtime() 等待 connect()
    await flushPromises()
    expect(connectMock).toHaveBeenCalledTimes(1)
    const storeListenerCount = onMock.mock.calls.length
    expect(storeListenerCount).toBeGreaterThan(0)

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalledTimes(storeListenerCount)

    resolveConnect()
    await flushPromises()

    // 不应再注册 TaskProgress/TaskCompleted/LayoutPublished 或启动 setInterval
    expect(onMock).toHaveBeenCalledTimes(storeListenerCount)
    expect(setIntervalSpy).not.toHaveBeenCalled()
  })

  it('未登录或 refreshSnapshot 期间 401 登出时不启动实时连接与定时器', async () => {
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval')
    let resolveLayout!: (value: Awaited<ReturnType<typeof layoutsApi.getCurrentLayoutApi>>) => void
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolveLayout = resolve
        }),
    )
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })

    useAuthStore().logout()
    const starter = createStarterLayout()
    resolveLayout({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    await flushPromises()

    expect(connectMock).not.toHaveBeenCalled()
    expect(onMock).not.toHaveBeenCalled()
    expect(setIntervalSpy).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('TaskProgress 与 5 秒预约轮询失败时静默捕获异常，且连接状态徽标随 deviceStore.realtimeStatus 同步', async () => {
    vi.useFakeTimers()
    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('实时推送已连接')

    const deviceStore = useDeviceStore()
    deviceStore.realtimeStatus = 'reconnecting'
    await flushPromises()
    expect(wrapper.text()).toContain('连接中...')

    deviceStore.realtimeStatus = 'disconnected'
    await flushPromises()
    expect(wrapper.text()).toContain('实时未连接')

    // 后续预约刷新抛错不应导致 unhandled rejection
    vi.mocked(devicesApi.listReservationsApi).mockRejectedValue(new Error('500 transient'))

    realtimeHandlers.get('TaskProgress')?.forEach((fn) => fn({ taskId: 1 }))
    await flushPromises()

    await vi.advanceTimersByTimeAsync(5000)
    await flushPromises()

    expect(devicesApi.listReservationsApi).toHaveBeenCalledTimes(3)
    wrapper.unmount()
  })

  it('第 2 层暂存货物不会污染第 1 层缓冲位叠加层，切换到第 2 层后正确展示', async () => {
    const starter = createStarterLayout()
    // 在第 2 层额外增加一个缓冲位，验证多缓冲位确定性分发与计数累加
    const layer2ExtraBuffer = {
      code: 'BUF-L2-R3-C2',
      layer: 2,
      row: 3,
      column: 2,
      capacity: 1,
    }
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      buffers: [...starter.buffers, layer2ExtraBuffer],
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 101, code: 'R2-C01-L1', row: 2, column: 1, layer: 1, status: 'Free' },
      { id: 201, code: 'R2-C01-L2', row: 2, column: 1, layer: 2, status: 'Free' },
      { id: 202, code: 'R2-C02-L2', row: 2, column: 2, layer: 2, status: 'Free' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 501,
        barcode: 'CNT-L2-STAGED-A',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '物料A',
        quantity: 1,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 12,
        originalLocationId: 201,
        stagedByTaskId: 88,
        batchNo: '20261208',
        inboundAt: '2026-12-08T08:01:00Z',
      },
      {
        id: 502,
        barcode: 'CNT-L2-STAGED-B',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '物料A',
        quantity: 1,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 11,
        originalLocationId: 202,
        stagedByTaskId: 89,
        batchNo: '20261208',
        inboundAt: '2026-12-08T08:02:00Z',
      },
      {
        id: 503,
        barcode: 'CNT-L2-STAGED-C',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '物料A',
        quantity: 1,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 13,
        originalLocationId: 202,
        stagedByTaskId: 90,
        batchNo: '20261208',
        inboundAt: '2026-12-08T08:03:00Z',
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    // 第 1 层不应出现任何 bufferOccupiedCount 叠加层
    const layer1Overlays = wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? []
    expect(layer1Overlays.some((o) => (o.bufferOccupiedCount ?? 0) > 0)).toBe(false)

    // 切换到第 2 层
    const layer2Tab = wrapper.findAll('.layer-tab').find((b) => b.text().includes('第 2 层'))
    expect(layer2Tab).toBeDefined()
    await layer2Tab!.trigger('click')
    await flushPromises()

    const layer2Overlays = wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? []
    const bufferOverlays = layer2Overlays.filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    // 第 2 层有 2 个缓冲位：(3,2) 与 (3,3)，3 个 bufferId (11,12,13) 索引 0,2 -> 第一个缓冲位(3,2)累计 2，索引 1 -> 第二个缓冲位(3,3)累计 1
    expect(bufferOverlays).toEqual([
      { row: 3, column: 2, status: 'Reserved', bufferOccupiedCount: 2 },
      { row: 3, column: 3, status: 'Reserved', bufferOccupiedCount: 1 },
    ])

    wrapper.unmount()
  })

  it('支持多充电桩精确坐标预约、输送线口预约叠加，并在侧栏置顶展示待搬离提醒卡片且支持确认搬离', async () => {
    setAuthenticatedSession('Operator')
    const starter = createStarterLayout()
    const conveyor = starter.devices.find((d) => d.kind === 'Conveyor')!
    const extraCharger = { code: 'CHG-L1-R1-C4', layer: 1, row: 1, column: 4 }
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      chargingStations: [...starter.chargingStations, extraCharger],
      warehouseId: 1,
      currentVersionNumber: 2,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: conveyor.deviceId,
        kind: 'Conveyor',
        port: conveyor.port,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: conveyor.row,
        column: conveyor.column,
        layer: conveyor.layer,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([
      {
        resourceKey: 'ChargingStation(1,1,4)',
        resourceType: 'ChargingStation',
        deviceId: 'SHUTTLE-01',
        taskId: 2,
        kind: 'Exclusive',
        direction: 'None',
        acquiredAt: '2026-11-30T10:05:00Z',
      },
      {
        resourceKey: `ConveyorPort(${conveyor.deviceId})`,
        resourceType: 'ConveyorPort',
        deviceId: 'SHUTTLE-01',
        taskId: 801,
        kind: 'Exclusive',
        direction: 'None',
        acquiredAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([
      {
        id: 801,
        taskNo: 'TSK-801',
        type: 'Outbound',
        priority: 10,
        status: 'WaitingPickup',
        sourceCode: 'R2-C01-L1',
        targetCode: conveyor.deviceId,
        orderNo: 'OUT-801',
        parentTaskId: null,
        rerouteCount: 0,
        waitingForClearance: false,
        errorCode: null,
        createdAt: '2026-11-30T10:05:00Z',
        startedAt: '2026-11-30T10:05:05Z',
        finishedAt: null,
      },
    ])
    vi.mocked(tasksApi.confirmTaskPickupApi).mockResolvedValue({
      id: 801,
      taskNo: 'TSK-801',
      type: 'Outbound',
      priority: 10,
      status: 'Completed',
      sourceCode: 'R2-C01-L1',
      targetCode: conveyor.deviceId,
      orderNo: 'OUT-801',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:05:00Z',
      startedAt: '2026-11-30T10:05:05Z',
      finishedAt: '2026-11-30T10:06:00Z',
    })
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    // 验证多充电桩精确坐标 (1,4) 与输送线口预约框准确传给画布
    const reservationsProp = wrapper.getComponent(WarehouseCanvas).props('reservations') ?? []
    expect(reservationsProp).toContainEqual({
      row: 1,
      column: 4,
      deviceId: 'SHUTTLE-01',
      kind: 'Exclusive',
    })
    expect(reservationsProp).toContainEqual({
      row: conveyor.row,
      column: conveyor.column,
      deviceId: 'SHUTTLE-01',
      kind: 'Exclusive',
    })

    // 验证画布 liveDevices 传入 waitingPickup: true
    const liveDevicesProp = wrapper.getComponent(WarehouseCanvas).props('liveDevices') ?? []
    const convLive = liveDevicesProp.find((d) => d.deviceId === conveyor.deviceId)
    expect(convLive?.waitingPickup).toBe(true)

    // 验证工具栏待搬离标签与侧边栏置顶待搬离提醒卡片
    expect(wrapper.find('[data-testid="toolbar-waiting-pickup-tag"]').text()).toContain('待搬离 1')
    const waitingCard = wrapper.find('[data-testid="waiting-pickup-card"]')
    expect(waitingCard.exists()).toBe(true)
    expect(waitingCard.text()).toContain(conveyor.deviceId)
    expect(waitingCard.text()).toContain('OUT-801')

    const confirmBtn = wrapper.get('[data-testid="monitor-confirm-pickup-801"]')
    await confirmBtn.trigger('click')
    await flushPromises()
    expect(tasksApi.confirmTaskPickupApi).toHaveBeenCalledWith(801)

    wrapper.unmount()
  })

  it('Operator 选中库位后展示修改库位按钮，提交后调用 updateLocationManualApi 并刷新快照', async () => {
    setAuthenticatedSession('Operator')
    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-02T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 101, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 10,
        barcode: 'CNT-001',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '测试物料A',
        quantity: 5,
        status: 'InStock',
        locationId: 101,
        locationCode: 'R1-C01-L1',
        row: 1,
        column: 1,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
        batchNo: '20261207',
        inboundAt: '2026-12-07T09:15:00Z',
      },
    ])
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-A', name: '测试物料A', specification: null },
      { id: 2, sku: 'SKU-B', name: '测试物料B', specification: null },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])
    vi.mocked(locationsApi.updateLocationManualApi).mockResolvedValue({
      id: 101,
      code: 'R1-C01-L1',
      row: 1,
      column: 1,
      layer: 1,
      status: 'Occupied',
    })

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      attachTo: document.body,
      global: { plugins: [ElementPlus, router] },
    })
    try {
      await flushPromises()

      // 选中库位 (1,1,1)
      wrapper.getComponent(WarehouseCanvas).vm.$emit('select-cell', { layer: 1, row: 1, column: 1 })
      await flushPromises()

      // 库位详情展示容器批次与入库时间
      expect(wrapper.text()).toContain('批次')
      expect(wrapper.text()).toContain('20261207')
      expect(wrapper.text()).toContain('入库时间')
      expect(wrapper.text()).toContain(formatDateTime('2026-12-07T09:15:00Z'))

      const editBtn = wrapper.find('[data-testid="edit-location-btn"]')
      expect(editBtn.exists()).toBe(true)

      await editBtn.trigger('click')
      await flushPromises()
      expect(itemsApi.listItemsApi).toHaveBeenCalledTimes(1)

      const barcodeInput = document.body.querySelector<HTMLInputElement>(
        '[data-testid="location-barcode-input"] input, input[data-testid="location-barcode-input"]',
      )
      expect(barcodeInput).not.toBeNull()
      barcodeInput!.value = 'CNT-NEW-99'
      barcodeInput!.dispatchEvent(new Event('input', { bubbles: true }))

      const batchInput = document.body.querySelector<HTMLInputElement>(
        '[data-testid="location-batch-input"] input, input[data-testid="location-batch-input"]',
      )
      expect(batchInput).not.toBeNull()
      expect(batchInput!.value).toBe('20261207')
      batchInput!.value = '20261208'
      batchInput!.dispatchEvent(new Event('input', { bubbles: true }))
      await flushPromises()

      const submitBtn = document.body.querySelector<HTMLButtonElement>(
        '[data-testid="submit-location-manual-btn"]',
      )
      expect(submitBtn).not.toBeNull()
      submitBtn!.click()
      await flushPromises()

      expect(locationsApi.updateLocationManualApi).toHaveBeenCalledWith(101, {
        status: 'Occupied',
        hasContainer: true,
        containerBarcode: 'CNT-NEW-99',
        itemId: 1,
        quantity: 5,
        batchNo: '20261208',
        remark: null,
      })
      // 提交后刷新快照
      expect(locationsApi.listLocationsApi).toHaveBeenCalledTimes(2)
    } finally {
      wrapper.unmount()
    }
  })

  it('Operator 通过点击输送线格 select-cell 选中输送线并展示修改站台状态按钮，提交后调用 updateConveyorStateApi', async () => {
    setAuthenticatedSession('Operator')
    const starter = createStarterLayout()
    const conveyor = starter.devices.find((d) => d.kind === 'Conveyor')!
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-02T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: conveyor.deviceId,
        kind: 'Conveyor',
        port: conveyor.port,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: conveyor.row,
        column: conveyor.column,
        layer: conveyor.layer,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])
    vi.mocked(devicesApi.updateConveyorStateApi).mockResolvedValue(`输送线 ${conveyor.deviceId} 状态已更新`)

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      attachTo: document.body,
      global: { plugins: [ElementPlus, router] },
    })
    try {
      await flushPromises()

      // 点击输送线格（触发 select-cell 而非 select-device）
      wrapper.getComponent(WarehouseCanvas).vm.$emit('select-cell', {
        layer: conveyor.layer,
        row: conveyor.row,
        column: conveyor.column,
      })
      await flushPromises()

      const editConvBtn = wrapper.find('[data-testid="edit-conveyor-btn"]')
      expect(editConvBtn.exists()).toBe(true)

      await editConvBtn.trigger('click')
      await flushPromises()

      // 切换为 Fault 与 站台有货
      const faultRadio = document.body.querySelector<HTMLInputElement>(
        '[data-testid="conveyor-state-Fault"] input[type="radio"]',
      )
      const loadedRadio = document.body.querySelector<HTMLInputElement>(
        '[data-testid="conveyor-loaded-true"] input[type="radio"]',
      )
      expect(faultRadio).not.toBeNull()
      expect(loadedRadio).not.toBeNull()
      faultRadio!.click()
      loadedRadio!.click()
      await flushPromises()

      const submitBtn = document.body.querySelector<HTMLButtonElement>(
        '[data-testid="submit-conveyor-state-btn"]',
      )
      expect(submitBtn).not.toBeNull()
      submitBtn!.click()
      await flushPromises()

      expect(devicesApi.updateConveyorStateApi).toHaveBeenCalledWith(conveyor.deviceId, {
        state: 'Fault',
        isLoaded: true,
      })
    } finally {
      wrapper.unmount()
    }
  })

  it('Viewer 角色选中库位或输送线时均不渲染修改库位与修改站台状态按钮', async () => {
    setAuthenticatedSession('Viewer')
    const starter = createStarterLayout()
    const conveyor = starter.devices.find((d) => d.kind === 'Conveyor')!
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-02T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 101, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Free' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: conveyor.deviceId,
        kind: 'Conveyor',
        port: conveyor.port,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: conveyor.row,
        column: conveyor.column,
        layer: conveyor.layer,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    // 选中库位
    wrapper.getComponent(WarehouseCanvas).vm.$emit('select-cell', { layer: 1, row: 1, column: 1 })
    await flushPromises()
    expect(wrapper.find('[data-testid="edit-location-btn"]').exists()).toBe(false)

    // 选中输送线设备
    wrapper.getComponent(WarehouseCanvas).vm.$emit('select-device', conveyor.deviceId)
    await flushPromises()
    expect(wrapper.find('[data-testid="edit-conveyor-btn"]').exists()).toBe(false)

    // 点击输送线格
    wrapper.getComponent(WarehouseCanvas).vm.$emit('select-cell', {
      layer: conveyor.layer,
      row: conveyor.row,
      column: conveyor.column,
    })
    await flushPromises()
    expect(wrapper.find('[data-testid="edit-conveyor-btn"]').exists()).toBe(false)

    wrapper.unmount()
  })

  it('同层两缓冲位按真实 buffer.id 精确绑定，缓冲位 1 先恢复后不影响缓冲位 2 的暂存徽标', async () => {
    const starter = createStarterLayout()
    const layer1Buffers = [
      { id: 101, code: 'BUF-L1-1', layer: 1, row: 3, column: 2, capacity: 1 },
      { id: 102, code: 'BUF-L1-2', layer: 1, row: 3, column: 3, capacity: 1 },
    ]
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      buffers: layer1Buffers,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-14T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R2-C01-L1', row: 2, column: 1, layer: 1, status: 'Free' },
      { id: 2, code: 'R2-C02-L1', row: 2, column: 2, layer: 1, status: 'Free' },
    ])
    // 场景 1：两个缓冲位均暂存
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 101, originalLocationId: 1, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 102, originalLocationId: 2, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    const bothStaged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(bothStaged).toEqual([
      { row: 3, column: 2, status: 'Reserved', bufferOccupiedCount: 1 },
      { row: 3, column: 3, status: 'Reserved', bufferOccupiedCount: 1 },
    ])

    // 场景 2：缓冲位 1 (id=101) 恢复到库位 1，仅剩缓冲位 2 (id=102) 暂存 -> 必须仅保留 (3,3)，清空 (3,2)
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 1, locationCode: 'R2-C01-L1', row: 2, column: 1, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 102, originalLocationId: 2, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    realtimeHandlers.get('TaskCompleted')?.forEach((fn) => fn({ taskId: 61 }))
    await flushPromises()

    const onlyBuf2Staged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(onlyBuf2Staged).toEqual([
      { row: 3, column: 3, status: 'Reserved', bufferOccupiedCount: 1 },
    ])

    // 场景 3：缓冲位 2 (id=102) 也恢复后，全部暂存徽标清空
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 1, locationCode: 'R2-C01-L1', row: 2, column: 1, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 2, locationCode: 'R2-C02-L1', row: 2, column: 2, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    realtimeHandlers.get('TaskCompleted')?.forEach((fn) => fn({ taskId: 62 }))
    await flushPromises()

    const noneStaged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(noneStaged).toEqual([])

    wrapper.unmount()
  })
})
