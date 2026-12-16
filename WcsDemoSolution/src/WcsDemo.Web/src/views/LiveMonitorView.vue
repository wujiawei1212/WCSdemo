<script setup lang="ts">
/**
 * 仓库实时监控大屏页面。
 * 职责：基于 WarehouseCanvas 渲染多楼层实时二维数字孪生画布，叠加库位占用/锁定/预留状态、暂存缓冲位托盘计数、设备实时坐标/电量/故障/待搬离状态及资源预约高亮，并在右侧边栏提供待搬离提醒、选中详情、设备列表与实时告警。
 * 实时生命周期：挂载时加载当前已发布布局（404 引导前往建模器）、库位、容器、WaitingPickup 任务、设备与资源预约快照；启动 deviceStore SignalR 订阅并监听 TaskProgress / TaskWaiting / TaskCompleted / LayoutPublished 事件，同时开启 5 秒周期定时器在开启「显示预约路径」时轮询资源预约；卸载时清理定时器、解绑事件并通过 stopRealtime 释放连接引用。
 * 权限边界：所有已登录角色可只读监控与切换楼层；仅 isOperatorOrAbove 可对选中库位执行「修改库位」人工修正、对选中输送线执行「修改站台状态」、对故障设备发送「清故障复位」及执行「确认已搬离」。
 */
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { getCurrentLayoutApi } from '@/api/layouts'
import { listLocationsApi, updateLocationManualApi } from '@/api/locations'
import { listContainersApi } from '@/api/inventory'
import { listItemsApi } from '@/api/items'
import { confirmTaskPickupApi, listTasksApi } from '@/api/tasks'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { useRealtime } from '@/composables/useRealtime'
import { useAuth } from '@/composables/useAuth'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import type {
  CanvasLiveDevice,
  CanvasLocationOverlay,
  CanvasReservationOverlay,
} from '@/components/warehouse-canvas/types'
import { ApiError } from '@/types/api'
import type { PublishedLayoutModel } from '@/types/layout'
import type { TransferTaskDto } from '@/types/wcs'
import type { ContainerViewDto, ItemDto, LocationDto, LocationStatus } from '@/types/wms'
import type { SelectedCellCoord } from '@/stores/layout'
import {
  DEVICE_KIND_LABELS,
  DEVICE_STATE_META,
  LOCATION_STATUS_META,
  formatDateTime,
  formatDeviceLocation,
  parseReservationResourceKey,
} from '@/utils/formatters'

const router = useRouter()
const authStore = useAuthStore()
const deviceStore = useDeviceStore()
const { isOperatorOrAbove } = useAuth()

const layout = ref<PublishedLayoutModel | null>(null)
const layoutNotPublished = ref(false)
const loading = ref(false)
const currentLayer = ref(1)
const showReservations = ref(true)
const locations = ref<LocationDto[]>([])
const containers = ref<ContainerViewDto[]>([])
const waitingPickupTasks = ref<TransferTaskDto[]>([])
const confirmingTaskId = ref<number | null>(null)
const selectedCell = ref<SelectedCellCoord | null>(null)
const selectedDeviceId = ref<string | null>(null)

// 人工恢复编辑弹窗状态
const items = ref<ItemDto[]>([])
const itemsLoaded = ref(false)
const itemsLoading = ref(false)

const locationDialogOpen = ref(false)
const locationSubmitting = ref(false)
const locationForm = reactive({
  status: 'Free' as LocationStatus,
  containerBarcode: '',
  itemId: null as number | null,
  quantity: 1,
  batchNo: '',
  remark: '',
})

const conveyorDialogOpen = ref(false)
const conveyorSubmitting = ref(false)
const conveyorForm = reactive({
  state: 'Idle' as 'Idle' | 'Fault',
  isLoaded: false,
})

const locationStatusOptions: Array<{ value: LocationStatus; label: string }> = [
  { value: 'Free', label: '空闲 (Free)' },
  { value: 'Occupied', label: '占用 (Occupied)' },
  { value: 'Locked', label: '锁定 (Locked)' },
  { value: 'Reserved', label: '预留 (Reserved)' },
  { value: 'Disabled', label: '禁用 (Disabled)' },
]

let extraUnsubs: Array<() => void> = []
let refreshTimer: ReturnType<typeof setInterval> | null = null
let isUnmounted = false
let realtimeStarted = false

const currentLayerCells = computed(() => {
  if (!layout.value) return []
  return layout.value.cells.filter((c) => c.layer === currentLayer.value)
})

/**
 * 计算当前楼层的画布状态叠层（库位状态条码 + 暂存缓冲位占用徽标）。
 * 暂存区托盘优先按 buffer.id === container.stagingBufferId 精确归属本层缓冲位；
 * 仅当布局缓冲位缺少主键（兼容历史单测夹具）时，再回退到按原库位楼层与索引分发。
 */
