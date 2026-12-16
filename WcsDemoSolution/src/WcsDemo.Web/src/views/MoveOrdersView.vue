<script setup lang="ts">
/**
 * 移库单管理页面。
 * 职责：统一展示业务主动发起的移库单与清障/恢复自动生成的移库单，支持创建同层/跨层业务移库单、查看路径明细，并支持点击父任务号跳转 Tasks 任务中心。
 * 数据流：并行拉取移库单、容器与库位列表；端点展示优先采用后端返回的真实库位/缓冲位编码，缺失时回落本地缓存或 ID 兜底。
 * 权限边界：所有已登录角色可只读查看与跳转关联任务；仅 isOperatorOrAbove 可新建并启动业务移库单。
 */
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { createMoveOrderApi, listMoveOrdersApi } from '@/api/orders'
import { listContainersApi } from '@/api/inventory'
import { listLocationsApi } from '@/api/locations'
import { useAuth } from '@/composables/useAuth'
import type { ContainerViewDto, LocationDto, MoveOrderDto, MoveOrderStatus } from '@/types/wms'
import { MOVE_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const statusFilter = ref<MoveOrderStatus | ''>('')
const orders = ref<MoveOrderDto[]>([])
const containers = ref<ContainerViewDto[]>([])
const locations = ref<LocationDto[]>([])

const createDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<MoveOrderDto | null>(null)

const createForm = reactive({
  containerId: null as number | null,
  targetLocationId: null as number | null,
})

const inStockContainers = computed(() =>
  containers.value.filter((c) => c.status === 'InStock' && c.locationId != null),
)
const freeLocations = computed(() => locations.value.filter((l) => l.status === 'Free'))
const containerMap = computed(() => new Map(containers.value.map((c) => [c.id, c])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))

/** 根据源容器与目标库位所在楼层实时提示同层直达或经提升机跨层移库 */
const moveTypeHint = computed(() => {
  const container = createForm.containerId ? containerMap.value.get(createForm.containerId) : null
  const target = createForm.targetLocationId ? locationMap.value.get(createForm.targetLocationId) : null
  if (!container || !target || container.layer == null) return ''
  return container.layer === target.layer
    ? '同层移库（穿梭车直达）'
    : `跨层移库（L${container.layer} → L${target.layer}，经提升机换层）`
})

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, containerList, locList] = await Promise.all([
      listMoveOrdersApi(statusFilter.value || null),
      listContainersApi(),
      listLocationsApi(),
    ])
    orders.value = orderList
    containers.value = containerList
    locations.value = locList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载移库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.containerId = inStockContainers.value[0]?.id ?? null
  createForm.targetLocationId = freeLocations.value[0]?.id ?? null
  createDialogOpen.value = true
}

async function handleCreate(): Promise<void> {
  if (submitting.value) return
  if (!createForm.containerId || !createForm.targetLocationId) {
    ElMessage.warning('请选择源在库容器与目标空闲库位')
    return
  }
  submitting.value = true
  try {
    const created = await createMoveOrderApi({
      containerId: createForm.containerId,
      targetLocationId: createForm.targetLocationId,
    })
    ElMessage.success(`移库单 ${created.orderNo} 已创建并启动`)
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建移库单失败')
  } finally {
    submitting.value = false
  }
}

function openDetail(order: MoveOrderDto): void {
  currentOrder.value = order
  detailDrawerOpen.value = true
}

/** 格式化移库端点名称：优先使用后端返回真实库位/缓冲位编码，缺失时再按 ID 查找或兜底展示 */
function formatEndpoint(
  locationId: number | null,
  bufferId: number | null,
  locationCode?: string | null,
  bufferCode?: string | null,
): string {
  if (locationCode) return locationCode
  if (bufferCode) return bufferCode
  if (locationId != null) return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}

function formatParentTask(order: MoveOrderDto): string {
  if (order.parentTaskNo) return order.parentTaskNo
  if (order.parentTaskId != null) return `#${order.parentTaskId}`
  return '--'
}

/** 携带父任务号跳转到任务中心（Tasks）并自动触发搜索定位 */
function jumpToParentTask(taskNo: string): void {
  void router.push({ name: 'Tasks', query: { taskNo } })
}

