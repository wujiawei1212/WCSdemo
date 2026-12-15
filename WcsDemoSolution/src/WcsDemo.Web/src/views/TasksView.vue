<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { confirmTaskPickupApi, listTasksApi, requeueTaskApi } from '@/api/tasks'
import { useAuthStore } from '@/stores/auth'
import { useRealtime } from '@/composables/useRealtime'
import { useAuth } from '@/composables/useAuth'
import TaskDetailDrawer from '@/components/tasks/TaskDetailDrawer.vue'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'
import type { TransferTaskDto } from '@/types/wcs'
import { TASK_STATUS_META, TASK_TYPE_META, formatDateTime, type TagType } from '@/utils/formatters'

const route = useRoute()
const authStore = useAuthStore()
const { isOperatorOrAbove } = useAuth()

function readQueryKeyword(): string {
  const raw = route.query.orderNo ?? route.query.taskNo
  if (Array.isArray(raw)) return typeof raw[0] === 'string' ? raw[0] : ''
  return typeof raw === 'string' ? raw : ''
}

const loading = ref(false)
const tasks = ref<TransferTaskDto[]>([])
const statusFilter = ref<TransferTaskStatus | ''>('')
const typeFilter = ref<TransferTaskType | ''>('')
const keyword = ref(readQueryKeyword())
const take = ref(200)
const drawerOpen = ref(false)
const selectedTask = ref<TransferTaskDto | null>(null)
const requeueingId = ref<number | null>(null)
const confirmingPickupId = ref<number | null>(null)

let unsubs: Array<() => void> = []
let isUnmounted = false
let loadSeq = 0

watch(
  () => [route.query.orderNo, route.query.taskNo],
  () => {
    keyword.value = readQueryKeyword()
  },
)

const filteredTasks = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  if (!kw) return tasks.value
  return tasks.value.filter(
    (t) =>
      t.taskNo.toLowerCase().includes(kw) ||
      (t.orderNo ?? '').toLowerCase().includes(kw) ||
      (t.parentTaskNo ?? '').toLowerCase().includes(kw) ||
      t.sourceCode.toLowerCase().includes(kw) ||
      t.targetCode.toLowerCase().includes(kw),
  )
})

function resolveParentTaskNo(task: TransferTaskDto): string | null {
  if (task.parentTaskNo) return task.parentTaskNo
  if (!task.parentTaskId) return null
  return tasks.value.find((t) => t.id === task.parentTaskId)?.taskNo ?? null
}

function handleParentTaskClick(task: TransferTaskDto): void {
  if (task.parentTaskId) {
    const found = tasks.value.find((t) => t.id === task.parentTaskId)
    if (found) {
      openDetail(found)
      return
    }
  }
  const parentNo = resolveParentTaskNo(task)
  if (parentNo) keyword.value = parentNo
}

function taskTypeMeta(type: TransferTaskType) {
  return TASK_TYPE_META[type] ?? { label: type, type: 'info' as TagType }
}

function taskStatusMeta(status: TransferTaskStatus) {
  return TASK_STATUS_META[status] ?? { label: status, type: 'info' as TagType }
}

async function loadTasks(): Promise<void> {
  const seq = ++loadSeq
  loading.value = true
  try {
    const result = await listTasksApi({
      status: statusFilter.value || null,
      type: typeFilter.value || null,
      take: take.value,
    })
    if (isUnmounted || seq !== loadSeq) return

    tasks.value = result
    if (selectedTask.value) {
      const updated = result.find((t) => t.id === selectedTask.value!.id)
      if (updated) selectedTask.value = updated
    }
  } catch (err) {
    if (isUnmounted || seq !== loadSeq) return
    ElMessage.error(err instanceof Error ? err.message : '加载任务列表失败')
  } finally {
    if (seq === loadSeq) {
      loading.value = false
    }
  }
}

function openDetail(task: TransferTaskDto): void {
  selectedTask.value = task
  drawerOpen.value = true
}

function canRequeue(task: TransferTaskDto): boolean {
  return (
    isOperatorOrAbove.value &&
    task.status === 'Failed' &&
    (task.errorCode ?? '').toUpperCase() !== 'ORDER_CANCELLED'
  )
}

function canConfirmPickup(task: TransferTaskDto): boolean {
  return isOperatorOrAbove.value && task.status === 'WaitingPickup'
}

async function handleConfirmPickup(task: TransferTaskDto): Promise<void> {
  if (confirmingPickupId.value !== null) return
  confirmingPickupId.value = task.id
  try {
    await confirmTaskPickupApi(task.id)
    if (isUnmounted) return
    ElMessage.success(`已确认任务 ${task.taskNo}（${task.targetCode}）货物搬离`)
    await loadTasks()
  } catch (err) {
    if (isUnmounted) return
    ElMessage.error(err instanceof Error ? err.message : '确认搬离失败')
  } finally {
    confirmingPickupId.value = null
  }
}

