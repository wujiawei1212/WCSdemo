<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  allocateOutboundOrderApi,
  cancelOutboundOrderApi,
  createOutboundOrderApi,
  listOutboundOrdersApi,
  pickOutboundOrderApi,
} from '@/api/orders'
import { listItemsApi } from '@/api/items'
import { listLocationsApi } from '@/api/locations'
import { listContainersApi } from '@/api/inventory'
import { useAuth } from '@/composables/useAuth'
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

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, itemList, locList, containerList] = await Promise.all([
      listOutboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
      listContainersApi(),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
    containers.value = containerList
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
    await pickOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 已开始拣货并生成出库任务`)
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
      <el-table-column label="明细汇总" min-width="240">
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

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `出库单：${currentOrder.orderNo}` : '出库单详情'" size="560px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ OUTBOUND_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="创建时间" :span="2">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="物料">
            <template #default="{ row }">{{ itemDisplay(row.itemId) }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="75" />
          <el-table-column label="分配容器" width="120">
            <template #default="{ row }">{{ containerDisplay(row.containerId) }}</template>
          </el-table-column>
          <el-table-column label="源库位" width="115">
            <template #default="{ row }">{{ locationDisplay(row.sourceLocationId) }}</template>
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
</style>
