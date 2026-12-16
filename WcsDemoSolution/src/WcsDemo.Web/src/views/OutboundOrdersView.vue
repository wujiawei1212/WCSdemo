<script setup lang="ts">
/**
 * 出库单管理页面。
 * 数据流：并行加载出库单、物料、库位、容器、当前发布布局中的输送线以及处于 WaitingPickup 状态的待搬离任务，实现「新建出库单 → 整托分配 → 开始拣货 → 确认已搬离」全流程闭环。
 * 联动展示：从出库单明细提取目标输送线并在列表及详情抽屉中高亮提示接货口坐标；若详情抽屉已打开，刷新时同步更新 currentOrder 引用。
 * 权限边界：所有已登录角色可查看单据、接货口指引与关联任务；仅 isOperatorOrAbove 可创建、分配、拣货、取消及确认货物搬离。
 */
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, ElNotification } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  allocateOutboundOrderApi,
  cancelOutboundOrderApi,
  createOutboundOrderApi,
  listOutboundOrdersApi,
  pickOutboundOrderApi,
} from '@/api/orders'
import { listItemsApi } from '@/api/items'
import { getCurrentLayoutApi } from '@/api/layouts'
import { listLocationsApi } from '@/api/locations'
import { listContainersApi } from '@/api/inventory'
import { confirmTaskPickupApi, listTasksApi } from '@/api/tasks'
import { useAuth } from '@/composables/useAuth'
import type { LayoutDeviceModel } from '@/types/layout'
import type { TransferTaskDto } from '@/types/wcs'
import type {
  ContainerViewDto,
  ItemDto,
  LocationDto,
  OutboundOrderDto,
  OutboundOrderLineDto,
  OutboundOrderStatus,
} from '@/types/wms'
import { OUTBOUND_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const statusFilter = ref<OutboundOrderStatus | ''>('')
const orders = ref<OutboundOrderDto[]>([])
const items = ref<ItemDto[]>([])
const locations = ref<LocationDto[]>([])
const containers = ref<ContainerViewDto[]>([])
const conveyors = ref<LayoutDeviceModel[]>([])
const waitingPickupTasks = ref<TransferTaskDto[]>([])
const confirmingTaskId = ref<number | null>(null)
const busyOrders = ref<Record<string, boolean>>({})

const createDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<OutboundOrderDto | null>(null)

const createForm = reactive({
  orderNo: '',
  lines: [{ itemId: null as number | null, quantity: 10 }],
})

const itemMap = computed(() => new Map(items.value.map((i) => [i.id, i])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))
const containerMap = computed(() => new Map(containers.value.map((c) => [c.id, c])))
const conveyorMap = computed(() => new Map(conveyors.value.map((c) => [c.deviceId.toUpperCase(), c])))
/** 按出库单号聚合待搬离（WaitingPickup）的搬运任务，驱动列表行内与详情抽屉的接货确认按钮 */
const waitingTasksByOrderNo = computed(() => {
  const map = new Map<string, TransferTaskDto[]>()
  for (const task of waitingPickupTasks.value) {
    if (!task.orderNo) continue
    const list = map.get(task.orderNo) ?? []
    list.push(task)
    map.set(task.orderNo, list)
  }
  return map
})

function isOrderBusy(orderNo: string): boolean {
  return Boolean(busyOrders.value[orderNo])
}

function setOrderBusy(orderNo: string, busy: boolean): void {
  if (busy) {
    busyOrders.value = { ...busyOrders.value, [orderNo]: true }
  } else {
    const next = { ...busyOrders.value }
    delete next[orderNo]
    busyOrders.value = next
  }
}

/** 并行刷新出库单与关联基础/任务快照，允许布局未发布或待搬离查询降级为空数组 */
async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, itemList, locList, containerList, layout, waitingTasks] = await Promise.all([
      listOutboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
      listContainersApi(),
      getCurrentLayoutApi().catch(() => null),
      listTasksApi({ status: 'WaitingPickup' }).catch(() => []),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
    containers.value = containerList
    conveyors.value = layout ? layout.devices.filter((d) => d.kind === 'Conveyor') : []
    waitingPickupTasks.value = waitingTasks
    if (currentOrder.value) {
      const refreshed = orderList.find((o) => o.orderNo === currentOrder.value!.orderNo)
      if (refreshed) currentOrder.value = refreshed
    }
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载出库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.orderNo = ''
  createForm.lines = [{ itemId: items.value[0]?.id ?? null, quantity: 10 }]
  createDialogOpen.value = true
}

function addLine(): void {
  createForm.lines.push({ itemId: items.value[0]?.id ?? null, quantity: 1 })
}

function removeLine(index: number): void {
  if (createForm.lines.length <= 1) return
  createForm.lines.splice(index, 1)
}

async function handleCreate(): Promise<void> {
  if (submitting.value) return
  const validLines = createForm.lines.filter((l) => l.itemId != null && l.quantity > 0)
  if (validLines.length !== createForm.lines.length || validLines.length === 0) {
    ElMessage.warning('请完整选择物料并填写大于 0 的数量')
    return
  }
  submitting.value = true
  try {
    await createOutboundOrderApi({
      orderNo: createForm.orderNo.trim() || null,
      lines: validLines.map((l) => ({ itemId: l.itemId!, quantity: l.quantity })),
    })
    ElMessage.success('出库单创建成功')
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建出库单失败')
  } finally {
    submitting.value = false
  }
}

/** 触发后端整托库存匹配并锁定源容器与目标出库输送线 */
async function handleAllocate(order: OutboundOrderDto): Promise<void> {
  if (isOrderBusy(order.orderNo)) return
  setOrderBusy(order.orderNo, true)
  try {
    await allocateOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 整托分配完成`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '整托分配失败')
  } finally {
    setOrderBusy(order.orderNo, false)
  }
}

/** 经二次确认后开始拣货，系统自动编排清障移库与出库任务并弹出目标接货口通知 */
async function handlePick(order: OutboundOrderDto): Promise<void> {
  if (isOrderBusy(order.orderNo)) return
  setOrderBusy(order.orderNo, true)
  try {
    try {
      await ElMessageBox.confirm(
        `确认对出库单 ${order.orderNo} 开始拣货？若源库位受阻系统将自动编排清障移库。`,
        '开始拣货确认',
        { type: 'info' },
      )
    } catch {
      return
    }
    const pickedOrder = await pickOutboundOrderApi(order.orderNo)
    const assignedConveyors = getOrderConveyors(pickedOrder)
    const conveyorGuide =
      assignedConveyors.length > 0
        ? `出库单 ${pickedOrder.orderNo} 已开始拣货，请前往 ${assignedConveyors.map(formatConveyorWithCoord).join('、')} 等待搬运`
        : `出库单 ${pickedOrder.orderNo} 已开始拣货并生成出库任务`
    ElNotification.success({
      title: '已分配出库输送线（请前往接货）',
      message: conveyorGuide,
      duration: 8000,
    })
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '开始拣货失败')
  } finally {
    setOrderBusy(order.orderNo, false)
  }
}

async function handleCancel(order: OutboundOrderDto): Promise<void> {
  if (isOrderBusy(order.orderNo)) return
  setOrderBusy(order.orderNo, true)
  try {
    try {
      await ElMessageBox.confirm(`确认取消出库单 ${order.orderNo}？`, '取消确认', { type: 'warning' })
    } catch {
      return
    }
    await cancelOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 已取消`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '取消出库单失败')
  } finally {
    setOrderBusy(order.orderNo, false)
  }
}

