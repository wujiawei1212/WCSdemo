<script setup lang="ts">
/**
 * 设备实时监控与人工干预页面。
 * 职责：按穿梭车（Shuttle）、提升机（Lift）、输送线（Conveyor）三类展示 TCP 连接状态、实时坐标、电量/载货状态与待搬离出库任务，并联动充电策略与仿真参数弹窗。
 * 实时生命周期：挂载时加载设备、低电量阈值与 WaitingPickup 任务，启动 deviceStore SignalR 订阅并监听 TaskProgress / TaskCompleted；卸载时清理额外事件并释放连接计数。
 * 权限边界：所有角色可只读查看及打开配置弹窗（弹窗内按 isAdmin 控制编辑）；isOperatorOrAbove 可执行确认搬离、清故障、查状态与二次确认「恢复默认」；仅 Admin 可从穿梭车卡片直达单车充电策略。
 */
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Refresh, Setting, Lightning } from '@element-plus/icons-vue'
import { confirmDevicePickupApi } from '@/api/devices'
import { listTasksApi } from '@/api/tasks'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { useAuth } from '@/composables/useAuth'
import { useRealtime } from '@/composables/useRealtime'
import ChargingPolicyDialog from '@/components/devices/ChargingPolicyDialog.vue'
import SimulationSettingsDialog from '@/components/devices/SimulationSettingsDialog.vue'
import type { DeviceKind } from '@/types/layout'
import type { TransferTaskDto } from '@/types/wcs'
import {
  CHARGING_STATE_META,
  DEVICE_KIND_LABELS,
  DEVICE_STATE_META,
  formatDateTime,
  formatDeviceLocation,
} from '@/utils/formatters'

const authStore = useAuthStore()
const deviceStore = useDeviceStore()
const { isAdmin, isOperatorOrAbove } = useAuth()

const kindFilter = ref<'All' | DeviceKind>('All')
const chargingDialogOpen = ref(false)
const chargingTargetDevice = ref<string | null>(null)
const simulationDialogOpen = ref(false)
const busyDeviceId = ref<string | null>(null)
const waitingPickupTasks = ref<TransferTaskDto[]>([])

let isUnmounted = false
let realtimeStarted = false
let extraUnsubs: Array<() => void> = []

const filteredDevices = computed(() => {
  if (kindFilter.value === 'All') return deviceStore.devices
  return deviceStore.devices.filter((d) => d.kind === kindFilter.value)
})

const shuttleIds = computed(() => deviceStore.shuttles.map((s) => s.deviceId))

/** 按目标输送线编号（大写归一化）索引待确认搬离的出库任务，驱动输送线卡片告警与就地确认入口 */
const waitingTaskByConveyor = computed(() => {
  const map = new Map<string, TransferTaskDto>()
  for (const task of waitingPickupTasks.value) {
    if (task.targetCode) {
      map.set(task.targetCode.toUpperCase(), task)
    }
  }
  return map
})

function getWaitingTask(deviceId: string): TransferTaskDto | null {
  return waitingTaskByConveyor.value.get(deviceId.toUpperCase()) ?? null
}

/** 结合当前全局低电量阈值计算电量进度条颜色 */
function batteryColor(level: number | null): string {
  if (level === null) return '#94a3b8'
  if (level <= deviceStore.lowBatteryThreshold) return '#ef4444'
  if (level <= 45) return '#f59e0b'
  return '#22c55e'
}

/** 打开充电策略配置弹窗；传入具体 deviceId 时聚焦该穿梭车单车覆写策略 */
function openChargingDialog(deviceId: string | null = null): void {
  chargingTargetDevice.value = deviceId
  chargingDialogOpen.value = true
}

/** 向指定设备下发清故障复位指令 */
async function handleClearFault(deviceId: string): Promise<void> {
  busyDeviceId.value = deviceId
  try {
    const msg = await deviceStore.clearFault(deviceId)
    ElMessage.success(msg || `已向 ${deviceId} 发送清故障指令`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '清故障失败')
  } finally {
    busyDeviceId.value = null
  }
}

/** 向指定设备下发实时状态查询指令 */
async function handleQueryStatus(deviceId: string): Promise<void> {
  busyDeviceId.value = deviceId
  try {
    const msg = await deviceStore.queryStatus(deviceId)
    ElMessage.success(msg || `已向 ${deviceId} 发送状态查询`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '状态查询失败')
  } finally {
    busyDeviceId.value = null
  }
}

/** 人工确认输送线口货物已搬离，释放站台阻塞并刷新设备与任务状态 */
async function handleConfirmPickup(deviceId: string): Promise<void> {
  busyDeviceId.value = deviceId
  try {
    await confirmDevicePickupApi(deviceId)
    ElMessage.success(`已确认输送线 ${deviceId} 货物搬离，通道已释放`)
    await refreshAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '确认搬离失败')
  } finally {
    busyDeviceId.value = null
  }
}

/**
 * 人工恢复设备默认状态（高危介入操作，需经二次确认）。
 * 将设备复位至布局初始坐标与空闲无货态，同时中止其当前运行中的搬运任务。
 */
