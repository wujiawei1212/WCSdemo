<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Refresh, Setting, Lightning } from '@element-plus/icons-vue'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { useAuth } from '@/composables/useAuth'
import ChargingPolicyDialog from '@/components/devices/ChargingPolicyDialog.vue'
import SimulationSettingsDialog from '@/components/devices/SimulationSettingsDialog.vue'
import type { DeviceKind } from '@/types/layout'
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

let isUnmounted = false
let realtimeStarted = false

const filteredDevices = computed(() => {
  if (kindFilter.value === 'All') return deviceStore.devices
  return deviceStore.devices.filter((d) => d.kind === kindFilter.value)
})

const shuttleIds = computed(() => deviceStore.shuttles.map((s) => s.deviceId))

function batteryColor(level: number | null): string {
  if (level === null) return '#94a3b8'
  if (level <= deviceStore.lowBatteryThreshold) return '#ef4444'
  if (level <= 45) return '#f59e0b'
  return '#22c55e'
}

function openChargingDialog(deviceId: string | null = null): void {
  chargingTargetDevice.value = deviceId
  chargingDialogOpen.value = true
}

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

async function refreshAll(): Promise<void> {
  try {
    await Promise.all([deviceStore.loadDevices(), deviceStore.loadLowBatteryThreshold()])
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
  }
})

onBeforeUnmount(() => {
  isUnmounted = true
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
        :class="{ 'is-fault': dev.state === 'Fault' }"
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

          <div class="info-row muted">
            <span class="label">最近上报</span>
            <span>{{ formatDateTime(dev.updatedAt) }}</span>
          </div>

          <div class="card-actions">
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
  gap: 8px;
  padding-top: 6px;
  border-top: 1px solid var(--wcs-border);
}
</style>
