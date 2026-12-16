<script setup lang="ts">
/**
 * 搬运任务详情抽屉组件。
 * 数据流与交互：抽屉打开或 task.id 切换时并发拉取当前任务的设备分段步骤，
 * 以及当前任务与直接子任务（清障/恢复链）的事件记录，按时间升序聚合为完整调度时间线；
 * 支持展示真实父任务号并通过 select-task 事件在父/子任务之间跳转检视。
 */
import { computed, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { listTaskEventsApi, listTaskStepsApi } from '@/api/tasks'
import type { TaskStepStatus } from '@/types/realtime'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'
import {
  TASK_EVENT_TYPE_META,
  TASK_STATUS_META,
  TASK_STEP_STATUS_META,
  TASK_TYPE_META,
  formatCoord,
  formatDateTime,
  type TagType,
} from '@/utils/formatters'

interface TimelineEntry {
  key: string
  taskNo: string
  badge: string
  tagType: TagType
  detail: string
  occurredAt: string
}

const props = defineProps<{
  /** 抽屉显隐双向绑定值 */
  modelValue: boolean
  /** 当前查看的目标任务；为空时抽屉内容为空 */
  task: TransferTaskDto | null
  /** 已加载的任务列表，用于解析父/子任务关联与跳转目标 */
  allTasks: TransferTaskDto[]
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  /** 点击父任务或清障/恢复子任务按钮时请求父视图切换当前查看任务 */
  (e: 'select-task', task: TransferTaskDto): void
}>()

const loading = ref(false)
const steps = ref<TaskStepDto[]>([])
const timeline = ref<TimelineEntry[]>([])

// 递增请求序号，用于在快速切换任务或关闭抽屉时丢弃已过期的异步响应，防止旧数据回写
let activeRequestId = 0

const parentTask = computed(() => {
  if (!props.task?.parentTaskId) return null
  return props.allTasks.find((t) => t.id === props.task!.parentTaskId) ?? null
})

const childTasks = computed(() => {
  if (!props.task) return []
  return props.allTasks.filter((t) => t.parentTaskId === props.task!.id)
})

/**
 * 优先使用后端直出的真实父任务号 parentTaskNo（避免分页或过滤导致 allTasks 未包含父任务时丢失编号），
 * 其次从 allTasks 查找，最后才退化为内部 ID 占位。
 */
const parentTaskNoDisplay = computed(() => {
  if (!props.task) return null
  return props.task.parentTaskNo ?? parentTask.value?.taskNo ?? (props.task.parentTaskId ? `#${props.task.parentTaskId}` : null)
})

function stepStatusMeta(status: TaskStepStatus) {
  return TASK_STEP_STATUS_META[status] ?? { label: status, type: 'info' as TagType }
}

/** 并发拉取当前任务步骤及主/子任务事件流，并按发生时间升序合并时间线 */
async function loadDetails(): Promise<void> {
  if (!props.task) return
  const requestId = ++activeRequestId
  loading.value = true
  try {
    const current = props.task
    // 将当前任务与所有直接子任务的事件合并到同一时间线，还原完整的清障/恢复因果顺序
    const relatedTasks = [current, ...childTasks.value]
    const [stepList, ...eventLists] = await Promise.all([
      listTaskStepsApi(current.id),
      ...relatedTasks.map((t) => listTaskEventsApi(t.id)),
    ])
    if (requestId !== activeRequestId) return

    steps.value = stepList

    const merged: TimelineEntry[] = []
    relatedTasks.forEach((t, idx) => {
      const events: TaskEventDto[] = eventLists[idx] ?? []
      const typeMeta = TASK_TYPE_META[t.type] ?? { label: t.type, type: 'info' as TagType }
      const statusMeta = TASK_STATUS_META[t.status] ?? { label: t.status, type: 'info' as TagType }

      if (t.id !== current.id) {
        merged.push({
          key: `child-create-${t.id}`,
          taskNo: t.taskNo,
          badge: typeMeta.label,
          tagType: t.type === 'Restore' ? 'success' : 'warning',
          detail: `子任务创建：${t.sourceCode} → ${t.targetCode}（状态：${statusMeta.label}）`,
          occurredAt: t.createdAt,
        })
      }
      for (const ev of events) {
        const meta = TASK_EVENT_TYPE_META[ev.type] ?? { label: ev.type, type: 'info' as TagType }
        merged.push({
          key: `ev-${t.id}-${ev.id}`,
          taskNo: t.taskNo,
          badge: meta.label,
          tagType: meta.type,
          detail: ev.detail,
          occurredAt: ev.occurredAt,
        })
      }
      if (t.id !== current.id && t.finishedAt) {
        merged.push({
          key: `child-finish-${t.id}`,
          taskNo: t.taskNo,
          badge: `${typeMeta.label}结束`,
          tagType: t.status === 'Completed' ? 'success' : 'danger',
          detail: `子任务${statusMeta.label}${t.errorCode ? `（${t.errorCode}）` : ''}`,
          occurredAt: t.finishedAt,
        })
      }
    })

    merged.sort((a, b) => Date.parse(a.occurredAt) - Date.parse(b.occurredAt))
    timeline.value = merged
  } catch (err) {
    if (requestId !== activeRequestId) return
    ElMessage.error(err instanceof Error ? err.message : '加载任务步骤与时间线失败')
  } finally {
    if (requestId === activeRequestId) {
      loading.value = false
    }
  }
}

watch(
  () => [props.modelValue, props.task?.id] as const,
  ([open]) => {
    if (open && props.task) {
      void loadDetails()
      return
    }
    // 抽屉关闭或无选中任务时主动使在途请求失效，避免关闭后异步返回重新触发 loading 或覆盖列表
    activeRequestId++
    loading.value = false
    if (!props.task) {
      steps.value = []
      timeline.value = []
    }
  },
  { immediate: true },
)
</script>

<template>
  <el-drawer
    :model-value="modelValue"
    :title="task ? `任务详情：${task.taskNo}` : '任务详情'"
    size="680px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div v-if="task" v-loading="loading" class="drawer-body">
      <el-descriptions :column="2" border size="small">
        <el-descriptions-item label="任务号">{{ task.taskNo }}</el-descriptions-item>
        <el-descriptions-item label="任务类型">
          <el-tag size="small" :type="TASK_TYPE_META[task.type].type">
            {{ TASK_TYPE_META[task.type].label }}
          </el-tag>
        </el-descriptions-item>
        <el-descriptions-item label="当前状态">
          <el-tag size="small" :type="TASK_STATUS_META[task.status].type">
            {{ TASK_STATUS_META[task.status].label }}
          </el-tag>
          <el-tag v-if="task.waitingForClearance" size="small" type="warning" style="margin-left: 6px">
            等待清障
          </el-tag>
        </el-descriptions-item>
        <el-descriptions-item label="改道次数">{{ task.rerouteCount }}</el-descriptions-item>
        <el-descriptions-item label="起点 → 终点" :span="2">
          {{ task.sourceCode }} → {{ task.targetCode }}
        </el-descriptions-item>
        <el-descriptions-item label="关联单号">{{ task.orderNo || '--' }}</el-descriptions-item>
        <el-descriptions-item label="关联父任务">
          {{ parentTaskNoDisplay || '--' }}
        </el-descriptions-item>
        <el-descriptions-item label="故障码">
          <span :class="{ 'err-text': Boolean(task.errorCode) }">{{ task.errorCode || '无' }}</span>
        </el-descriptions-item>
        <el-descriptions-item label="创建时间">{{ formatDateTime(task.createdAt) }}</el-descriptions-item>
        <el-descriptions-item label="完成时间">{{ formatDateTime(task.finishedAt) }}</el-descriptions-item>
      </el-descriptions>

      <div v-if="parentTask || childTasks.length > 0" class="relation-box">
        <div class="section-title">父子任务关联（清障 / 恢复链）</div>
        <div class="relation-chips">
          <el-button
            v-if="parentTask"
            size="small"
            plain
            data-testid="select-parent-task"
            @click="emit('select-task', parentTask)"
          >
            父任务：{{ parentTask.taskNo }}（{{ TASK_TYPE_META[parentTask.type].label }}）
          </el-button>
          <el-button
            v-for="child in childTasks"
            :key="child.id"
            size="small"
            type="warning"
            plain
            :data-testid="`select-child-task-${child.id}`"
            @click="emit('select-task', child)"
          >
            {{ TASK_TYPE_META[child.type].label }}：{{ child.taskNo }}（{{ TASK_STATUS_META[child.status].label }}）
          </el-button>
        </div>
      </div>

      <div class="section-block">
        <div class="section-title">清障、恢复与调度事件时间线 ({{ timeline.length }})</div>
        <el-empty v-if="timeline.length === 0" description="暂无调度事件记录" :image-size="48" />
        <el-timeline v-else>
          <el-timeline-item
            v-for="entry in timeline"
            :key="entry.key"
            :timestamp="formatDateTime(entry.occurredAt)"
            placement="top"
          >
            <div class="timeline-row">
              <el-tag size="small" :type="entry.tagType">{{ entry.badge }}</el-tag>
              <span class="timeline-task">{{ entry.taskNo }}</span>
            </div>
            <div class="timeline-detail">{{ entry.detail }}</div>
          </el-timeline-item>
        </el-timeline>
      </div>

      <div class="section-block">
        <div class="section-title">设备子任务步骤 ({{ steps.length }})</div>
        <el-table :data="steps" size="small" border>
          <el-table-column prop="segmentIndex" label="段" width="52" />
          <el-table-column prop="deviceId" label="设备" width="110" />
          <el-table-column prop="command" label="指令" width="95" />
          <el-table-column label="起止格" min-width="150">
            <template #default="{ row }">
              {{ formatCoord(row.fromRow, row.fromColumn, row.fromLayer) }} →
              {{ formatCoord(row.toRow, row.toColumn, row.toLayer) }}
            </template>
          </el-table-column>
          <el-table-column prop="resourceKey" label="资源键" min-width="115" show-overflow-tooltip />
          <el-table-column label="状态" width="84">
            <template #default="{ row }">
              <el-tag size="small" :type="stepStatusMeta(row.status as TaskStepStatus).type">
                {{ stepStatusMeta(row.status as TaskStepStatus).label }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="errorCode" label="故障码" width="100">
            <template #default="{ row }">{{ row.errorCode || '--' }}</template>
          </el-table-column>
        </el-table>
      </div>
    </div>
  </el-drawer>
</template>

<style scoped>
.drawer-body {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.section-block,
.relation-box {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.section-title {
  font-weight: 600;
  font-size: 14px;
}
.relation-chips {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.timeline-row {
  display: flex;
  align-items: center;
  gap: 8px;
}
.timeline-task {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.timeline-detail {
  margin-top: 4px;
  font-size: 13px;
}
.err-text {
  color: #dc2626;
  font-weight: 600;
}
</style>