const locationOverlays = computed<CanvasLocationOverlay[]>(() => {
  const overlays: CanvasLocationOverlay[] = []
  const containerByLocId = new Map<number, ContainerViewDto>()
  const locationLayerById = new Map(locations.value.map((l) => [l.id, l.layer]))
  const bufferById = new Map<number, PublishedLayoutModel['buffers'][number]>()
  for (const b of layout.value?.buffers ?? []) {
    if (b.id != null) bufferById.set(b.id, b)
  }
  const exactBufferCounts = new Map<number, number>()
  const fallbackStagedByBufferCount = new Map<number, number>()

  for (const c of containers.value) {
    if (c.locationId != null) containerByLocId.set(c.locationId, c)
    if (c.status === 'Staged' && c.stagingBufferId != null) {
      const matchedBuffer = bufferById.get(c.stagingBufferId)
      if (matchedBuffer) {
        if (matchedBuffer.layer === currentLayer.value) {
          exactBufferCounts.set(
            c.stagingBufferId,
            (exactBufferCounts.get(c.stagingBufferId) ?? 0) + 1,
          )
        }
      } else if (
        bufferById.size === 0 &&
        c.originalLocationId != null &&
        locationLayerById.get(c.originalLocationId) === currentLayer.value
      ) {
        fallbackStagedByBufferCount.set(
          c.stagingBufferId,
          (fallbackStagedByBufferCount.get(c.stagingBufferId) ?? 0) + 1,
        )
      }
    }
  }

  for (const loc of locations.value) {
    if (loc.layer !== currentLayer.value) continue
    overlays.push({
      row: loc.row,
      column: loc.column,
      status: loc.status,
      containerBarcode: containerByLocId.get(loc.id)?.barcode,
    })
  }

  // 优先按真实缓冲位主键精确绑定本层暂存计数，避免多缓冲位恢复顺序导致徽标漂移
  if (exactBufferCounts.size > 0) {
    const orderedExactEntries = Array.from(exactBufferCounts.entries())
      .map(([bufferId, occupiedCount]) => ({ buffer: bufferById.get(bufferId)!, occupiedCount }))
      .sort(
        (a, b) =>
          a.buffer.row - b.buffer.row ||
          a.buffer.column - b.buffer.column ||
          a.buffer.code.localeCompare(b.buffer.code),
      )

    for (const { buffer, occupiedCount } of orderedExactEntries) {
      if (occupiedCount <= 0) continue
      overlays.push({
        row: buffer.row,
        column: buffer.column,
        status: 'Reserved',
        bufferOccupiedCount: occupiedCount,
      })
    }
  } else if (layout.value && fallbackStagedByBufferCount.size > 0) {
    // 兼容无 id 的历史单测夹具：按排序后缓冲位索引确定性分发与累加
    const layerBuffers = layout.value.buffers
      .filter((b) => b.layer === currentLayer.value)
      .slice()
      .sort((a, b) => a.row - b.row || a.column - b.column || a.code.localeCompare(b.code))

    if (layerBuffers.length > 0) {
      const countByTargetIndex = new Map<number, number>()
      const sortedBufferIds = Array.from(fallbackStagedByBufferCount.keys()).sort((a, b) => a - b)

      sortedBufferIds.forEach((bufferId, idx) => {
        const targetIdx = idx % layerBuffers.length
        const count = fallbackStagedByBufferCount.get(bufferId) ?? 0
        countByTargetIndex.set(targetIdx, (countByTargetIndex.get(targetIdx) ?? 0) + count)
      })

      for (const [targetIdx, occupiedCount] of countByTargetIndex.entries()) {
        if (occupiedCount <= 0) continue
        const targetBuf = layerBuffers[targetIdx]
        overlays.push({
          row: targetBuf.row,
          column: targetBuf.column,
          status: 'Reserved',
          bufferOccupiedCount: occupiedCount,
        })
      }
    }
  }

  return overlays
})

const waitingPickupByConveyor = computed(() => {
  const map = new Map<string, TransferTaskDto>()
  for (const task of waitingPickupTasks.value) {
    if (task.targetCode) {
      map.set(task.targetCode.toUpperCase(), task)
    }
  }
  return map
})

const layoutDeviceById = computed(() => {
  const map = new Map<string, PublishedLayoutModel['devices'][number]>()
  for (const dev of layout.value?.devices ?? []) {
    map.set(dev.deviceId.toUpperCase(), dev)
  }
  return map
})

function formatConveyorCoord(deviceId: string): string {
  const dev = layoutDeviceById.value.get(deviceId.toUpperCase())
  return dev ? `${dev.layer}层 R${dev.row}-C${dev.column}` : ''
}

function getConveyorWaitingTask(deviceId: string): TransferTaskDto | null {
  return waitingPickupByConveyor.value.get(deviceId.toUpperCase()) ?? null
}

/** 将设备实时遥测与低电量、等待告警及输送线待搬离标记合成为画布渲染模型；缺少实时坐标时回落布局静态坐标 */
const liveDevices = computed<CanvasLiveDevice[]>(() => {
  if (!layout.value) return []
  return deviceStore.devices.map((d) => {
    const spec = layoutDeviceById.value.get(d.deviceId.toUpperCase())
    const isLow =
      d.kind === 'Shuttle' &&
      d.batteryLevel !== null &&
      d.batteryLevel <= deviceStore.lowBatteryThreshold
    return {
      deviceId: d.deviceId,
      kind: d.kind,
      state: d.state,
      row: d.row ?? spec?.row ?? 1,
      column: d.column ?? spec?.column ?? 1,
      layer: d.layer ?? spec?.layer ?? 1,
      batteryLevel: d.batteryLevel,
      chargingState: d.chargingState,
      isLoaded: d.isLoaded,
      inHoist: d.inHoist,
      hoistId: d.hoistId,
      hoistLayer: d.kind === 'Lift' ? (d.layer ?? 1) : null,
      isLowBattery: isLow,
      isWaitingAlert: deviceStore.waitingDeviceIds.has(d.deviceId),
      waitingPickup:
        d.kind === 'Conveyor' && waitingPickupByConveyor.value.has(d.deviceId.toUpperCase()),
    }
  })
})

