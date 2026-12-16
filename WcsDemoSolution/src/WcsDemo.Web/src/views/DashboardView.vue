<script setup lang="ts">
/**
 * 系统总览仪表盘页面。
 * 数据流：并行拉取库位、出入移库单据、最近 200 条搬运任务及设备/低电量阈值快照，聚合今日（UTC+8 北京时间）KPI 与 ECharts 图表。
 * 实时生命周期：挂载后启动 deviceStore SignalR 连接并订阅 TaskCompleted / TaskFailed / LayoutPublished 自动刷新；卸载时通过 isUnmounted 与 realtimeStarted 清理订阅并释放连接引用。
 * 权限边界：Admin、Operator、Viewer 均可只读访问，提供监控大屏、仓库建模器与任务中心快捷入口。
 */
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import type { EChartsCoreOption } from 'echarts/core'
import { listLocationsApi } from '@/api/locations'
import { listInboundOrdersApi, listMoveOrdersApi, listOutboundOrdersApi } from '@/api/orders'
import { listTasksApi } from '@/api/tasks'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { useRealtime } from '@/composables/useRealtime'
import EChartPanel from '@/components/common/EChartPanel.vue'
import type { InboundOrderDto, LocationDto, MoveOrderDto, OutboundOrderDto } from '@/types/wms'
import type { TransferTaskDto } from '@/types/wcs'
import { TASK_STATUS_META, TASK_TYPE_META, formatDateTime, isBeijingToday } from '@/utils/formatters'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'

const router = useRouter()
const authStore = useAuthStore()
const deviceStore = useDeviceStore()

const loading = ref(false)
const locations = ref<LocationDto[]>([])
const inboundOrders = ref<InboundOrderDto[]>([])
const outboundOrders = ref<OutboundOrderDto[]>([])
const moveOrders = ref<MoveOrderDto[]>([])
const tasks = ref<TransferTaskDto[]>([])

let unsubs: Array<() => void> = []
let isUnmounted = false
let realtimeStarted = false

/** 按 UTC+8（北京时间）自然日判定单据是否属于今日，避免浏览器本地时区差异 */
function isToday(iso: string): boolean {
  return isBeijingToday(iso)
}

const occupancyStats = computed(() => {
  const total = locations.value.length
  const occupied = locations.value.filter((l) => l.status === 'Occupied').length
  const locked = locations.value.filter((l) => l.status === 'Locked').length
  const reserved = locations.value.filter((l) => l.status === 'Reserved').length
  const free = locations.value.filter((l) => l.status === 'Free').length
  const disabled = locations.value.filter((l) => l.status === 'Disabled').length
  const rate = total > 0 ? ((occupied / total) * 100).toFixed(1) : '0.0'
  return { total, occupied, locked, reserved, free, disabled, rate }
})

const todayOrdersStats = computed(() => ({
  inbound: inboundOrders.value.filter((o) => isToday(o.createdAt)).length,
  outbound: outboundOrders.value.filter((o) => isToday(o.createdAt)).length,
  move: moveOrders.value.filter((o) => isToday(o.createdAt)).length,
}))

const taskStats = computed(() => ({
  total: tasks.value.length,
  queued: tasks.value.filter((t) => t.status === 'Queued').length,
  executing: tasks.value.filter((t) => t.status === 'Executing').length,
  completed: tasks.value.filter((t) => t.status === 'Completed').length,
  failed: tasks.value.filter((t) => t.status === 'Failed').length,
}))

const locationPieOption = computed<EChartsCoreOption>(() => ({
  tooltip: { trigger: 'item' },
  legend: { bottom: 0 },
  series: [
    {
      name: '库位状态',
      type: 'pie',
      radius: ['45%', '72%'],
      data: [
        { name: '空闲', value: occupancyStats.value.free, itemStyle: { color: '#22c55e' } },
        { name: '占用', value: occupancyStats.value.occupied, itemStyle: { color: '#2563eb' } },
        { name: '入库锁定', value: occupancyStats.value.locked, itemStyle: { color: '#f59e0b' } },
        { name: '出库预留', value: occupancyStats.value.reserved, itemStyle: { color: '#8b5cf6' } },
        { name: '禁用', value: occupancyStats.value.disabled, itemStyle: { color: '#94a3b8' } },
      ],
    },
  ],
}))