function formatContainer(containerId: number): string {
  const c = containerMap.value.get(containerId)
  return c ? `${c.barcode} (${c.sku})` : `容器 #${containerId}`
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 140px" @change="loadAll">
          <el-option v-for="(meta, key) in MOVE_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建业务移库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="移库单号" width="180" />
      <el-table-column label="来源类型" width="115">
        <template #default="{ row }">
          <el-tag size="small" :type="row.parentTaskId ? 'warning' : 'primary'" effect="plain">
            {{ row.parentTaskId ? '清障/恢复' : '业务移库' }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="105">
        <template #default="{ row }">
          <el-tag size="small" :type="MOVE_STATUS_META[row.status as MoveOrderStatus]?.type ?? 'info'">
            {{ MOVE_STATUS_META[row.status as MoveOrderStatus]?.label ?? row.status }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="移库路径" min-width="260">
        <template #default="{ row }">
          <div v-for="line in row.lines" :key="line.id">
            {{ formatContainer(line.containerId) }}：
            {{ formatEndpoint(line.sourceLocationId, line.sourceBufferId, line.sourceLocationCode, line.sourceBufferCode) }} →
            {{ formatEndpoint(line.targetLocationId, line.targetBufferId, line.targetLocationCode, line.targetBufferCode) }}
          </div>
        </template>
      </el-table-column>
      <el-table-column label="关联父任务" min-width="195" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button
            v-if="row.parentTaskNo"
            size="small"
            link
            type="primary"
            :data-testid="`move-parent-task-${row.id}`"
            @click="jumpToParentTask(row.parentTaskNo)"
          >
            {{ row.parentTaskNo }}
          </el-button>
          <span v-else>{{ formatParentTask(row) }}</span>
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="160" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openDetail(row)">详情</el-button>
          <el-button
            size="small"
            link
            @click="router.push({ name: 'Tasks', query: { orderNo: row.orderNo } })"
          >
            关联任务
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createDialogOpen" title="新建业务移库单" width="540px" destroy-on-close>
      <el-form label-width="110px">
        <el-form-item label="源在库容器">
          <el-select v-model="createForm.containerId" filterable placeholder="选择在库容器" style="width: 100%">
            <el-option
              v-for="c in inStockContainers"
              :key="c.id"
              :label="`${c.barcode} | ${c.sku} × ${c.quantity} | 当前 ${c.locationCode}`"
              :value="c.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="目标空闲库位">
          <el-select v-model="createForm.targetLocationId" filterable placeholder="选择目标空闲库位" style="width: 100%">
            <el-option
              v-for="loc in freeLocations"
              :key="loc.id"
              :label="`${loc.code}（第 ${loc.layer} 层）`"
              :value="loc.id"
            />
          </el-select>
        </el-form-item>
        <el-alert v-if="moveTypeHint" :title="moveTypeHint" type="info" :closable="false" show-icon />
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建并启动移库</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `移库单：${currentOrder.orderNo}` : '移库单详情'" size="540px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ MOVE_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="关联父任务">
            <el-button
              v-if="currentOrder.parentTaskNo"
              size="small"
              link
              type="primary"
              @click="jumpToParentTask(currentOrder.parentTaskNo)"
            >
              {{ currentOrder.parentTaskNo }}
            </el-button>
            <span v-else>{{ currentOrder.parentTaskId ? `#${currentOrder.parentTaskId}` : '业务主动发起' }}</span>
          </el-descriptions-item>
          <el-descriptions-item label="创建时间">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="容器">
            <template #default="{ row }">{{ formatContainer(row.containerId) }}</template>
          </el-table-column>
          <el-table-column label="起点">
            <template #default="{ row }">{{ formatEndpoint(row.sourceLocationId, row.sourceBufferId, row.sourceLocationCode, row.sourceBufferCode) }}</template>
          </el-table-column>
          <el-table-column label="终点">
            <template #default="{ row }">{{ formatEndpoint(row.targetLocationId, row.targetBufferId, row.targetLocationCode, row.targetBufferCode) }}</template>
          </el-table-column>
        </el-table>
      </template>
    </el-drawer>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters, .actions { display: flex; gap: 10px; align-items: center; }
</style>