/** 解析后端资源预约键（Cell / Buffer / ChargingStation / ConveyorPort / HoistAccess）并过滤映射到当前楼层高亮坐标 */
const currentLayerReservations = computed<CanvasReservationOverlay[]>(() => {
  if (!layout.value) return []
  const list: CanvasReservationOverlay[] = []
  for (const res of deviceStore.reservations) {
    const parsed = parseReservationResourceKey(res.resourceKey)
    if (!parsed) continue
    if ((parsed.type === 'Cell' || parsed.type === 'Buffer') && parsed.layer === currentLayer.value) {
      list.push({
        row: parsed.row,
        column: parsed.column,
        deviceId: res.deviceId,
        kind: res.kind,
      })
    } else if (parsed.type === 'ChargingStation' && parsed.layer === currentLayer.value) {
      if (parsed.row != null && parsed.column != null) {
        list.push({
          row: parsed.row,
          column: parsed.column,
          deviceId: res.deviceId,
          kind: 'Exclusive',
        })
      } else {
        const station = layout.value.chargingStations.find((s) => s.layer === currentLayer.value)
        if (station) {
          list.push({
            row: station.row,
            column: station.column,
            deviceId: res.deviceId,
            kind: 'Exclusive',
          })
        }
      }
    } else if (parsed.type === 'ConveyorPort') {
      const conveyor = layout.value.devices.find(
        (d) => d.kind === 'Conveyor' && d.deviceId.toUpperCase() === parsed.deviceId.toUpperCase(),
      )
      if (conveyor && conveyor.layer === currentLayer.value) {
        list.push({
          row: conveyor.row,
          column: conveyor.column,
          deviceId: res.deviceId,
          kind: 'Exclusive',
        })
      }
    } else if (parsed.type === 'HoistAccess' && parsed.layer === currentLayer.value) {
      const lift = layout.value.devices.find(
        (d) => d.kind === 'Lift' && d.deviceId.toUpperCase() === parsed.hoistId.toUpperCase(),
      )
      if (lift) {
        list.push({
          row: lift.row,
          column: lift.column,
          deviceId: res.deviceId,
          kind: 'Exclusive',
        })
      }
    }
  }
  return list
})

const selectedDevice = computed(() =>
  selectedDeviceId.value
    ? deviceStore.devices.find((d) => d.deviceId === selectedDeviceId.value) ?? null
    : null,
)

/** 兼容用户点击画布输送线单元格或直接点击设备图标两种选中方式，统一识别当前选中输送线 */
const selectedConveyorDevice = computed(() => {
  if (selectedDevice.value?.kind === 'Conveyor') {
    return selectedDevice.value
  }
  const cell = selectedCell.value
  if (!cell || !layout.value) return null
  const layoutConveyor = layout.value.devices.find(
    (d) =>
      d.kind === 'Conveyor' &&
      d.layer === cell.layer &&
      d.row === cell.row &&
      d.column === cell.column,
  )
  if (!layoutConveyor) return null
  return (
    deviceStore.devices.find(
      (d) => d.deviceId.toUpperCase() === layoutConveyor.deviceId.toUpperCase(),
    ) ?? null
  )
})

const activeSelectedDevice = computed(() => selectedDevice.value ?? selectedConveyorDevice.value)

const selectedDeviceWaitingTask = computed(() => {
  const dev = activeSelectedDevice.value
  if (!dev || dev.kind !== 'Conveyor') return null
  return waitingPickupByConveyor.value.get(dev.deviceId.toUpperCase()) ?? null
})

const locationNeedsContainer = computed(
  () => locationForm.status === 'Occupied' || locationForm.status === 'Reserved',
)

const selectedLocation = computed(() => {
  const cell = selectedCell.value
  if (!cell) return null
  return (
    locations.value.find(
      (l) => l.layer === cell.layer && l.row === cell.row && l.column === cell.column,
    ) ?? null
  )
})

const selectedContainer = computed(() => {
  const loc = selectedLocation.value
  if (!loc) return null
  return containers.value.find((c) => c.locationId === loc.id) ?? null
})

const realtimeTag = computed(() => {
  const s = deviceStore.realtimeStatus
  if (s === 'connected') return { label: '实时推送已连接', type: 'success' as const }
  if (s === 'reconnecting' || s === 'connecting') return { label: '连接中...', type: 'warning' as const }
  return { label: '实时未连接', type: 'info' as const }
})

function shuttlesOnLayer(layer: number): number {
  return deviceStore.shuttles.filter((d) => d.layer === layer).length
}

function liftsAtLayer(layer: number): string[] {
  return deviceStore.lifts.filter((d) => d.layer === layer).map((d) => d.deviceId)
}

/** 全量刷新监控快照：若仓库尚未发布布局（404）则切换空态引导而不按网络异常处理 */
async function refreshSnapshot(): Promise<void> {
  loading.value = true
  try {
    try {
      const nextLayout = await getCurrentLayoutApi()
      if (isUnmounted) return
      layout.value = nextLayout
      layoutNotPublished.value = false
      if (currentLayer.value > nextLayout.layers) {
        currentLayer.value = 1
      }
    } catch (err) {
      if (isUnmounted) return
      if (err instanceof ApiError && err.status === 404) {
        layout.value = null
        layoutNotPublished.value = true
      } else {
        throw err
      }
    }

    const [locList, containerList, waitingTasks] = await Promise.all([
      listLocationsApi(),
      listContainersApi(),
      listTasksApi({ status: 'WaitingPickup' }).catch(() => []),
      deviceStore.loadDevices(),
      deviceStore.loadReservations(),
      deviceStore.loadLowBatteryThreshold(),
    ])
    if (isUnmounted) return
    locations.value = locList
    containers.value = containerList
    waitingPickupTasks.value = waitingTasks
  } catch (err) {
    if (!isUnmounted) {
      ElMessage.error(err instanceof Error ? err.message : '加载监控数据失败')
    }
  } finally {
    if (!isUnmounted) {
      loading.value = false
    }
  }
}