const taskTypeBarOption = computed<EChartsCoreOption>(() => {
  const types: TransferTaskType[] = [
    'Inbound',
    'Outbound',
    'Move',
    'Clearance',
    'Restore',
    'Charge',
    'LeaveCharger',
  ]
  return {
    tooltip: { trigger: 'axis' },
    grid: { left: 40, right: 20, top: 20, bottom: 32 },
    xAxis: {
      type: 'category',
      data: types.map((t) => TASK_TYPE_META[t].label),
    },
    yAxis: { type: 'value', minInterval: 1 },
    series: [
      {
        name: '任务数',
        type: 'bar',
        barMaxWidth: 32,
        itemStyle: { color: '#3b82f6', borderRadius: [4, 4, 0, 0] },
        data: types.map((t) => tasks.value.filter((x) => x.type === t).length),
      },
    ],
  }
})

const layerOccupancyOption = computed<EChartsCoreOption>(() => {
  const layers = Array.from(new Set(locations.value.map((l) => l.layer))).sort((a, b) => a - b)
  const rates = layers.map((layer) => {
    const inLayer = locations.value.filter((l) => l.layer === layer)
    const occ = inLayer.filter((l) => l.status === 'Occupied').length
    return inLayer.length > 0 ? Number(((occ / inLayer.length) * 100).toFixed(1)) : 0
  })
  return {
    tooltip: { trigger: 'axis', valueFormatter: (v: unknown) => `${v}%` },
    grid: { left: 56, right: 24, top: 18, bottom: 26 },
    xAxis: { type: 'value', max: 100, axisLabel: { formatter: '{value}%' } },
    yAxis: { type: 'category', data: layers.map((l) => `第 ${l} 层`) },
    series: [
      {
        name: '占用率',
        type: 'bar',
        barMaxWidth: 20,
        itemStyle: { color: '#10b981', borderRadius: [0, 4, 4, 0] },
        data: rates,
      },
    ],
  }
})

const recentTasks = computed(() => tasks.value.slice(0, 8))

/** 并行刷新仪表盘所需的仓储、单据、任务与设备快照；组件已卸载时丢弃过期响应 */
async function loadDashboard(): Promise<void> {
  loading.value = true
  try {
    const [locList, inList, outList, moveList, taskList] = await Promise.all([
      listLocationsApi(),
      listInboundOrdersApi(),
      listOutboundOrdersApi(),
      listMoveOrdersApi(),
      listTasksApi({ take: 200 }),
      deviceStore.loadDevices(),
      deviceStore.loadLowBatteryThreshold(),
    ])
    if (isUnmounted) return
    locations.value = locList
    inboundOrders.value = inList
    outboundOrders.value = outList
    moveOrders.value = moveList
    tasks.value = taskList
  } catch (err) {
    if (!isUnmounted) {
      ElMessage.error(err instanceof Error ? err.message : '加载仪表盘统计失败')
    }
  } finally {
    if (!isUnmounted) {
      loading.value = false
    }
  }
}

onMounted(async () => {
  await loadDashboard()
  // 防止异步快照加载期间页面卸载或登出导致幽灵连接启动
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
  unsubs = [
    realtime.on('TaskCompleted', () => void loadDashboard()),
    realtime.on('TaskFailed', () => void loadDashboard()),
    realtime.on('LayoutPublished', () => void loadDashboard()),
  ]
})

onBeforeUnmount(() => {
  isUnmounted = true
  for (const off of unsubs) off()
  unsubs = []
  if (realtimeStarted) {
    deviceStore.stopRealtime()
    realtimeStarted = false
  }
})
</script>