async function handleResetDevice(deviceId: string): Promise<void> {
  try {
    await ElMessageBox.confirm(
      '恢复默认将重置设备至布局初始位置与空闲无货状态，并中止该设备当前运行中任务，是否继续？',
      '恢复默认状态',
      {
        type: 'warning',
        confirmButtonText: '确认恢复',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  busyDeviceId.value = deviceId
  try {
    const msg = await deviceStore.resetDevice(deviceId)
    ElMessage.success(msg || `设备 ${deviceId} 已恢复默认状态`)
    await refreshWaitingPickupSilently()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '恢复默认失败')
  } finally {
    busyDeviceId.value = null
  }
}

/** 事件驱动下静默刷新待搬离列表，吞掉瞬时网络错误以避免打断实时监控 */
async function refreshWaitingPickupSilently(): Promise<void> {
  if (isUnmounted || !authStore.isAuthenticated) return
  try {
    const list = await listTasksApi({ status: 'WaitingPickup' })
    if (!isUnmounted) waitingPickupTasks.value = list
  } catch {
    // 忽略轮询瞬时失败
  }
}

/** 并行刷新设备列表、低电量阈值及输送线待搬离任务 */
async function refreshAll(): Promise<void> {
  try {
    const [, , waitingList] = await Promise.all([
      deviceStore.loadDevices(),
      deviceStore.loadLowBatteryThreshold(),
      listTasksApi({ status: 'WaitingPickup' }).catch(() => []),
    ])
    if (!isUnmounted) {
      waitingPickupTasks.value = waitingList
    }
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '刷新设备状态失败')
  }
}

onMounted(async () => {
  await refreshAll()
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
    realtime.on('TaskProgress', () => void refreshWaitingPickupSilently()),
    realtime.on('TaskCompleted', () => void refreshAll()),
  ]
})