async function handleClearFault(deviceId: string): Promise<void> {
  try {
    const msg = await deviceStore.clearFault(deviceId)
    ElMessage.success(msg || `已发送清故障指令：${deviceId}`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '清故障失败')
  }
}

async function handleConfirmPickup(task: TransferTaskDto): Promise<void> {
  if (confirmingTaskId.value !== null) return
  confirmingTaskId.value = task.id
  try {
    await confirmTaskPickupApi(task.id)
    ElMessage.success(`已确认输送线 ${task.targetCode} 货物搬离，通道已释放`)
    await refreshSnapshot()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '确认搬离失败')
  } finally {
    confirmingTaskId.value = null
  }
}

function handleSelectCell(coord: SelectedCellCoord | null): void {
  selectedCell.value = coord
  if (coord) selectedDeviceId.value = null
}

function handleSelectDevice(deviceId: string | null): void {
  selectedDeviceId.value = deviceId
  if (deviceId) selectedCell.value = null
}

/** 懒加载并缓存物料主数据，仅在首次打开人工修改库位弹窗时请求 */
async function ensureItemsLoaded(): Promise<void> {
  if (itemsLoaded.value || itemsLoading.value) return
  itemsLoading.value = true
  try {
    items.value = await listItemsApi()
    itemsLoaded.value = true
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载物料列表失败')
  } finally {
    itemsLoading.value = false
  }
}

function openLocationDialog(): void {
  const loc = selectedLocation.value
  if (!loc) return
  locationForm.status = loc.status
  if (selectedContainer.value) {
    locationForm.containerBarcode = selectedContainer.value.barcode
    locationForm.itemId = selectedContainer.value.itemId
    locationForm.quantity = selectedContainer.value.quantity
    locationForm.batchNo = selectedContainer.value.batchNo ?? ''
  } else {
    locationForm.containerBarcode = ''
    locationForm.itemId = null
    locationForm.quantity = 1
    locationForm.batchNo = ''
  }
  locationForm.remark = ''
  locationDialogOpen.value = true
  void ensureItemsLoaded()
}

/** 校验并提交选中库位的人工状态/容器关联修正；非 Occupied/Reserved 状态会清理关联容器 */
async function handleSubmitLocationManual(): Promise<void> {
  const loc = selectedLocation.value
  if (!loc || locationSubmitting.value) return

  const needsContainer = locationNeedsContainer.value
  const trimmedBarcode = locationForm.containerBarcode.trim()
  if (needsContainer) {
    if (!trimmedBarcode) {
      ElMessage.warning('请填写容器条码')
      return
    }
    if (locationForm.itemId == null) {
      ElMessage.warning('请选择物料')
      return
    }
    if (!locationForm.quantity || !Number.isInteger(locationForm.quantity) || locationForm.quantity <= 0) {
      ElMessage.warning('数量必须为大于 0 的整数')
      return
    }
  }

  locationSubmitting.value = true
  try {
    await updateLocationManualApi(loc.id, {
      status: locationForm.status,
      hasContainer: needsContainer,
      containerBarcode: needsContainer ? trimmedBarcode : null,
      itemId: needsContainer ? locationForm.itemId : null,
      quantity: needsContainer ? locationForm.quantity : null,
      batchNo: needsContainer ? (locationForm.batchNo.trim() || null) : null,
      remark: locationForm.remark.trim() || null,
    })
    ElMessage.success(`库位 ${loc.code} 已手动更新`)
    locationDialogOpen.value = false
    await refreshSnapshot()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '修改库位失败')
  } finally {
    locationSubmitting.value = false
  }
}

function openConveyorDialog(): void {
  const conv = selectedConveyorDevice.value
  if (!conv) return
  conveyorForm.state = conv.state === 'Fault' ? 'Fault' : 'Idle'
  conveyorForm.isLoaded = conv.isLoaded
  conveyorDialogOpen.value = true
}

/** 提交选中输送线站台的人工状态纠偏（Idle/Fault 与站台有货标记） */
async function handleSubmitConveyorState(): Promise<void> {
  const conv = selectedConveyorDevice.value
  if (!conv || conveyorSubmitting.value) return
  conveyorSubmitting.value = true
  try {
    const msg = await deviceStore.updateConveyorState(conv.deviceId, {
      state: conveyorForm.state,
      isLoaded: conveyorForm.isLoaded,
    })
    ElMessage.success(msg || `输送线 ${conv.deviceId} 状态已更新`)
    conveyorDialogOpen.value = false
    await refreshSnapshot()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '修改站台状态失败')
  } finally {
    conveyorSubmitting.value = false
  }
}

function refreshReservationsSilently(): void {
  if (isUnmounted || !authStore.isAuthenticated) return
  void deviceStore.loadReservations().catch(() => {
    // 预约轮询与进度推送允许静默失败，避免未捕获 Promise 拒绝
  })
}