<template>
  <div class="dashboard-page">
    <div class="top-bar">
      <div class="quick-links">
        <el-button type="primary" size="small" @click="router.push('/warehouse/monitor')">
          打开实时监控大屏
        </el-button>
        <el-button size="small" @click="router.push('/warehouse/modeler')">仓库建模器</el-button>
        <el-button size="small" @click="router.push('/operations/tasks')">任务中心</el-button>
      </div>
      <el-button size="small" :icon="Refresh" :loading="loading" @click="loadDashboard">刷新</el-button>
    </div>

    <el-row :gutter="14">
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">库位占用率</div>
          <div class="kpi-value">{{ occupancyStats.rate }}%</div>
          <div class="kpi-sub">
            占用 {{ occupancyStats.occupied }} / 总计 {{ occupancyStats.total }}（空闲 {{ occupancyStats.free }}）
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">今日出入库</div>
          <div class="kpi-value">{{ todayOrdersStats.inbound + todayOrdersStats.outbound }}</div>
          <div class="kpi-sub">
            入库 {{ todayOrdersStats.inbound }} · 出库 {{ todayOrdersStats.outbound }} · 移库 {{ todayOrdersStats.move }}
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">搬运任务统计</div>
          <div class="kpi-value">{{ taskStats.executing + taskStats.queued }}</div>
          <div class="kpi-sub">
            执行 {{ taskStats.executing }} · 排队 {{ taskStats.queued }} · 完成 {{ taskStats.completed }} · 失败 {{ taskStats.failed }}
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">设备在线状态</div>
          <div class="kpi-value">{{ deviceStore.onlineCount }} / {{ deviceStore.devices.length }}</div>
          <div class="kpi-sub">
            故障 {{ deviceStore.faultCount }} · 低电量 {{ deviceStore.lowBatteryDevices.length }}
          </div>
        </el-card>
      </el-col>
    </el-row>

    <el-row :gutter="14">
      <el-col :xs="24" :lg="8">
        <el-card shadow="never" header="库位状态分布">
          <EChartPanel :option="locationPieOption" height="250px" />
        </el-card>
      </el-col>
      <el-col :xs="24" :lg="10">
        <el-card shadow="never" header="搬运任务类型分布">
          <EChartPanel :option="taskTypeBarOption" height="250px" />
        </el-card>
      </el-col>
      <el-col :xs="24" :lg="6">
        <el-card shadow="never" header="各楼层库位占用率">
          <EChartPanel :option="layerOccupancyOption" height="250px" />
        </el-card>
      </el-col>
    </el-row>

    <el-card shadow="never" header="最近搬运任务">
      <el-table :data="recentTasks" size="small" border>
        <el-table-column prop="taskNo" label="任务号" width="150" />
        <el-table-column label="类型" width="105">
          <template #default="{ row }">
            <el-tag size="small" :type="TASK_TYPE_META[row.type as TransferTaskType]?.type ?? 'info'">
              {{ TASK_TYPE_META[row.type as TransferTaskType]?.label ?? row.type }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="105">
          <template #default="{ row }">
            <el-tag size="small" :type="TASK_STATUS_META[row.status as TransferTaskStatus]?.type ?? 'info'">
              {{ TASK_STATUS_META[row.status as TransferTaskStatus]?.label ?? row.status }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="路径">
          <template #default="{ row }">{{ row.sourceCode }} → {{ row.targetCode }}</template>
        </el-table-column>
        <el-table-column label="创建时间" width="165">
          <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.dashboard-page {
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.top-bar {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.quick-links {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.kpi-card {
  height: 112px;
}
.kpi-label {
  font-size: 13px;
  color: var(--wcs-text-muted);
}
.kpi-value {
  font-size: 26px;
  font-weight: 700;
  margin: 6px 0 4px;
}
.kpi-sub {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
</style>
