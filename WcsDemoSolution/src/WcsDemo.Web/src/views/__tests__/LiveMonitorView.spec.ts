import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import LiveMonitorView from '@/views/LiveMonitorView.vue'
import { useAuthStore } from '@/stores/auth'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { ApiError } from '@/types/api'
import * as layoutsApi from '@/api/layouts'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

const realtimeHandlers = new Map<string, Set<(payload: unknown) => void>>()
const unsubscribeSpy = vi.fn()
const connectMock = vi.fn().mockResolvedValue(undefined)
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
vi.mock('@/api/locations', () => ({ listLocationsApi: vi.fn() }))
vi.mock('@/api/inventory', () => ({ listContainersApi: vi.fn() }))
vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({ listChargingPoliciesApi: vi.fn() }))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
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

describe('LiveMonitorView 实时监控大屏', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    realtimeHandlers.clear()
    connectMock.mockResolvedValue(undefined)
  })

  afterEach(() => {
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
})