async function handleRequeue(task: TransferTaskDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确认已清理设备故障并重新下发任务 ${task.taskNo}？`,
      '重新下发确认',
      { type: 'warning', confirmButtonText: '确认重发', cancelButtonText: '取消' },
    )
  } catch {
    return
  }

  requeueingId.value = task.id
  try {
    await requeueTaskApi(task.id)
    if (isUnmounted) return
    ElMessage.success(`任务 ${task.taskNo} 已重新排队等待调度`)
    await loadTasks()
  } catch (err) {
    if (isUnmounted) return
    ElMessage.error(err instanceof Error ? err.message : '重新下发失败')
  } finally {
    requeueingId.value = null
  }
}

onMounted(async () => {
  await loadTasks()
  if (isUnmounted || !authStore.isAuthenticated) return

  const realtime = useRealtime()
  unsubs = [
    realtime.on('TaskProgress', () => void loadTasks()),
    realtime.on('TaskCompleted', () => void loadTasks()),
    realtime.on('TaskFailed', () => void loadTasks()),
    realtime.on('RelocationCreated', () => void loadTasks()),
  ]
  void realtime.connect().catch(() => {})
})

onBeforeUnmount(() => {
  isUnmounted = true
  for (const off of unsubs) off()
  unsubs = []
})
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 130px" @change="loadTasks">
          <el-option v-for="(meta, key) in TASK_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
        <el-select v-model="typeFilter" clearable placeholder="全部类型" style="width: 140px" @change="loadTasks">
          <el-option v-for="(meta, key) in TASK_TYPE_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
        <el-input v-model="keyword" clearable placeholder="搜索任务号 / 单号 / 库位" style="width: 220px" />
        <el-select v-model="take" style="width: 110px" @change="loadTasks">
          <el-option label="最近 100" :value="100" />
          <el-option label="最近 200" :value="200" />
          <el-option label="最近 500" :value="500" />
        </el-select>
      </div>
      <el-button :icon="Refresh" :loading="loading" @click="loadTasks">刷新</el-button>
    </div>

    <el-table v-loading="loading" :data="filteredTasks" border stripe>
      <el-table-column prop="taskNo" label="任务号" width="195" show-overflow-tooltip />
      <el-table-column label="类型" width="105">
        <template #default="{ row }">
          <el-tag size="small" :type="taskTypeMeta(row.type as TransferTaskType).type">
            {{ taskTypeMeta(row.type as TransferTaskType).label }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="145">
        <template #default="{ row }">
          <el-tag size="small" :type="taskStatusMeta(row.status as TransferTaskStatus).type">
            {{ taskStatusMeta(row.status as TransferTaskStatus).label }}
          </el-tag>
          <el-tag v-if="row.waitingForClearance" size="small" type="warning" style="margin-left: 4px">
            等清障
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="路径" min-width="215">
        <template #default="{ row }">
          <span>{{ row.sourceCode }} → </span>
          <el-tag
            v-if="row.type === 'Outbound'"
            size="small"
            effect="dark"
            :type="row.status === 'WaitingPickup' ? 'warning' : 'success'"
            class="task-conveyor-tag"
          >
            {{ row.targetCode }}
          </el-tag>
          <span v-else>{{ row.targetCode }}</span>
        </template>
      </el-table-column>
      <el-table-column prop="orderNo" label="关联单号" width="145">
        <template #default="{ row }">{{ row.orderNo || '--' }}</template>
      </el-table-column>
      <el-table-column label="父任务" width="195" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button
            v-if="resolveParentTaskNo(row)"
            size="small"
            link
            type="primary"
            :data-testid="`task-parent-${row.id}`"
            @click="handleParentTaskClick(row)"
          >
            {{ resolveParentTaskNo(row) }}
          </el-button>
          <span v-else>{{ row.parentTaskId ? `#${row.parentTaskId}` : '--' }}</span>
        </template>
      </el-table-column>
      <el-table-column label="改道" width="75">
        <template #default="{ row }">
          <el-tag v-if="row.rerouteCount > 0" size="small" type="warning">{{ row.rerouteCount }}</el-tag>
          <span v-else>0</span>
        </template>
      </el-table-column>
      <el-table-column prop="errorCode" label="故障码" width="130">
        <template #default="{ row }">
          <span v-if="row.errorCode" class="err-code">{{ row.errorCode }}</span>
          <span v-else>--</span>
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="165">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="215" fixed="right">
        <template #default="{ row }">
          <el-button
            size="small"
            link
            type="primary"
            :data-testid="`detail-task-${row.id}`"
            @click="openDetail(row)"
          >
            详情/时间线
          </el-button>
          <el-button
            v-if="canConfirmPickup(row)"
            size="small"
            link
            type="warning"
            :loading="confirmingPickupId === row.id"
            :data-testid="`confirm-pickup-task-${row.id}`"
            @click="handleConfirmPickup(row)"
          >
            确认搬离
          </el-button>
          <el-button
            v-if="canRequeue(row)"
            size="small"
            link
            type="danger"
            :loading="requeueingId === row.id"
            :data-testid="`requeue-task-${row.id}`"
            @click="handleRequeue(row)"
          >
            重新下发
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <TaskDetailDrawer
      v-model="drawerOpen"
      :task="selectedTask"
      :all-tasks="tasks"
      @select-task="(t) => (selectedTask = t)"
    />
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
  justify-content: space-between;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px 14px;
}
.filters {
  display: flex;
  gap: 10px;
  flex-wrap: wrap;
}
.err-code {
  color: #dc2626;
  font-weight: 600;
}
.task-conveyor-tag {
  font-weight: 700;
}
</style>
