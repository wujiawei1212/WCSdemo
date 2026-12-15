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

export const useDeviceStore = defineStore('devices', () => {
  const devices = ref<DeviceViewDto[]>([])
  const reservations = ref<ReservationViewDto[]>([])
  const alerts = ref<MonitorAlertItem[]>([])
  const lowBatteryThreshold = ref(20)
  const waitingDeviceIds = ref<Set<string>>(new Set())
  const loading = ref(false)
  const realtimeStatus = ref<RealtimeStatus>('disconnected')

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

  async function loadDevices(): Promise<void> {
    loading.value = true
    try {
      devices.value = await listDevicesApi()
    } finally {
      loading.value = false
    }
  }

  async function loadReservations(): Promise<void> {
    reservations.value = await listReservationsApi()
  }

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

  function recordAlert(input: Omit<MonitorAlertItem, 'id'>): void {
    const item: MonitorAlertItem = {
      ...input,
      id: `alert-${++alertSeq}-${Date.now()}`,
    }
    alerts.value = [item, ...alerts.value].slice(0, MAX_ALERTS)
  }

  function clearAlerts(): void {
    alerts.value = []
    waitingDeviceIds.value = new Set()
  }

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

  async function startRealtime(): Promise<void> {
    activeSubscribers++
    const realtime = useRealtime()
    realtimeStatus.value = realtime.status.value

    if (subscribedClient !== realtime && unsubs.length > 0) {
      for (const off of unsubs) off()
      unsubs = []
    }

    if (unsubs.length === 0) {
      subscribedClient = realtime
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

  function stopRealtime(): void {
    activeSubscribers = Math.max(0, activeSubscribers - 1)
    if (activeSubscribers === 0) {
      for (const off of unsubs) off()
      unsubs = []
      subscribedClient = null
    }
  }

  async function clearFault(deviceId: string): Promise<string> {
    const msg = await clearDeviceFaultApi(deviceId)
    await loadDevices()
    return msg
  }

  async function queryStatus(deviceId: string): Promise<string> {
    const msg = await queryDeviceStatusApi(deviceId)
    await loadDevices()
    return msg
  }

  async function resetDevice(deviceId: string): Promise<string> {
    const msg = await resetDeviceApi(deviceId)
    await Promise.all([loadDevices(), loadReservations()])
    return msg
  }

  async function updateConveyorState(
    deviceId: string,
    payload: UpdateConveyorStateRequest,
  ): Promise<string> {
    const msg = await updateConveyorStateApi(deviceId, payload)
    await Promise.all([loadDevices(), loadReservations()])
    return msg
  }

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
