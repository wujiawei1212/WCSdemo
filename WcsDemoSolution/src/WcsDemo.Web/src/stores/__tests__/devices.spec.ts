import { describe, it, expect, vi, beforeEach } from 'vitest'
import { effectScope, nextTick, ref } from 'vue'
import { createPinia, setActivePinia } from 'pinia'
import { useDeviceStore } from '@/stores/devices'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'
import type { RealtimeStatus } from '@/composables/useRealtime'

const realtimeHandlers = new Map<string, Set<(payload: unknown) => void>>()
const realtimeStatusRef = ref<RealtimeStatus>('disconnected')
const connectMock = vi.fn(async () => {
  realtimeStatusRef.value = 'connected'
})

vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: realtimeStatusRef,
    connect: connectMock,
    disconnect: vi.fn(),
    on: (event: string, handler: (payload: unknown) => void) => {
      if (!realtimeHandlers.has(event)) {
        realtimeHandlers.set(event, new Set())
      }
      realtimeHandlers.get(event)!.add(handler)
      return () => {
        realtimeHandlers.get(event)?.delete(handler)
      }
    },
  }),
}))

vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
}))

vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
}))

describe('useDeviceStore 实时设备与告警状态', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    realtimeHandlers.clear()
    realtimeStatusRef.value = 'disconnected'
  })

  it('加载设备快照后能增量合并 DeviceStatusChanged 并识别低电量与故障统计', async () => {
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Idle',
        batteryLevel: 80,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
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
        column: 2,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 20,
        criticalBatteryThreshold: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
    ])

    const store = useDeviceStore()
    await store.loadDevices()
    await store.loadLowBatteryThreshold()

    expect(store.shuttles).toHaveLength(1)
    expect(store.lifts).toHaveLength(1)
    expect(store.lowBatteryDevices).toHaveLength(0)

    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Fault',
      batteryLevel: 15,
      chargingState: 'NotCharging',
      row: 1,
      column: 2,
      layer: 2,
      isLoaded: true,
      inHoist: true,
      hoistId: 'LIFT-01',
      updatedAt: '2026-11-30T10:01:00Z',
    })

    expect(store.faultCount).toBe(1)
    expect(store.lowBatteryDevices.map((d) => d.deviceId)).toEqual(['SHUTTLE-01'])
    expect(store.shuttles[0].isLoaded).toBe(true)
    expect(store.shuttles[0].inHoist).toBe(true)
    expect(store.shuttles[0].hoistId).toBe('LIFT-01')
  })

  it('告警流自动截断保留最新 50 条', () => {
    const store = useDeviceStore()
    for (let i = 1; i <= 55; i++) {
      store.recordAlert({
        level: 'warning',
        title: `告警-${i}`,
        detail: `详情-${i}`,
        occurredAt: `2026-11-30T10:00:${String(i % 60).padStart(2, '0')}Z`,
      })
    }
    expect(store.alerts).toHaveLength(50)
    expect(store.alerts[0].title).toBe('告警-55')
  })

  it('startRealtime/stopRealtime 引用计数管理订阅并处理任务告警事件', async () => {
    const store = useDeviceStore()
    await store.startRealtime()
    await store.startRealtime()

    expect(connectMock).toHaveBeenCalledTimes(2)
    expect(store.realtimeStatus).toBe('connected')

    realtimeHandlers.get('TaskWaiting')?.forEach((fn) =>
      fn({
        taskId: 10,
        taskNo: 'T-10',
        deviceId: 'SHUTTLE-01',
        resourceKey: 'Cell:1-1-1',
        waitedSeconds: 12,
        occurredAt: '2026-11-30T10:02:00Z',
      }),
    )
    expect(store.waitingDeviceIds.has('SHUTTLE-01')).toBe(true)
    expect(store.alerts[0].title).toBe('等待预约：T-10')

    realtimeHandlers.get('TaskRerouted')?.forEach((fn) =>
      fn({
        taskId: 10,
        taskNo: 'T-10',
        deviceId: 'SHUTTLE-01',
        rerouteCount: 1,
        succeeded: true,
        detail: '已切换替代库位',
        occurredAt: '2026-11-30T10:02:30Z',
      }),
    )
    expect(store.waitingDeviceIds.has('SHUTTLE-01')).toBe(false)
    expect(store.alerts[0].title).toBe('超时改道成功：T-10')

    realtimeHandlers.get('TaskFailed')?.forEach((fn) =>
      fn({
        taskId: 11,
        taskNo: 'T-11',
        taskType: 'Outbound',
        status: 'Failed',
        errorCode: 'ERR_TIMEOUT',
        occurredAt: '2026-11-30T10:03:00Z',
      }),
    )
    expect(store.alerts[0].level).toBe('error')

    realtimeHandlers.get('RelocationCreated')?.forEach((fn) =>
      fn({
        parentTaskId: 11,
        childTaskId: 12,
        childTaskNo: 'T-12',
        taskType: 'Clearance',
        sourceCode: 'A-1-1',
        targetCode: 'B-1-1',
        occurredAt: '2026-11-30T10:03:10Z',
      }),
    )
    expect(store.alerts[0].title).toBe('清障任务创建：T-12')

    // 第一次 stopRealtime 仍有 1 个订阅者，监听保持活跃
    store.stopRealtime()
    expect(realtimeHandlers.get('TaskFailed')?.size).toBe(1)

    // 第二次 stopRealtime 后归零释放全部监听
    store.stopRealtime()
    expect(realtimeHandlers.get('TaskFailed')?.size).toBe(0)
  })

  it('支持清障、查状态并刷新设备列表以及 reset 重置', async () => {
    vi.mocked(devicesApi.clearDeviceFaultApi).mockResolvedValue('清障成功')
    vi.mocked(devicesApi.queryDeviceStatusApi).mockResolvedValue('状态已刷新')
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([
      {
        resourceKey: 'Cell:1-1-1',
        resourceType: 'Cell',
        deviceId: 'SHUTTLE-01',
        taskId: 1,
        kind: 'Physical',
        direction: 'Inbound',
        acquiredAt: '2026-11-30T10:00:00Z',
      },
    ])

    const store = useDeviceStore()
    await store.loadReservations()
    expect(store.reservations).toHaveLength(1)

    expect(await store.clearFault('SHUTTLE-01')).toBe('清障成功')
    expect(await store.queryStatus('SHUTTLE-01')).toBe('状态已刷新')
    expect(devicesApi.listDevicesApi).toHaveBeenCalledTimes(2)

    store.recordAlert({
      level: 'info',
      title: '测试',
      detail: '详情',
      occurredAt: '2026-11-30T10:00:00Z',
    })
    store.reset()
    expect(store.devices).toHaveLength(0)
    expect(store.reservations).toHaveLength(0)
    expect(store.alerts).toHaveLength(0)
    expect(store.realtimeStatus).toBe('disconnected')
  })

  it('首个订阅者所在的 effectScope 销毁后，只要仍有活跃订阅者，realtimeStatus 仍持续同步', async () => {
    const store = useDeviceStore()
    const scope1 = effectScope()
    const scope2 = effectScope()

    await scope1.run(() => store.startRealtime())
    await scope2.run(() => store.startRealtime())
    expect(store.realtimeStatus).toBe('connected')

    // 第一个组件卸载：销毁其 effectScope 并调用 stopRealtime
    scope1.stop()
    store.stopRealtime()

    realtimeStatusRef.value = 'reconnecting'
    await nextTick()
    expect(store.realtimeStatus).toBe('reconnecting')

    realtimeStatusRef.value = 'connected'
    await nextTick()
    expect(store.realtimeStatus).toBe('connected')

    // 第二个组件卸载：全部释放后不再同步
    scope2.stop()
    store.stopRealtime()

    realtimeStatusRef.value = 'disconnected'
    await nextTick()
    expect(store.realtimeStatus).toBe('connected')
  })
})