function openDetail(order: OutboundOrderDto): void {
  currentOrder.value = order
  detailDrawerOpen.value = true
}

function itemDisplay(itemId: number): string {
  const item = itemMap.value.get(itemId)
  return item ? `${item.sku} - ${item.name}` : `物料 #${itemId}`
}

function summarizeLines(lines: OutboundOrderLineDto[]): string {
  return lines.map((l) => `${itemDisplay(l.itemId)} × ${l.quantity}`).join('；')
}

function containerDisplay(containerId: number | null): string {
  if (!containerId) return '--'
  return containerMap.value.get(containerId)?.barcode ?? `容器 #${containerId}`
}

function locationDisplay(locationId: number | null): string {
  if (!locationId) return '--'
  return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
}

/** 提取并去重出库单各明细分配的目标出库输送线编号（大小写不敏感去重） */
function getOrderConveyors(order: OutboundOrderDto): string[] {
  const seen = new Set<string>()
  const result: string[] = []
  for (const line of order.lines) {
    const cid = line.targetConveyorId?.trim()
    if (cid && !seen.has(cid.toUpperCase())) {
      seen.add(cid.toUpperCase())
      result.push(cid)
    }
  }
  return result
}

function formatConveyorTag(deviceId: string): string {
  const conv = conveyorMap.value.get(deviceId.toUpperCase())
  return conv ? `${deviceId} · ${conv.layer}层 R${conv.row}-C${conv.column}` : deviceId
}

