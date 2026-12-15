import { describe, it, expect, vi, beforeEach } from 'vitest'
import { effectScope, nextTick, ref } from 'vue'
import { createPinia, setActivePinia } from 'pinia'
import { useDeviceStore } from '@/stores/devices'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'
import type { RealtimeClient, RealtimeStatus } from '@/composables/useRealtime'

interface MockRealtimeControl {
  client: RealtimeClient
  handlers: Map<string, Set<(payload: unknown) => void>>
  statusRef: ReturnType<typeof ref<RealtimeStatus>>
  connectMock: ReturnType<typeof vi.fn<() => Promise<void>>>
  offSpy: ReturnType<typeof vi.fn>
}

function createMockRealtimeControl(): MockRealtimeControl {
  const handlers = new Map<string, Set<(payload: unknown) => void>>()
  const statusRef = ref<RealtimeStatus>('disconnected')
  const offSpy = vi.fn()
  const connectMock = vi.fn(async () => {
    statusRef.value = 'connected'
  })

  const client: RealtimeClient = {
    status: statusRef,
    connect: connectMock,
    disconnect: vi.fn(async () => {
      statusRef.value = 'disconnected'
    }),
    on: (event, handler) => {
      const key = String(event)
      if (!handlers.has(key)) {
        handlers.set(key, new Set())
      }
      const wrapped = handler as unknown as (payload: unknown) => void
      handlers.get(key)!.add(wrapped)
      return () => {
        offSpy(key)
        handlers.get(key)?.delete(wrapped)
      }
    },
  }

  return { client, handlers, statusRef, connectMock, offSpy }
}

let activeRealtime = createMockRealtimeControl()

vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => activeRealtime.client,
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
    activeRealtime = createMockRealtimeControl()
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
        chargeInterruptibleThreshold: 50,
        idleChargeTriggerThreshold: 70,
        idleChargeDelayMinutes: 10,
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

    expect(activeRealtime.connectMock).toHaveBeenCalledTimes(2)
    expect(store.realtimeStatus).toBe('connected')

    activeRealtime.handlers.get('TaskWaiting')?.forEach((fn) =>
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

    activeRealtime.handlers.get('TaskRerouted')?.forEach((fn) =>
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

    activeRealtime.handlers.get('TaskFailed')?.forEach((fn) =>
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

    activeRealtime.handlers.get('RelocationCreated')?.forEach((fn) =>
      fn({
        parentTaskId: 11,
        parentTaskNo: 'T-11',
        childTaskId: 12,
        childTaskNo: 'T-12',
        taskType: 'Clearance',
        sourceCode: 'A-1-1',
        targetCode: 'B-1-1',
        occurredAt: '2026-11-30T10:03:10Z',
      }),
    )
    expect(store.alerts[0].title).toBe('清障任务创建：T-12')
    expect(store.alerts[0].detail).toBe('A-1-1 → B-1-1（父任务 T-11）')

    activeRealtime.handlers.get('RelocationCreated')?.forEach((fn) =>
      fn({
        parentTaskId: 11,
        parentTaskNo: null,
        childTaskId: 13,
        childTaskNo: 'T-13',
        taskType: 'Restore',
        sourceCode: 'B-1-1',
        targetCode: 'A-1-1',
        occurredAt: '2026-11-30T10:03:20Z',
      }),
    )
    expect(store.alerts[0].title).toBe('恢复任务创建：T-13')
    expect(store.alerts[0].detail).toBe('B-1-1 → A-1-1（父任务 #11）')

    // 第一次 stopRealtime 仍有 1 个订阅者，监听保持活跃
    store.stopRealtime()
    expect(activeRealtime.handlers.get('TaskFailed')?.size).toBe(1)

    // 第二次 stopRealtime 后归零释放全部监听
    store.stopRealtime()
    expect(activeRealtime.handlers.get('TaskFailed')?.size).toBe(0)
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

    activeRealtime.statusRef.value = 'reconnecting'
    await nextTick()
    expect(store.realtimeStatus).toBe('reconnecting')

    activeRealtime.statusRef.value = 'connected'
    await nextTick()
    expect(store.realtimeStatus).toBe('connected')

    // 第二个组件卸载：全部释放后不再同步
    scope2.stop()
    store.stopRealtime()

    activeRealtime.statusRef.value = 'disconnected'
    await nextTick()
    expect(store.realtimeStatus).toBe('connected')
  })

  it('disconnectRealtime 替换客户端后 startRealtime 卸载旧监听并重绑新客户端，且 reset 复位阈值与 loading', async () => {
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 35,
        criticalBatteryThreshold: 15,
        chargeInterruptibleThreshold: 50,
        idleChargeTriggerThreshold: 70,
        idleChargeDelayMinutes: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
    ])

    const store = useDeviceStore()
    await store.loadLowBatteryThreshold()
    expect(store.lowBatteryThreshold).toBe(35)
    store.loading = true

    const firstClient = activeRealtime
    await store.startRealtime()
    expect(firstClient.handlers.get('TaskFailed')?.size).toBe(1)

    // 模拟 disconnectRealtime() 后单例客户端被替换
    const secondClient = createMockRealtimeControl()
    activeRealtime = secondClient

    await store.startRealtime()

    // 旧客户端监听已全部卸载，新客户端已绑定监听与状态同步
    expect(firstClient.offSpy).toHaveBeenCalledTimes(5)
    expect(firstClient.handlers.get('TaskFailed')?.size).toBe(0)
    expect(secondClient.handlers.get('TaskFailed')?.size).toBe(1)
    expect(store.realtimeStatus).toBe('connected')

    // 旧客户端触发事件不再污染 store，新客户端状态变化正常同步
    firstClient.handlers.get('TaskFailed')?.forEach((fn) =>
      fn({
        taskId: 99,
        taskNo: 'T-STALE',
        taskType: 'Outbound',
        status: 'Failed',
        errorCode: 'STALE',
        occurredAt: '2026-11-30T10:05:00Z',
      }),
    )
    expect(store.alerts).toHaveLength(0)

    secondClient.statusRef.value = 'reconnecting'
    await nextTick()
    expect(store.realtimeStatus).toBe('reconnecting')

    // reset 清空全部跨会话状态，包括 lowBatteryThreshold 与 loading
    store.reset()
    expect(store.lowBatteryThreshold).toBe(20)
    expect(store.loading).toBe(false)
    expect(store.realtimeStatus).toBe('disconnected')
    expect(secondClient.handlers.get('TaskFailed')?.size).toBe(0)

    // 在 connect 挂起期间被 reset，resolve 后不得回写旧客户端状态
    const thirdClient = createMockRealtimeControl()
    let resolveThirdConnect!: () => void
    thirdClient.connectMock.mockImplementationOnce(
      () =>
        new Promise<void>((resolve) => {
          resolveThirdConnect = () => {
            thirdClient.statusRef.value = 'connected'
            resolve()
          }
        }),
    )
    activeRealtime = thirdClient
    const pendingStart = store.startRealtime()
    store.reset()
    resolveThirdConnect()
    await pendingStart
    expect(store.realtimeStatus).toBe('disconnected')
  })

  it('周期性状态上报每次刷新 updatedAt，但持续 Fault 与持续低电量仅首次记录告警，充电后再次低电量可重新告警', async () => {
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
        updatedAt: '2026-12-08T10:00:00Z',
      },
    ])

    const store = useDeviceStore()
    await store.loadDevices()

    // 1. 新进入 Fault：记录 1 条故障告警并刷新 updatedAt
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Fault',
      batteryLevel: 79,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:05Z',
    })
    expect(store.shuttles[0].updatedAt).toBe('2026-12-08T10:00:05Z')
    expect(store.alerts).toHaveLength(1)
    expect(store.alerts[0].title).toContain('设备故障')

    // 2. 5 秒后再次上报 Fault（状态未变）：刷新 updatedAt，不重复记录告警
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Fault',
      batteryLevel: 15,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:10Z',
    })
    expect(store.shuttles[0].updatedAt).toBe('2026-12-08T10:00:10Z')
    expect(store.alerts).toHaveLength(1)

    // 3. 复位恢复正常高电量
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Idle',
      batteryLevel: 60,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:15Z',
    })
    expect(store.alerts).toHaveLength(1)

    // 4. 新进入非充电低电量态：记录 1 条低电量预警
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Idle',
      batteryLevel: 18,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:20Z',
    })
    expect(store.shuttles[0].updatedAt).toBe('2026-12-08T10:00:20Z')
    expect(store.alerts).toHaveLength(2)
    expect(store.alerts[0].title).toContain('低电量预警')

    // 5. 5 秒后继续处于非充电低电量态（待机继续掉电）：刷新 updatedAt，不重复记录告警
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Idle',
      batteryLevel: 17.5,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:25Z',
    })
    expect(store.shuttles[0].updatedAt).toBe('2026-12-08T10:00:25Z')
    expect(store.alerts).toHaveLength(2)

    // 6. 进入充电态，随后再次脱离充电并处于低电量态：可重新触发低电量预警
    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Charging',
      batteryLevel: 19,
      chargingState: 'Charging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:30Z',
    })
    expect(store.alerts).toHaveLength(2)

    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Idle',
      batteryLevel: 19,
      chargingState: 'NotCharging',
      row: 1,
      column: 1,
      layer: 1,
      isLoaded: false,
      inHoist: false,
      hoistId: null,
      updatedAt: '2026-12-08T10:00:35Z',
    })
    expect(store.shuttles[0].updatedAt).toBe('2026-12-08T10:00:35Z')
    expect(store.alerts).toHaveLength(3)
    expect(store.alerts[0].title).toContain('低电量预警')
  })
})
