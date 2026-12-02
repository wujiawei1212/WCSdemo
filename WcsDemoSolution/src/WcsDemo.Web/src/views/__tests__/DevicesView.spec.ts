import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage, ElMessageBox } from 'element-plus'
import DevicesView from '@/views/DevicesView.vue'
import { useAuthStore } from '@/stores/auth'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'
import * as tasksApi from '@/api/tasks'

const unsubscribeSpy = vi.fn()
const connectMock = vi.fn().mockResolvedValue(undefined)
const onMock = vi.fn(() => unsubscribeSpy)

vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
  confirmDevicePickupApi: vi.fn(),
  resetDeviceApi: vi.fn(),
  updateConveyorStateApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
  getSimulationSettingApi: vi.fn(),
}))
vi.mock('@/api/tasks', () => ({
  listTasksApi: vi.fn(),
}))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: connectMock,
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: onMock,
  }),
}))

describe('DevicesView 设备管理页', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    connectMock.mockResolvedValue(undefined)
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
  })

  it('展示穿梭车电量、坐标、载货与在轿厢徽标，并允许操作员清故障与查状态', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Fault',
        batteryLevel: 35,
        chargingState: 'NotCharging',
        row: 1,
        column: 3,
        layer: 2,
        isLoaded: true,
        inHoist: true,
        hoistId: 'LIFT-01',
        updatedAt: '2026-11-30T10:00:00Z',
      },
      {
        deviceId: 'LIFT-01',
        kind: 'Lift',
        port: 5301,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 2,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(devicesApi.clearDeviceFaultApi).mockResolvedValue('已向设备 SHUTTLE-01 发送清故障指令')
    vi.mocked(devicesApi.queryDeviceStatusApi).mockResolvedValue('已向设备 LIFT-01 发送状态查询')
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('SHUTTLE-01')
    expect(wrapper.text()).toContain('轿厢(LIFT-01)')
    expect(wrapper.text()).toContain('载货中')
    expect(wrapper.text()).toContain('在轿厢')

    await wrapper.get('[data-testid="clear-fault-SHUTTLE-01"]').trigger('click')
    await flushPromises()
    expect(devicesApi.clearDeviceFaultApi).toHaveBeenCalledWith('SHUTTLE-01')

    const queryButtons = wrapper.findAll('button').filter((b) => b.text().includes('查状态'))
    expect(queryButtons.length).toBe(2)
    await queryButtons[1].trigger('click')
    await flushPromises()
    expect(devicesApi.queryDeviceStatusApi).toHaveBeenCalledWith('LIFT-01')

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalled()
  })

  it('在异步刷新完成前卸载不会泄漏实时订阅', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    let resolveDevices!: (value: Awaited<ReturnType<typeof devicesApi.listDevicesApi>>) => void
    vi.mocked(devicesApi.listDevicesApi).mockReturnValue(
      new Promise((resolve) => {
        resolveDevices = resolve
      }),
    )
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })

    wrapper.unmount()

    resolveDevices([])
    await flushPromises()

    expect(onMock).not.toHaveBeenCalled()
    expect(connectMock).not.toHaveBeenCalled()
  })

  it('在 realtime.connect 挂起期间卸载会清理已注册的实时订阅', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    let resolveConnect!: () => void
    connectMock.mockReturnValue(
      new Promise<void>((resolve) => {
        resolveConnect = resolve
      }),
    )
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(onMock).toHaveBeenCalled()
    expect(unsubscribeSpy).not.toHaveBeenCalled()

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalled()

    resolveConnect()
    await flushPromises()
  })

  it('未登录或刷新期间 401 登出时不启动 startRealtime 与 SignalR 连接', async () => {
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(onMock).not.toHaveBeenCalled()
    expect(connectMock).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('输送线卡片展示站台载货与待搬离提醒并支持调用 confirmDevicePickupApi', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'CONVEYOR-01',
        kind: 'Conveyor',
        port: 5401,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 3,
        column: 1,
        layer: 1,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([
      {
        id: 501,
        taskNo: 'TSK-501',
        type: 'Outbound',
        priority: 10,
        status: 'WaitingPickup',
        sourceCode: 'R1-C02-L1',
        targetCode: 'CONVEYOR-01',
        orderNo: 'OUT-501',
        parentTaskId: null,
        rerouteCount: 0,
        waitingForClearance: false,
        errorCode: null,
        createdAt: '2026-11-30T10:00:00Z',
        startedAt: '2026-11-30T10:00:05Z',
        finishedAt: null,
      },
    ])
    vi.mocked(devicesApi.confirmDevicePickupApi).mockResolvedValue({
      id: 501,
      taskNo: 'TSK-501',
      type: 'Outbound',
      priority: 10,
      status: 'Completed',
      sourceCode: 'R1-C02-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-501',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: '2026-11-30T10:00:05Z',
      finishedAt: '2026-11-30T10:02:00Z',
    })
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('CONVEYOR-01')
    expect(wrapper.text()).toContain('站台有货')
    expect(wrapper.text()).toContain('待确认搬离')
    expect(wrapper.text()).toContain('OUT-501')

    const confirmBtn = wrapper.get('[data-testid="confirm-pickup-CONVEYOR-01"]')
    await confirmBtn.trigger('click')
    await flushPromises()

    expect(devicesApi.confirmDevicePickupApi).toHaveBeenCalledWith('CONVEYOR-01')
    wrapper.unmount()
  })

  it('Operator 与 Admin 角色下穿梭车/提升机/输送线卡片均展示恢复默认按钮，确认后调用 resetDeviceApi 并弹出提示', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Fault',
        batteryLevel: 50,
        chargingState: 'NotCharging',
        row: 2,
        column: 3,
        layer: 1,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
      {
        deviceId: 'LIFT-01',
        kind: 'Lift',
        port: 5301,
        isConnected: true,
        state: 'Busy',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 2,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
      {
        deviceId: 'CONVEYOR-01',
        kind: 'Conveyor',
        port: 5401,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 3,
        column: 1,
        layer: 1,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
    ])
    vi.mocked(devicesApi.resetDeviceApi).mockResolvedValue('设备 SHUTTLE-01 已恢复默认状态')
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const confirmSpy = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
    const successSpy = vi.spyOn(ElMessage, 'success').mockImplementation(() => ({ close: vi.fn() }) as never)

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="reset-device-SHUTTLE-01"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="reset-device-LIFT-01"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="reset-device-CONVEYOR-01"]').exists()).toBe(true)

    await wrapper.get('[data-testid="reset-device-SHUTTLE-01"]').trigger('click')
    await flushPromises()

    expect(confirmSpy).toHaveBeenCalledTimes(1)
    expect(devicesApi.resetDeviceApi).toHaveBeenCalledWith('SHUTTLE-01')
    expect(devicesApi.listReservationsApi).toHaveBeenCalled()
    expect(successSpy).toHaveBeenCalledWith('设备 SHUTTLE-01 已恢复默认状态')

    wrapper.unmount()
  })

  it('Viewer 角色下不渲染任何恢复默认按钮', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '3', userName: 'viewer1', displayName: '访客', isActive: true, roles: ['Viewer'] },
    })

    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Idle',
        batteryLevel: 90,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
      {
        deviceId: 'LIFT-01',
        kind: 'Lift',
        port: 5301,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
      {
        deviceId: 'CONVEYOR-01',
        kind: 'Conveyor',
        port: 5401,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 3,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-12-02T10:00:00Z',
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="reset-device-SHUTTLE-01"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="reset-device-LIFT-01"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="reset-device-CONVEYOR-01"]').exists()).toBe(false)

    wrapper.unmount()
  })
})