function refreshWaitingPickupTasksSilently(): void {
  if (isUnmounted || !authStore.isAuthenticated) return
  void listTasksApi({ status: 'WaitingPickup' })
    .then((list) => {
      if (!isUnmounted) waitingPickupTasks.value = list
    })
    .catch(() => {
      // 待搬离任务轮询允许静默失败
    })
}

onMounted(async () => {
  await refreshSnapshot()
  if (isUnmounted || !authStore.isAuthenticated) return

  realtimeStarted = true
  await deviceStore.startRealtime()
  if (isUnmounted) return
  if (!authStore.isAuthenticated) {
    deviceStore.stopRealtime()
    realtimeStarted = false
    return
  }

  const realtime = useRealtime()
  extraUnsubs = [
    realtime.on('TaskProgress', () => {
      refreshReservationsSilently()
      refreshWaitingPickupTasksSilently()
    }),
    realtime.on('TaskWaiting', () => {
      refreshReservationsSilently()
      refreshWaitingPickupTasksSilently()
    }),
    realtime.on('TaskCompleted', () => {
      void refreshSnapshot()
    }),
    realtime.on('LayoutPublished', () => {
      ElMessage.info('检测到新布局版本已发布，正在热刷新监控大屏')
      void refreshSnapshot()
    }),
  ]
  refreshTimer = setInterval(() => {
    if (showReservations.value) {
      refreshReservationsSilently()
    }
  }, 5000)
})

onBeforeUnmount(() => {
  isUnmounted = true
  if (refreshTimer) {
    clearInterval(refreshTimer)
    refreshTimer = null
  }
  for (const off of extraUnsubs) off()
  extraUnsubs = []
  if (realtimeStarted) {
    deviceStore.stopRealtime()
    realtimeStarted = false
  }
})
</script>