onBeforeUnmount(() => {
  isUnmounted = true
  for (const off of extraUnsubs) off()
  extraUnsubs = []
  if (realtimeStarted) {
    deviceStore.stopRealtime()
    realtimeStarted = false
  }
})
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="toolbar-left">
        <el-radio-group v-model="kindFilter" size="small">
          <el-radio-button value="All">全部 ({{ deviceStore.devices.length }})</el-radio-button>
          <el-radio-button value="Shuttle">穿梭车 ({{ deviceStore.shuttles.length }})</el-radio-button>
          <el-radio-button value="Lift">提升机 ({{ deviceStore.lifts.length }})</el-radio-button>
          <el-radio-button value="Conveyor">输送线 ({{ deviceStore.conveyors.length }})</el-radio-button>
        </el-radio-group>

        <el-tag type="success" effect="plain">在线 {{ deviceStore.onlineCount }}/{{ deviceStore.devices.length }}</el-tag>
        <el-tag v-if="deviceStore.faultCount > 0" type="danger">故障 {{ deviceStore.faultCount }}</el-tag>
      </div>

      <div class="toolbar-right">
        <el-button size="small" :icon="Lightning" @click="openChargingDialog(null)">
          充电策略
        </el-button>
        <el-button size="small" :icon="Setting" @click="simulationDialogOpen = true">
          仿真与调度参数
        </el-button>
        <el-button size="small" :icon="Refresh" :loading="deviceStore.loading" @click="refreshAll">
          刷新
        </el-button>
      </div>
    </div>

    <el-empty v-if="filteredDevices.length === 0" description="暂无设备，请先在仓库建模器发布布局" />

    <div v-else class="device-grid">
      <el-card
        v-for="dev in filteredDevices"
        :key="dev.deviceId"
        shadow="hover"
        class="device-card"
        :class="{
          'is-fault': dev.state === 'Fault',
          'is-waiting-pickup': dev.kind === 'Conveyor' && Boolean(getWaitingTask(dev.deviceId)),
        }"
      >
        <template #header>
          <div class="card-head">
            <div class="card-title">
              <span class="conn-dot" :class="{ online: dev.isConnected }" />
              <strong>{{ dev.deviceId }}</strong>
              <span class="kind-sub">{{ DEVICE_KIND_LABELS[dev.kind] }}</span>
            </div>
            <el-tag size="small" :type="DEVICE_STATE_META[dev.state].type">
              {{ DEVICE_STATE_META[dev.state].label }}
            </el-tag>
          </div>
        </template>

        <div class="card-body">
          <div class="info-row">
            <span class="label">TCP 端口</span>
            <span>{{ dev.port || '--' }}（{{ dev.isConnected ? '已连接' : '未连接' }}）</span>
          </div>
          <div class="info-row">
            <span class="label">实时坐标</span>
            <strong>{{ formatDeviceLocation(dev) }}</strong>
          </div>

          <template v-if="dev.kind === 'Shuttle'">
            <div class="battery-block">
              <div class="info-row">
                <span class="label">电量 / 充电</span>
                <el-tag size="small" :type="CHARGING_STATE_META[dev.chargingState].type" effect="plain">
                  {{ CHARGING_STATE_META[dev.chargingState].label }}
                </el-tag>
              </div>
              <el-progress
                :percentage="Math.round(dev.batteryLevel ?? 0)"
                :color="batteryColor(dev.batteryLevel)"
                :stroke-width="10"
              />
            </div>

            <div class="badge-row">
              <el-tag :type="dev.isLoaded ? 'warning' : 'info'" size="small" :effect="dev.isLoaded ? 'dark' : 'plain'">
                {{ dev.isLoaded ? '载货中' : '空车' }}
              </el-tag>
              <el-tag v-if="dev.inHoist" type="primary" size="small" effect="dark">
                在轿厢 ({{ dev.hoistId || '提升机' }})
              </el-tag>
              <el-tag v-else type="info" size="small" effect="plain">网格行驶态</el-tag>
            </div>
          </template>

          <template v-if="dev.kind === 'Conveyor'">
            <div class="badge-row">
              <el-tag
                :type="dev.isLoaded ? 'warning' : 'info'"
                size="small"
                :effect="dev.isLoaded ? 'dark' : 'plain'"
              >
                {{ dev.isLoaded ? '站台有货' : '站台空闲' }}
              </el-tag>
              <el-tag
                v-if="getWaitingTask(dev.deviceId)"
                type="danger"
                size="small"
                effect="dark"
              >
                待确认搬离
              </el-tag>
            </div>
            <div v-if="getWaitingTask(dev.deviceId)" class="conveyor-waiting-box">
              <span>出库单：<strong>{{ getWaitingTask(dev.deviceId)!.orderNo || '--' }}</strong></span>
              <span>任务：{{ getWaitingTask(dev.deviceId)!.taskNo }}</span>
            </div>
          </template>

          <div class="info-row muted">
            <span class="label">最近上报</span>
            <span>{{ formatDateTime(dev.updatedAt) }}</span>
          </div>

          <div class="card-actions">
            <el-button
              v-if="isOperatorOrAbove && dev.kind === 'Conveyor' && getWaitingTask(dev.deviceId)"
              size="small"
              type="warning"
              :loading="busyDeviceId === dev.deviceId"
              :data-testid="`confirm-pickup-${dev.deviceId}`"
              @click="handleConfirmPickup(dev.deviceId)"
            >
              确认搬离
            </el-button>
            <el-button
              v-if="isOperatorOrAbove"
              size="small"
              :type="dev.state === 'Fault' ? 'danger' : 'default'"
              :plain="dev.state !== 'Fault'"
              :loading="busyDeviceId === dev.deviceId"
              :data-testid="`clear-fault-${dev.deviceId}`"
              @click="handleClearFault(dev.deviceId)"
            >
              清故障
            </el-button>
            <el-button
              v-if="isOperatorOrAbove"
              size="small"
              plain
              :loading="busyDeviceId === dev.deviceId"
              @click="handleQueryStatus(dev.deviceId)"
            >
              查状态
            </el-button>
            <el-button
              v-if="isOperatorOrAbove"
              size="small"
              type="warning"
              plain
              :loading="busyDeviceId === dev.deviceId"
              :data-testid="`reset-device-${dev.deviceId}`"
              @click="handleResetDevice(dev.deviceId)"
            >
              恢复默认
            </el-button>
            <el-button
              v-if="isAdmin && dev.kind === 'Shuttle'"
              size="small"
              link
              type="primary"
              @click="openChargingDialog(dev.deviceId)"
            >
              单车策略
            </el-button>
          </div>
        </div>
      </el-card>
    </div>

    <ChargingPolicyDialog
      v-model="chargingDialogOpen"
      :initial-device-id="chargingTargetDevice"
      :shuttle-ids="shuttleIds"
      @saved="deviceStore.loadLowBatteryThreshold()"
    />
    <SimulationSettingsDialog v-model="simulationDialogOpen" />
  </div>
</template>

<style scoped>
.page-container {
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.toolbar-card {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px 14px;
}
.toolbar-left,
.toolbar-right {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.device-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(310px, 1fr));
  gap: 14px;
}
.device-card.is-fault {
  border-color: #f87171;
}
.device-card.is-waiting-pickup {
  border-color: #ea580c;
  background: #fff7ed;
}
.conveyor-waiting-box {
  display: flex;
  justify-content: space-between;
  font-size: 12px;
  color: #9a3412;
  background: #ffedd5;
  border: 1px solid #fdba74;
  border-radius: 6px;
  padding: 6px 8px;
}
.card-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.card-title {
  display: flex;
  align-items: center;
  gap: 8px;
}
.conn-dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: #94a3b8;
}
.conn-dot.online {
  background: #22c55e;
}
.kind-sub {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.card-body {
  display: flex;
  flex-direction: column;
  gap: 10px;
  font-size: 13px;
}
.info-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.info-row .label {
  color: var(--wcs-text-muted);
}
.info-row.muted {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.battery-block {
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.badge-row {
  display: flex;
  gap: 6px;
  flex-wrap: wrap;
}
.card-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  padding-top: 6px;
  border-top: 1px solid var(--wcs-border);
}
</style>
