import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import DashboardView from '@/views/DashboardView.vue'
import { useAuthStore } from '@/stores/auth'
import * as locationsApi from '@/api/locations'
import * as ordersApi from '@/api/orders'
import * as tasksApi from '@/api/tasks'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

const unsubscribeSpy = vi.fn()
const connectMock = vi.fn().mockResolvedValue(undefined)
const onMock = vi.fn(() => unsubscribeSpy)

vi.mock('@/api/locations', () => ({ listLocationsApi: vi.fn() }))
vi.mock('@/api/orders', () => ({
  listInboundOrdersApi: vi.fn(),
  listOutboundOrdersApi: vi.fn(),
  listMoveOrdersApi: vi.fn(),
}))
vi.mock('@/api/tasks', () => ({ listTasksApi: vi.fn() }))
vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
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
      { path: '/dashboard', component: DashboardView },
      { path: '/warehouse/modeler', component: { template: '<div />' } },
      { path: '/warehouse/monitor', component: { template: '<div />' } },
      { path: '/operations/tasks', component: { template: '<div />' } },
    ],
  })
}

function setAuthenticatedSession() {
  const auth = useAuthStore()
  auth.setSession({
    token: 'jwt-op',
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '1', userName: 'operator', displayName: '操作员', isActive: true, roles: ['Operator'] },
  })
}

describe('DashboardView 仪表盘', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    connectMock.mockResolvedValue(undefined)
    setAuthenticatedSession()
  })

  it('聚合展示库位占用率、今日出入库、任务统计与设备状态 KPI', async () => {
    const todayIso = new Date().toISOString()
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
      { id: 2, code: 'R1-C02-L1', row: 1, column: 2, layer: 1, status: 'Free' },
      { id: 3, code: 'R1-C01-L2', row: 1, column: 1, layer: 2, status: 'Occupied' },
      { id: 4, code: 'R1-C02-L2', row: 1, column: 2, layer: 2, status: 'Free' },
    ])
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      { id: 1, orderNo: 'IN-1', status: 'Completed', sourceConveyorId: 'CONVEYOR-01', createdAt: todayIso, lines: [] },
    ])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      { id: 2, orderNo: 'OUT-1', status: 'Picking', createdAt: todayIso, lines: [] },
    ])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([
      {
        id: 1,
        taskNo: 'TSK-1',
        type: 'Inbound',
        priority: 10,
        status: 'Completed',
        sourceCode: 'CONVEYOR-01',
        targetCode: 'R1-C01-L1',
        orderNo: 'IN-1',
        parentTaskId: null,
        rerouteCount: 0,
        waitingForClearance: false,
        errorCode: null,
        createdAt: todayIso,
        startedAt: todayIso,
        finishedAt: todayIso,
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Idle',
        batteryLevel: 85,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: todayIso,
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/dashboard')
    await router.isReady()

    const wrapper = mount(DashboardView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('50.0%')
    expect(wrapper.text()).toContain('库位占用率')
    expect(wrapper.text()).toContain('今日出入库')
    expect(wrapper.text()).toContain('TSK-1')

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalled()
  })

  it('在 loadDashboard 完成前卸载组件时不会泄漏实时订阅', async () => {
    let resolveLocations!: (value: Awaited<ReturnType<typeof locationsApi.listLocationsApi>>) => void
    vi.mocked(locationsApi.listLocationsApi).mockReturnValue(
      new Promise((resolve) => {
        resolveLocations = resolve
      }),
    )
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/dashboard')
    await router.isReady()

    const wrapper = mount(DashboardView, {
      global: { plugins: [ElementPlus, router] },
    })
    wrapper.unmount()

    resolveLocations([])
    await flushPromises()

    expect(connectMock).not.toHaveBeenCalled()
    expect(onMock).not.toHaveBeenCalled()
  })

  it('在 startRealtime 完成前卸载组件时清理 store 订阅且不注册页面监听', async () => {
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    let resolveConnect!: () => void
    connectMock.mockImplementationOnce(
      () =>
        new Promise<void>((resolve) => {
          resolveConnect = resolve
        }),
    )

    const router = createTestRouter()
    await router.push('/dashboard')
    await router.isReady()

    const wrapper = mount(DashboardView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(connectMock).toHaveBeenCalledTimes(1)
    const storeListenerCount = onMock.mock.calls.length
    expect(storeListenerCount).toBeGreaterThan(0)

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalledTimes(storeListenerCount)

    resolveConnect()
    await flushPromises()

    expect(onMock).toHaveBeenCalledTimes(storeListenerCount)
  })

  it('在 loadDashboard 期间遭遇 401 登出后不再启动 SignalR 连接与页面订阅', async () => {
    let resolveLocations!: (value: Awaited<ReturnType<typeof locationsApi.listLocationsApi>>) => void
    vi.mocked(locationsApi.listLocationsApi).mockReturnValue(
      new Promise((resolve) => {
        resolveLocations = resolve
      }),
    )
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/dashboard')
    await router.isReady()

    const wrapper = mount(DashboardView, {
      global: { plugins: [ElementPlus, router] },
    })

    // 模拟请求过程中 401 触发认证态失效
    useAuthStore().logout()
    resolveLocations([])
    await flushPromises()

    expect(connectMock).not.toHaveBeenCalled()
    expect(onMock).not.toHaveBeenCalled()
    wrapper.unmount()
  })
})
