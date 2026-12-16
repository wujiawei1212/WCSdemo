import { computed, effectScope, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import {
  clearDeviceFaultApi,
  listDevicesApi,
  listReservationsApi,
  queryDeviceStatusApi,
  resetDeviceApi,
  updateConveyorStateApi,
  type UpdateConveyorStateRequest,
} from '@/api/devices'
import { listChargingPoliciesApi } from '@/api/settings'
import { useRealtime, type RealtimeClient, type RealtimeStatus } from '@/composables/useRealtime'
import type { DeviceStatusChangedEvent } from '@/types/realtime'
import type { DeviceViewDto, ReservationViewDto } from '@/types/wcs'

/** 实时监控告警流条目 */
export interface MonitorAlertItem {
  id: string
  level: 'info' | 'warning' | 'error'
  title: string
  detail: string
  deviceId?: string
  taskNo?: string
  occurredAt: string
}

const MAX_ALERTS = 50
let alertSeq = 0

/**
 * 全仓设备运行状态与实时监控告警 Pinia 状态存储
 * - 维护设备快照、活跃空间预约、低电量阈值与 SignalR 事件流
 * - 通过订阅引用计数防止多视图挂载时重复绑定监听，并在状态推送中对故障/低电量告警做跃迁去重
 */
export const useDeviceStore = defineStore('devices', () => {
  const devices = ref<DeviceViewDto[]>([])
  const reservations = ref<ReservationViewDto[]>([])
  const alerts = ref<MonitorAlertItem[]>([])
  const lowBatteryThreshold = ref(20)
  const waitingDeviceIds = ref<Set<string>>(new Set())
  const loading = ref(false)
  const realtimeStatus = ref<RealtimeStatus>('disconnected')

  // 多页面（仪表盘/监控大屏/设备管理）共享同一份 SignalR 监听，仅在计数归零时解绑
  let activeSubscribers = 0
  let unsubs: Array<() => void> = []
  let subscribedClient: RealtimeClient | null = null

  const shuttles = computed(() => devices.value.filter((d) => d.kind === 'Shuttle'))
  const lifts = computed(() => devices.value.filter((d) => d.kind === 'Lift'))
  const conveyors = computed(() => devices.value.filter((d) => d.kind === 'Conveyor'))
  const onlineCount = computed(() => devices.value.filter((d) => d.isConnected).length)
  const faultCount = computed(() => devices.value.filter((d) => d.state === 'Fault').length)
  const lowBatteryDevices = computed(() =>
    devices.value.filter(
      (d) =>
        d.kind === 'Shuttle' &&
        d.batteryLevel !== null &&
        d.batteryLevel <= lowBatteryThreshold.value,
    ),
  )

  /** 从后端拉取全仓设备当前状态列表 */
  async function loadDevices(): Promise<void> {
    loading.value = true
    try {
      devices.value = await listDevicesApi()
    } finally {
      loading.value = false
    }
  }

  /** 拉取当前活跃的空间预约记录 */
  async function loadReservations(): Promise<void> {
    reservations.value = await listReservationsApi()
  }

  /** 加载全局充电策略中的低电量阈值（读取失败时保留默认 20%） */
  async function loadLowBatteryThreshold(): Promise<void> {
    try {
      const policies = await listChargingPoliciesApi()
      const globalPolicy = policies.find((p) => !p.deviceId)
      if (globalPolicy) {
        lowBatteryThreshold.value = globalPolicy.lowBatteryThreshold
      }
    } catch {
      // 读取失败保留默认阈值 20%
    }
  }

  /** 追加一条监控告警到队列头部（上限保留最近 50 条） */
  function recordAlert(input: Omit<MonitorAlertItem, 'id'>): void {
    const item: MonitorAlertItem = {
      ...input,
      id: `alert-${++alertSeq}-${Date.now()}`,
    }
    alerts.value = [item, ...alerts.value].slice(0, MAX_ALERTS)
  }

  /** 清空实时告警面板与等待资源设备高亮集合 */
  function clearAlerts(): void {
    alerts.value = []
    waitingDeviceIds.value = new Set()
  }

  /** 将 SignalR 推送的设备状态增量合入本地列表，并触发跃迁去重告警 */
  function applyDeviceStatusChanged(ev: DeviceStatusChangedEvent): void {
    const idx = devices.value.findIndex((d) => d.deviceId === ev.deviceId)
    const prev = idx >= 0 ? devices.value[idx] : undefined
    const isConnected = ev.state !== 'Offline'
    if (prev) {
      const updated: DeviceViewDto = {
        ...prev,
        kind: ev.kind,
        isConnected,
        state: ev.state,
        batteryLevel: ev.batteryLevel,
        chargingState: ev.chargingState,
        row: ev.row,
        column: ev.column,
        layer: ev.layer,
        isLoaded: ev.isLoaded,
        inHoist: ev.inHoist,
        hoistId: ev.hoistId,
        updatedAt: ev.updatedAt,
      }
      devices.value = [
        ...devices.value.slice(0, idx),
        updated,
        ...devices.value.slice(idx + 1),
      ]
    } else {
      devices.value = [
        ...devices.value,
        {
          deviceId: ev.deviceId,
          kind: ev.kind,
          port: 0,
          isConnected,
          state: ev.state,
          batteryLevel: ev.batteryLevel,
          chargingState: ev.chargingState,
          row: ev.row,
          column: ev.column,
          layer: ev.layer,
          isLoaded: ev.isLoaded,
          inHoist: ev.inHoist,
          hoistId: ev.hoistId,
          updatedAt: ev.updatedAt,
        },
      ]
    }

    if (ev.state !== 'Busy') {
      const nextWaiting = new Set(waitingDeviceIds.value)
      if (nextWaiting.delete(ev.deviceId)) {
        waitingDeviceIds.value = nextWaiting
      }
    }

    // 周期性状态上报防刷屏：仅在新进入 Fault 或新进入非充电低电量态时记录告警
    if (ev.state === 'Fault') {
      if (prev?.state !== 'Fault') {
        recordAlert({
          level: 'error',
          title: `设备故障：${ev.deviceId}`,
          detail: `设备进入 Fault 状态，请前往设备管理清障复位`,
          deviceId: ev.deviceId,
          occurredAt: ev.updatedAt,
        })
      }
    } else if (
      ev.kind === 'Shuttle' &&
      ev.batteryLevel !== null &&
      ev.batteryLevel <= lowBatteryThreshold.value &&
      ev.chargingState !== 'Charging'
    ) {
      const enteringLowBattery =
        !prev ||
        prev.chargingState === 'Charging' ||
        prev.batteryLevel === null ||
        prev.batteryLevel > lowBatteryThreshold.value
      if (enteringLowBattery) {
        recordAlert({
          level: 'warning',
          title: `低电量预警：${ev.deviceId}`,
          detail: `当前电量 ${ev.batteryLevel.toFixed(1)}%（阈值 ${lowBatteryThreshold.value}%）`,
          deviceId: ev.deviceId,
          occurredAt: ev.updatedAt,
        })
      }
    }
  }

  /** 启动或复用 SignalR 实时监控订阅（引用计数 +1，防止重复绑定同一客户端） */
  async function startRealtime(): Promise<void> {
    activeSubscribers++
    const realtime = useRealtime()
    realtimeStatus.value = realtime.status.value

    // 若单例客户端已重建（例如登出重登后），先清理旧实例上遗留的退订句柄
    if (subscribedClient !== realtime && unsubs.length > 0) {
      for (const off of unsubs) off()
      unsubs = []
    }

    if (unsubs.length === 0) {
      subscribedClient = realtime
      // 使用独立 detached effectScope 托管 watch，防止首个订阅组件卸载时连带销毁全局状态同步
      const statusScope = effectScope(true)
      statusScope.run(() => {
        watch(
          () => realtime.status.value,
          (next) => {
            realtimeStatus.value = next
          },
        )
      })
      unsubs = [
        () => statusScope.stop(),
        realtime.on('DeviceStatusChanged', (ev) => {
          applyDeviceStatusChanged(ev)
        }),
        realtime.on('TaskWaiting', (ev) => {
          const next = new Set(waitingDeviceIds.value)
          next.add(ev.deviceId)
          waitingDeviceIds.value = next
          recordAlert({
            level: 'warning',
            title: `等待预约：${ev.taskNo}`,
            detail: `${ev.deviceId} 等待资源 ${ev.resourceKey} 已 ${ev.waitedSeconds}s`,
            deviceId: ev.deviceId,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('TaskRerouted', (ev) => {
          const next = new Set(waitingDeviceIds.value)
          if (ev.succeeded) next.delete(ev.deviceId)
          waitingDeviceIds.value = next
          recordAlert({
            level: ev.succeeded ? 'info' : 'error',
            title: ev.succeeded ? `超时改道成功：${ev.taskNo}` : `改道失败告警：${ev.taskNo}`,
            detail: `${ev.deviceId} 第 ${ev.rerouteCount} 次改道：${ev.detail}`,
            deviceId: ev.deviceId,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('TaskFailed', (ev) => {
          recordAlert({
            level: 'error',
            title: `任务失败：${ev.taskNo}`,
            detail: `错误码：${ev.errorCode || 'UNKNOWN'}`,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('RelocationCreated', (ev) => {
          recordAlert({
            level: 'info',
            title: `${ev.taskType === 'Restore' ? '恢复任务创建' : '清障任务创建'}：${ev.childTaskNo}`,
            // 优先展示可读父任务号，旧版推送缺失时回退为内部数字 ID
            detail: `${ev.sourceCode} → ${ev.targetCode}（父任务 ${ev.parentTaskNo || `#${ev.parentTaskId}`}）`,
            taskNo: ev.childTaskNo,
            occurredAt: ev.occurredAt,
          })
        }),
      ]
    }

    try {
      await realtime.connect()
    } catch {
      // 网络断开时由 SignalR 自动重连或用户手动刷新兜底
    } finally {
      if (activeSubscribers > 0 && subscribedClient === realtime) {
        realtimeStatus.value = realtime.status.value
      }
    }
  }

  /** 释放一次实时监控订阅（当引用计数归零时解绑全部 SignalR 监听） */
  function stopRealtime(): void {
    activeSubscribers = Math.max(0, activeSubscribers - 1)
    if (activeSubscribers === 0) {
      for (const off of unsubs) off()
      unsubs = []
      subscribedClient = null
    }
  }

  /** 下发设备清除故障指令并刷新设备列表 */
  async function clearFault(deviceId: string): Promise<string> {
    const msg = await clearDeviceFaultApi(deviceId)
    await loadDevices()
    return msg
  }

  /** 主动查询单台设备状态并刷新设备列表 */
  async function queryStatus(deviceId: string): Promise<string> {
    const msg = await queryDeviceStatusApi(deviceId)
    await loadDevices()
    return msg
  }

  /** 复位设备状态并同步刷新设备与空间预约视图 */
  async function resetDevice(deviceId: string): Promise<string> {
    const msg = await resetDeviceApi(deviceId)
    await Promise.all([loadDevices(), loadReservations()])
    return msg
  }

  /** 手动设置输送线状态并刷新设备与预约视图 */
  async function updateConveyorState(
    deviceId: string,
    payload: UpdateConveyorStateRequest,
  ): Promise<string> {
    const msg = await updateConveyorStateApi(deviceId, payload)
    await Promise.all([loadDevices(), loadReservations()])
    return msg
  }

  /** 登出或账号切换时重置全部实时状态、订阅句柄与告警队列 */
  function reset(): void {
    for (const off of unsubs) off()
    unsubs = []
    subscribedClient = null
    activeSubscribers = 0
    devices.value = []
    reservations.value = []
    alerts.value = []
    lowBatteryThreshold.value = 20
    waitingDeviceIds.value = new Set()
    loading.value = false
    realtimeStatus.value = 'disconnected'
  }

  return {
    devices,
    reservations,
    alerts,
    lowBatteryThreshold,
    waitingDeviceIds,
    loading,
    realtimeStatus,
    shuttles,
    lifts,
    conveyors,
    onlineCount,
    faultCount,
    lowBatteryDevices,
    loadDevices,
    loadReservations,
    loadLowBatteryThreshold,
    startRealtime,
    stopRealtime,
    applyDeviceStatusChanged,
    clearFault,
    queryStatus,
    resetDevice,
    updateConveyorState,
    recordAlert,
    clearAlerts,
    reset,
  }
})