function formatConveyorWithCoord(deviceId: string): string {
  const conv = conveyorMap.value.get(deviceId.toUpperCase())
  return conv ? `${deviceId} (${conv.layer}层 R${conv.row}-C${conv.column})` : deviceId
}

function getOrderWaitingTasks(orderNo: string): TransferTaskDto[] {
  return waitingTasksByOrderNo.value.get(orderNo) ?? []
}

/** 人工确认出库任务在输送线口已被搬离，释放站台通道占用的同时刷新单据与待搬离列表 */
async function handleConfirmPickup(task: TransferTaskDto): Promise<void> {
  if (confirmingTaskId.value !== null) return
  confirmingTaskId.value = task.id
  try {
    await confirmTaskPickupApi(task.id)
    ElMessage.success(`已确认 ${task.targetCode} 货物搬离，输送线通道已释放`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '确认搬离失败')
  } finally {
    confirmingTaskId.value = null
  }
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 140px" @change="loadAll">
          <el-option v-for="(meta, key) in OUTBOUND_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建出库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="出库单号" width="180" />
      <el-table-column label="状态" width="110">
        <template #default="{ row }">
          <el-tag size="small" :type="OUTBOUND_STATUS_META[row.status as OutboundOrderStatus]?.type ?? 'info'">
            {{ OUTBOUND_STATUS_META[row.status as OutboundOrderStatus]?.label ?? row.status }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="出库输送线（接货口）" min-width="255">
        <template #default="{ row }">
          <div class="conveyor-cell">
            <template v-if="getOrderConveyors(row).length > 0">
              <el-tag
                v-for="cid in getOrderConveyors(row)"
                :key="cid"
                effect="dark"
                :type="row.status === 'Picking' ? 'warning' : 'success'"
                class="conveyor-highlight-tag"
              >
                {{ formatConveyorTag(cid) }}
              </el-tag>
            </template>
            <span v-else class="conveyor-empty">--</span>

            <template v-if="getOrderWaitingTasks(row.orderNo).length > 0">
              <el-tag effect="dark" type="danger" size="small" class="waiting-pickup-badge">
                待搬离 {{ getOrderWaitingTasks(row.orderNo).length }}
              </el-tag>
              <el-button
                v-for="wt in isOperatorOrAbove ? getOrderWaitingTasks(row.orderNo) : []"
                :key="wt.id"
                size="small"
                type="warning"
                :loading="confirmingTaskId === wt.id"
                :data-testid="`confirm-pickup-task-${wt.id}`"
                @click="handleConfirmPickup(wt)"
              >
                确认已搬离
              </el-button>
            </template>
          </div>
        </template>
      </el-table-column>
      <el-table-column label="明细汇总" min-width="220">
        <template #default="{ row }">{{ summarizeLines(row.lines) }}</template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="280" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openDetail(row)">详情</el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Created'"
            size="small"
            link
            type="warning"
            :loading="isOrderBusy(row.orderNo)"
            :disabled="isOrderBusy(row.orderNo)"
            :data-testid="`allocate-${row.orderNo}`"
            @click="handleAllocate(row)"
          >
            整托分配
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Allocated'"
            size="small"
            link
            type="success"
            :loading="isOrderBusy(row.orderNo)"
            :disabled="isOrderBusy(row.orderNo)"
            :data-testid="`pick-${row.orderNo}`"
            @click="handlePick(row)"
          >
            开始拣货
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && (row.status === 'Created' || row.status === 'Allocated')"
            size="small"
            link
            type="danger"
            :loading="isOrderBusy(row.orderNo)"
            :disabled="isOrderBusy(row.orderNo)"
            :data-testid="`cancel-${row.orderNo}`"
            @click="handleCancel(row)"
          >
            取消
          </el-button>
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

    <el-dialog v-model="createDialogOpen" title="新建出库单（整托匹配）" width="580px" destroy-on-close>
      <el-form label-width="95px">
        <el-form-item label="自定义单号">
          <el-input v-model="createForm.orderNo" placeholder="留空自动生成 OUT-..." />
        </el-form-item>
        <el-form-item label="出库明细">
          <div class="lines-editor">
            <div v-for="(line, idx) in createForm.lines" :key="idx" class="line-row">
              <el-select v-model="line.itemId" placeholder="选择物料 SKU" style="flex: 1">
                <el-option
                  v-for="item in items"
                  :key="item.id"
                  :label="`${item.sku} - ${item.name}`"
                  :value="item.id"
                />
              </el-select>
              <el-input-number v-model="line.quantity" :min="1" :max="10000" style="width: 120px" />
              <el-button link type="danger" :disabled="createForm.lines.length <= 1" @click="removeLine(idx)">
                删除
              </el-button>
            </div>
            <el-button size="small" plain style="align-self: flex-start" @click="addLine">+ 添加明细行</el-button>
          </div>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建出库单</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `出库单：${currentOrder.orderNo}` : '出库单详情'" size="660px">
      <template v-if="currentOrder">
        <div
          v-if="getOrderConveyors(currentOrder).length > 0"
          class="conveyor-guide-banner"
          data-testid="outbound-conveyor-banner"
        >
          <div class="banner-head">
            <span class="banner-badge">出库接货口</span>
            <strong class="banner-conveyors">
              {{ getOrderConveyors(currentOrder).map(formatConveyorWithCoord).join('、') }}
            </strong>
          </div>
          <div class="banner-desc">请现场人员前往上述出库输送线口等待货物送达并及时搬离。</div>
          <div
            v-if="getOrderWaitingTasks(currentOrder.orderNo).length > 0"
            class="banner-waiting-bar"
          >
            <el-tag effect="dark" type="danger" size="small">货物已到达站台 · 待确认搬离</el-tag>
            <div v-if="isOperatorOrAbove" class="banner-actions">
              <el-button
                v-for="wt in getOrderWaitingTasks(currentOrder.orderNo)"
                :key="wt.id"
                type="warning"
                size="small"
                :loading="confirmingTaskId === wt.id"
                :data-testid="`drawer-confirm-pickup-${wt.id}`"
                @click="handleConfirmPickup(wt)"
              >
                确认已搬离（释放 {{ wt.targetCode }}）
              </el-button>
            </div>
          </div>
        </div>

        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ OUTBOUND_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="创建时间" :span="2">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="物料">
            <template #default="{ row }">{{ itemDisplay(row.itemId) }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="70" />
          <el-table-column label="分配容器" width="115">
            <template #default="{ row }">{{ containerDisplay(row.containerId) }}</template>
          </el-table-column>
          <el-table-column label="源库位" width="110">
            <template #default="{ row }">{{ locationDisplay(row.sourceLocationId) }}</template>
          </el-table-column>
          <el-table-column label="出库输送线" min-width="180">
            <template #default="{ row }">
              <el-tag
                v-if="row.targetConveyorId"
                effect="dark"
                :type="currentOrder.status === 'Picking' ? 'warning' : 'success'"
                class="conveyor-highlight-tag"
              >
                {{ formatConveyorTag(row.targetConveyorId) }}
              </el-tag>
              <span v-else>--</span>
            </template>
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
.lines-editor { width: 100%; display: flex; flex-direction: column; gap: 8px; }
.line-row { display: flex; gap: 8px; align-items: center; }
.conveyor-cell { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.conveyor-highlight-tag { font-weight: 700; letter-spacing: 0.2px; }
.conveyor-empty { color: var(--wcs-text-muted); }
.waiting-pickup-badge { font-weight: 600; }
.conveyor-guide-banner {
  margin-bottom: 14px;
  padding: 14px 16px;
  border-radius: 10px;
  border: 2px solid #ea580c;
  background: linear-gradient(135deg, #fff7ed 0%, #ffedd5 100%);
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.banner-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.banner-badge {
  background: #ea580c;
  color: #ffffff;
  font-size: 12px;
  font-weight: 700;
  padding: 2px 8px;
  border-radius: 4px;
}
.banner-conveyors { font-size: 17px; color: #9a3412; letter-spacing: 0.3px; }
.banner-desc { font-size: 13px; color: #7c2d12; }
.banner-waiting-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding-top: 8px;
  border-top: 1px dashed #fdba74;
}
.banner-actions { display: flex; flex-wrap: wrap; gap: 8px; }
</style>