<template>
  <div class="monitor-page">
    <div class="monitor-toolbar">
      <div class="toolbar-left">
        <span class="warehouse-title">{{ layout?.warehouseName || '实时监控大屏' }}</span>
        <el-tag v-if="layout" size="small" type="primary" effect="plain">
          v{{ layout.currentVersionNumber }}
        </el-tag>
        <el-tag size="small" :type="realtimeTag.type" effect="dark">{{ realtimeTag.label }}</el-tag>
        <el-tag v-if="deviceStore.faultCount > 0" size="small" type="danger">
          故障设备 {{ deviceStore.faultCount }}
        </el-tag>
        <el-tag v-if="deviceStore.lowBatteryDevices.length > 0" size="small" type="warning">
          低电量 {{ deviceStore.lowBatteryDevices.length }}
        </el-tag>
        <el-tag
          v-if="waitingPickupTasks.length > 0"
          size="small"
          type="warning"
          effect="dark"
          data-testid="toolbar-waiting-pickup-tag"
        >
          待搬离 {{ waitingPickupTasks.length }}
        </el-tag>
      </div>

      <div class="toolbar-right">
        <el-switch v-model="showReservations" active-text="显示预约路径" />
        <el-button size="small" :icon="Refresh" :loading="loading" @click="refreshSnapshot">
          刷新
        </el-button>
      </div>
    </div>

    <div v-if="layoutNotPublished" class="empty-layout-guide">
      <el-empty description="尚未发布仓库布局，请先在建模器绘制网格并发布版本">
        <el-button type="primary" @click="router.push('/warehouse/modeler')">前往仓库建模器</el-button>
      </el-empty>
    </div>

    <div v-else-if="layout" class="monitor-body">
      <div class="canvas-pane">
        <div class="layer-tabs">
          <button
            v-for="l in layout.layers"
            :key="l"
            type="button"
            class="layer-tab"
            :class="{ active: currentLayer === l }"
            @click="currentLayer = l"
          >
            <span>第 {{ l }} 层</span>
            <span class="layer-meta">车 {{ shuttlesOnLayer(l) }}</span>
            <span v-if="liftsAtLayer(l).length > 0" class="lift-chip">
              轿 {{ liftsAtLayer(l).length }}
            </span>
          </button>
        </div>

        <div class="canvas-holder">
          <WarehouseCanvas
            mode="monitor"
            :rows="layout.rows"
            :columns="layout.columns"
            :layer="currentLayer"
            :cells="currentLayerCells"
            :devices="layout.devices"
            :selected-cell="selectedCell"
            :selected-device-id="selectedDeviceId"
            :location-overlays="locationOverlays"
            :live-devices="liveDevices"
            :reservations="currentLayerReservations"
            :show-reservations="showReservations"
            read-only
            @select-cell="handleSelectCell"
            @select-device="handleSelectDevice"
          />
        </div>
      </div>

      <aside class="monitor-sidebar">
        <el-card
          v-if="waitingPickupTasks.length > 0"
          shadow="never"
          class="side-card waiting-pickup-card"
          data-testid="waiting-pickup-card"
        >
          <template #header>
            <div class="card-header waiting-card-header">
              <span>出库待搬离提醒 ({{ waitingPickupTasks.length }})</span>
              <el-tag size="small" type="danger" effect="dark">请前往接货</el-tag>
            </div>
          </template>
          <div class="waiting-pickup-list">
            <div v-for="wt in waitingPickupTasks" :key="wt.id" class="waiting-pickup-item">
              <div class="waiting-item-top">
                <el-tag effect="dark" type="warning" size="small" class="waiting-conveyor-tag">
                  {{ wt.targetCode }}
                  <template v-if="formatConveyorCoord(wt.targetCode)">
                    · {{ formatConveyorCoord(wt.targetCode) }}
                  </template>
                </el-tag>
              </div>
              <div class="waiting-item-meta">
                <span>出库单：<strong>{{ wt.orderNo || '--' }}</strong></span>
                <span>任务：{{ wt.taskNo }}</span>
              </div>
              <div v-if="isOperatorOrAbove" class="waiting-item-actions">
                <el-button
                  type="warning"
                  size="small"
                  :loading="confirmingTaskId === wt.id"
                  :data-testid="`monitor-confirm-pickup-${wt.id}`"
                  @click="handleConfirmPickup(wt)"
                >
                  确认已搬离
                </el-button>
              </div>
            </div>
          </div>
        </el-card>

        <el-card shadow="never" class="side-card">
          <template #header>
            <div class="card-header">
              <span>选中详情</span>
              <el-button link type="primary" size="small" @click="router.push('/operations/tasks')">
                任务中心
              </el-button>
            </div>
          </template>

          <div v-if="activeSelectedDevice" class="detail-list">
            <div class="detail-row">
              <span class="label">设备编号</span>
              <strong>{{ activeSelectedDevice.deviceId }}</strong>
            </div>
            <div class="detail-row">
              <span class="label">类型 / 状态</span>
              <span>
                {{ DEVICE_KIND_LABELS[activeSelectedDevice.kind] }}
                <el-tag size="small" :type="DEVICE_STATE_META[activeSelectedDevice.state].type">
                  {{ DEVICE_STATE_META[activeSelectedDevice.state].label }}
                </el-tag>
              </span>
            </div>
            <div class="detail-row">
              <span class="label">实时位置</span>
              <span>{{ formatDeviceLocation(activeSelectedDevice) }}</span>
            </div>
            <div class="detail-row" data-testid="device-updated-at-row">
              <span class="label">最近上报</span>
              <span>{{ formatDateTime(activeSelectedDevice.updatedAt) }}</span>
            </div>
            <div v-if="activeSelectedDevice.kind === 'Shuttle'" class="detail-row">
              <span class="label">电量 / 载货</span>
              <span>
                {{ activeSelectedDevice.batteryLevel?.toFixed(1) ?? '--' }}% ·
                {{ activeSelectedDevice.isLoaded ? '载货中' : '空车' }}
                {{ activeSelectedDevice.inHoist ? `· 在轿厢(${activeSelectedDevice.hoistId})` : '' }}
              </span>
            </div>
            <div v-if="activeSelectedDevice.kind === 'Conveyor'" class="detail-row">
              <span class="label">站台状态</span>
              <span>
                <el-tag
                  size="small"
                  :type="activeSelectedDevice.isLoaded ? 'warning' : 'info'"
                  :effect="activeSelectedDevice.isLoaded ? 'dark' : 'plain'"
                >
                  {{ activeSelectedDevice.isLoaded ? '站台有货' : '空闲无货' }}
                </el-tag>
                <el-tag
                  v-if="selectedDeviceWaitingTask"
                  size="small"
                  type="danger"
                  effect="dark"
                  style="margin-left: 4px"
                >
                  待搬离
                </el-tag>
              </span>
            </div>
            <div v-if="selectedDeviceWaitingTask" class="detail-row">
              <span class="label">关联出库单</span>
              <strong>{{ selectedDeviceWaitingTask.orderNo || selectedDeviceWaitingTask.taskNo }}</strong>
            </div>
            <div
              v-if="isOperatorOrAbove && selectedDeviceWaitingTask"
              class="detail-actions"
            >
              <el-button
                type="warning"
                size="small"
                :loading="confirmingTaskId === selectedDeviceWaitingTask.id"
                @click="handleConfirmPickup(selectedDeviceWaitingTask)"
              >
                确认已搬离
              </el-button>
            </div>
            <div v-if="isOperatorOrAbove && activeSelectedDevice.kind === 'Conveyor'" class="detail-actions">
              <el-button
                type="primary"
                plain
                size="small"
                data-testid="edit-conveyor-btn"
                @click="openConveyorDialog"
              >
                修改站台状态
              </el-button>
            </div>
            <div v-if="isOperatorOrAbove && activeSelectedDevice.state === 'Fault'" class="detail-actions">
              <el-button type="danger" size="small" @click="handleClearFault(activeSelectedDevice.deviceId)">
                发送清故障复位
              </el-button>
            </div>
          </div>

          <div v-else-if="selectedLocation" class="detail-list">
            <div class="detail-row">
              <span class="label">库位编码</span>
              <strong>{{ selectedLocation.code }}</strong>
            </div>
            <div class="detail-row">
              <span class="label">库位状态</span>
              <el-tag size="small" :type="LOCATION_STATUS_META[selectedLocation.status].type">
                {{ LOCATION_STATUS_META[selectedLocation.status].label }}
              </el-tag>
            </div>
            <div v-if="selectedContainer" class="detail-row">
              <span class="label">容器 / 物料</span>
              <span>{{ selectedContainer.barcode }} ({{ selectedContainer.sku }} × {{ selectedContainer.quantity }})</span>
            </div>
            <div v-if="selectedContainer" class="detail-row">
              <span class="label">批次</span>
              <span>{{ selectedContainer.batchNo || '--' }}</span>
            </div>
            <div v-if="selectedContainer" class="detail-row">
              <span class="label">入库时间</span>
              <span>{{ formatDateTime(selectedContainer.inboundAt) }}</span>
            </div>
            <div v-if="isOperatorOrAbove" class="detail-actions">
              <el-button
                type="primary"
                plain
                size="small"
                data-testid="edit-location-btn"
                @click="openLocationDialog"
              >
                修改库位
              </el-button>
            </div>
          </div>

          <el-empty v-else description="点击画布设备或库位查看实时详情" :image-size="48" />
        </el-card>

        <el-card shadow="never" class="side-card">
          <template #header>
            <div class="card-header">
              <span>实时设备 ({{ deviceStore.devices.length }})</span>
              <el-tag size="small" effect="plain">预约 {{ deviceStore.reservations.length }}</el-tag>
            </div>
          </template>
          <div class="device-mini-list">
            <div
              v-for="dev in deviceStore.devices"
              :key="dev.deviceId"
              class="device-mini-item"
              :class="{ active: selectedDeviceId === dev.deviceId }"
              @click="handleSelectDevice(dev.deviceId)"
            >
              <div class="mini-top">
                <strong>{{ dev.deviceId }}</strong>
                <div class="mini-tags">
                  <el-tag
                    v-if="dev.kind === 'Conveyor' && waitingPickupByConveyor.has(dev.deviceId.toUpperCase())"
                    size="small"
                    type="danger"
                    effect="dark"
                  >
                    待搬离
                  </el-tag>
                  <el-tag v-if="dev.isLoaded" size="small" type="warning" effect="dark">载货</el-tag>
                  <el-tag v-if="dev.inHoist" size="small" type="primary" effect="plain">轿厢</el-tag>
                  <el-tag size="small" :type="DEVICE_STATE_META[dev.state].type">
                    {{ DEVICE_STATE_META[dev.state].label }}
                  </el-tag>
                </div>
              </div>
              <div class="mini-sub">
                <span>{{ formatDeviceLocation(dev) }}</span>
                <el-button
                  v-if="isOperatorOrAbove && dev.kind === 'Conveyor' && getConveyorWaitingTask(dev.deviceId)"
                  size="small"
                  type="warning"
                  link
                  @click.stop="handleConfirmPickup(getConveyorWaitingTask(dev.deviceId)!)"
                >
                  确认已搬离
                </el-button>
                <span v-else-if="dev.batteryLevel !== null">电量 {{ dev.batteryLevel.toFixed(0) }}%</span>
              </div>
            </div>
          </div>
        </el-card>

        <el-card shadow="never" class="side-card alert-card">
          <template #header>
            <div class="card-header">
              <span>实时事件与告警 ({{ deviceStore.alerts.length }})</span>
              <el-button link size="small" @click="deviceStore.clearAlerts()">清空</el-button>
            </div>
          </template>
          <div v-if="deviceStore.alerts.length === 0" class="empty-alerts">暂无告警事件</div>
          <div v-else class="alert-list">
            <div
              v-for="item in deviceStore.alerts"
              :key="item.id"
              class="alert-item"
              :class="`level-${item.level}`"
            >
              <div class="alert-title">{{ item.title }}</div>
              <div class="alert-detail">{{ item.detail }}</div>
              <div class="alert-time">{{ formatDateTime(item.occurredAt) }}</div>
            </div>
          </div>
        </el-card>
      </aside>
    </div>

    <el-dialog
      v-model="locationDialogOpen"
      :title="`修改库位 · ${selectedLocation?.code ?? ''}`"
      width="460px"
      destroy-on-close
    >
      <el-form label-width="92px" size="default">
        <el-form-item label="库位状态">
          <el-select v-model="locationForm.status" style="width: 100%" data-testid="location-status-select">
            <el-option
              v-for="opt in locationStatusOptions"
              :key="opt.value"
              :label="opt.label"
              :value="opt.value"
            />
          </el-select>
        </el-form-item>

        <el-alert
          v-if="!locationNeedsContainer"
          type="warning"
          :closable="false"
          show-icon
          title="将清理该库位当前在库容器关联"
          style="margin-bottom: 16px"
        />

        <template v-if="locationNeedsContainer">
          <el-form-item label="容器条码" required>
            <el-input
              v-model="locationForm.containerBarcode"
              placeholder="例如 CNT-001"
              data-testid="location-barcode-input"
            />
          </el-form-item>
          <el-form-item label="物料 SKU" required>
            <el-select
              v-model="locationForm.itemId"
              filterable
              :loading="itemsLoading"
              placeholder="请选择物料"
              style="width: 100%"
              data-testid="location-item-select"
            >
              <el-option
                v-for="item in items"
                :key="item.id"
                :label="`${item.sku} - ${item.name}`"
                :value="item.id"
              />
            </el-select>
          </el-form-item>
          <el-form-item label="数量" required>
            <el-input-number
              v-model="locationForm.quantity"
              :min="1"
              :step="1"
              :precision="0"
              controls-position="right"
              style="width: 100%"
              data-testid="location-qty-input"
            />
          </el-form-item>
          <el-form-item label="批次">
            <el-input
              v-model="locationForm.batchNo"
              clearable
              placeholder="可选，格式 YYYYMMDD（留空保持或默认当日）"
              data-testid="location-batch-input"
            />
          </el-form-item>
        </template>

        <el-form-item label="备注">
          <el-input
            v-model="locationForm.remark"
            placeholder="可选，记录人工介入原因"
            data-testid="location-remark-input"
          />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="locationDialogOpen = false">取消</el-button>
        <el-button
          type="primary"
          :loading="locationSubmitting"
          data-testid="submit-location-manual-btn"
          @click="handleSubmitLocationManual"
        >
          保存修改
        </el-button>
      </template>
    </el-dialog>

    <el-dialog
      v-model="conveyorDialogOpen"
      :title="`修改站台状态 · ${selectedConveyorDevice?.deviceId ?? ''}`"
      width="420px"
      destroy-on-close
    >
      <el-alert
        v-if="selectedDeviceWaitingTask"
        type="warning"
        :closable="false"
        show-icon
        title="存在待搬离出库任务，如需清货闭环请点击「确认已搬离」"
        style="margin-bottom: 16px"
      />
      <el-form label-width="88px" size="default">
        <el-form-item label="运行状态">
          <el-radio-group v-model="conveyorForm.state">
            <el-radio value="Idle" data-testid="conveyor-state-Idle">空闲 Idle</el-radio>
            <el-radio value="Fault" data-testid="conveyor-state-Fault">故障 Fault</el-radio>
          </el-radio-group>
        </el-form-item>
        <el-form-item label="站台货物">
          <el-radio-group v-model="conveyorForm.isLoaded">
            <el-radio :value="false" data-testid="conveyor-loaded-false">空闲无货</el-radio>
            <el-radio :value="true" data-testid="conveyor-loaded-true">站台有货</el-radio>
          </el-radio-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="conveyorDialogOpen = false">取消</el-button>
        <el-button
          type="primary"
          :loading="conveyorSubmitting"
          data-testid="submit-conveyor-state-btn"
          @click="handleSubmitConveyorState"
        >
          保存修改
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.monitor-page {
  display: flex;
  flex-direction: column;
  height: 100%;
  padding: 14px;
  gap: 12px;
}
.monitor-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 10px 14px;
}
.toolbar-left,
.toolbar-right {
  display: flex;
  align-items: center;
  gap: 10px;
}
.warehouse-title {
  font-weight: 600;
  font-size: 15px;
}
.empty-layout-guide {
  flex: 1;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--wcs-surface);
  border-radius: 8px;
}
.monitor-body {
  flex: 1;
  display: grid;
  grid-template-columns: 1fr 340px;
  gap: 12px;
  min-height: 0;
}
.canvas-pane {
  display: flex;
  flex-direction: column;
  gap: 8px;
  min-height: 0;
}
.layer-tabs {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.layer-tab {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: 1px solid var(--wcs-border);
  background: var(--wcs-surface);
  border-radius: 6px;
  padding: 6px 12px;
  cursor: pointer;
  font-size: 13px;
}
.layer-tab.active {
  background: #2563eb;
  color: #ffffff;
  border-color: #2563eb;
}
.layer-meta {
  font-size: 11px;
  opacity: 0.85;
}
.lift-chip {
  font-size: 11px;
  padding: 1px 5px;
  border-radius: 4px;
  background: rgba(16, 185, 129, 0.2);
}
.canvas-holder {
  flex: 1;
  min-height: 440px;
}
.monitor-sidebar {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
  overflow: auto;
}
.side-card :deep(.el-card__header) {
  padding: 10px 14px;
}
.side-card :deep(.el-card__body) {
  padding: 10px 14px;
}
.card-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-weight: 600;
  font-size: 13px;
}
.detail-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  font-size: 13px;
}
.detail-row {
  display: flex;
  justify-content: space-between;
  gap: 8px;
}
.detail-row .label {
  color: var(--wcs-text-muted);
}
.detail-actions {
  margin-top: 6px;
}
.device-mini-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  max-height: 210px;
  overflow: auto;
}
.device-mini-item {
  border: 1px solid var(--wcs-border);
  border-radius: 6px;
  padding: 7px 10px;
  cursor: pointer;
  font-size: 12px;
}
.device-mini-item.active {
  border-color: #2563eb;
  background: #eff6ff;
}
.mini-top,
.mini-sub {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.mini-tags {
  display: flex;
  gap: 4px;
}
.mini-sub {
  margin-top: 4px;
  color: var(--wcs-text-muted);
}
.alert-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  max-height: 220px;
  overflow: auto;
}
.alert-item {
  border-left: 3px solid #94a3b8;
  background: #f8fafc;
  padding: 6px 8px;
  border-radius: 4px;
  font-size: 12px;
}
.alert-item.level-warning {
  border-left-color: #f59e0b;
  background: #fffbeb;
}
.alert-item.level-error {
  border-left-color: #ef4444;
  background: #fef2f2;
}
.alert-title {
  font-weight: 600;
}
.alert-detail {
  color: #475569;
  margin-top: 2px;
}
.alert-time {
  color: #94a3b8;
  font-size: 11px;
  margin-top: 2px;
}
.empty-alerts {
  text-align: center;
  color: var(--wcs-text-muted);
  font-size: 12px;
  padding: 16px 0;
}
.waiting-pickup-card {
  border: 2px solid #ea580c;
  background: #fff7ed;
}
.waiting-card-header {
  color: #9a3412;
}
.waiting-pickup-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.waiting-pickup-item {
  border: 1px solid #fdba74;
  background: #ffffff;
  border-radius: 6px;
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.waiting-conveyor-tag {
  font-weight: 700;
}
.waiting-item-meta {
  display: flex;
  justify-content: space-between;
  font-size: 12px;
  color: #7c2d12;
}
.waiting-item-actions {
  display: flex;
  justify-content: flex-end;
}
</style>
