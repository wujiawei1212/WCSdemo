<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  cancelInboundOrderApi,
  createInboundOrderApi,
  listInboundOrdersApi,
  receiveInboundOrderApi,
} from '@/api/orders'
import { createItemApi, listItemsApi } from '@/api/items'
import { listLocationsApi } from '@/api/locations'
import { useAuth } from '@/composables/useAuth'
import type {
  InboundOrderDto,
  InboundOrderLineDto,
  InboundOrderStatus,
  ItemDto,
  LocationDto,
} from '@/types/wms'
import { INBOUND_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const quickSubmitting = ref(false)
const statusFilter = ref<InboundOrderStatus | ''>('')
const orders = ref<InboundOrderDto[]>([])
const items = ref<ItemDto[]>([])
const locations = ref<LocationDto[]>([])
const busyOrders = ref<Record<string, boolean>>({})

const createDialogOpen = ref(false)
const quickItemDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<InboundOrderDto | null>(null)

const createForm = reactive({
  orderNo: '',
  lines: [{ itemId: null as number | null, quantity: 10 }],
})

const quickItemForm = reactive({
  sku: '',
  name: '',
  specification: '',
})

const itemMap = computed(() => new Map(items.value.map((i) => [i.id, i])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))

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
    const [orderList, itemList, locList] = await Promise.all([
      listInboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载入库单失败')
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
    ElMessage.warning('请为每条明细选择物料并填写大于 0 的数量')
    return
  }
  submitting.value = true
  try {
    await createInboundOrderApi({
      orderNo: createForm.orderNo.trim() || null,
      lines: validLines.map((l) => ({ itemId: l.itemId!, quantity: l.quantity })),
    })
    ElMessage.success('入库单创建成功')
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建入库单失败')
  } finally {
    submitting.value = false
  }
}

async function handleQuickCreateItem(): Promise<void> {
  if (quickSubmitting.value) return
  if (!quickItemForm.sku.trim() || !quickItemForm.name.trim()) {
    ElMessage.warning('请填写 SKU 与物料名称')
    return
  }
  quickSubmitting.value = true
  try {
    const created = await createItemApi({
      sku: quickItemForm.sku.trim(),
      name: quickItemForm.name.trim(),
      specification: quickItemForm.specification.trim() || null,
    })
    items.value = [...items.value, created]
    if (createForm.lines[0] && createForm.lines[0].itemId == null) {
      createForm.lines[0].itemId = created.id
    }
    quickItemForm.sku = ''
    quickItemForm.name = ''
    quickItemForm.specification = ''
    quickItemDialogOpen.value = false
    ElMessage.success(`物料 ${created.sku} 创建成功`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建物料失败')
  } finally {
    quickSubmitting.value = false
  }
}

async function handleReceive(order: InboundOrderDto): Promise<void> {
  if (isOrderBusy(order.orderNo)) return
  setOrderBusy(order.orderNo, true)
  try {
    try {
      await ElMessageBox.confirm(
        `确认对入库单 ${order.orderNo} 开始收货？系统将自动分配库位、校验可达性并下发搬运任务。`,
        '收货确认',
        { type: 'info' },
      )
    } catch {
      return
    }
    await receiveInboundOrderApi(order.orderNo)
    ElMessage.success(`入库单 ${order.orderNo} 已开始收货并生成任务`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '收货失败')
  } finally {
    setOrderBusy(order.orderNo, false)
  }
}

async function handleCancel(order: InboundOrderDto): Promise<void> {
  if (isOrderBusy(order.orderNo)) return
  setOrderBusy(order.orderNo, true)
  try {
    try {
      await ElMessageBox.confirm(`确认取消入库单 ${order.orderNo}？`, '取消确认', { type: 'warning' })
    } catch {
      return
    }
    await cancelInboundOrderApi(order.orderNo)
    ElMessage.success(`入库单 ${order.orderNo} 已取消`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '取消失败')
  } finally {
    setOrderBusy(order.orderNo, false)
  }
}

function openDetail(order: InboundOrderDto): void {
  currentOrder.value = order
  detailDrawerOpen.value = true
}

function itemDisplay(itemId: number): string {
  const item = itemMap.value.get(itemId)
  return item ? `${item.sku} - ${item.name}` : `物料 #${itemId}`
}

function summarizeLines(lines: InboundOrderLineDto[]): string {
  return lines.map((l) => `${itemDisplay(l.itemId)} × ${l.quantity}`).join('；')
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
          <el-option v-for="(meta, key) in INBOUND_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建入库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="入库单号" width="180" />
      <el-table-column label="状态" width="110">
        <template #default="{ row }">
          <el-tag size="small" :type="INBOUND_STATUS_META[row.status as InboundOrderStatus]?.type ?? 'info'">
            {{ INBOUND_STATUS_META[row.status as InboundOrderStatus]?.label ?? row.status }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="明细汇总" min-width="240">
        <template #default="{ row }">{{ summarizeLines(row.lines) }}</template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="240" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openDetail(row)">详情</el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Created'"
            size="small"
            link
            type="success"
            :loading="isOrderBusy(row.orderNo)"
            :disabled="isOrderBusy(row.orderNo)"
            :data-testid="`receive-${row.orderNo}`"
            @click="handleReceive(row)"
          >
            收货确认
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && (row.status === 'Created' || row.status === 'Receiving')"
            size="small"
            link
            type="danger"
            :loading="isOrderBusy(row.orderNo)"
            :disabled="isOrderBusy(row.orderNo)"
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

    <el-dialog v-model="createDialogOpen" title="新建入库单" width="600px" destroy-on-close>
      <el-form label-width="95px">
        <el-form-item label="自定义单号">
          <el-input v-model="createForm.orderNo" placeholder="留空自动生成 IN-..." />
        </el-form-item>
        <el-form-item label="入库明细">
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
            <div class="line-tools">
              <el-button size="small" plain @click="addLine">+ 添加明细行</el-button>
              <el-button size="small" link type="primary" @click="quickItemDialogOpen = true">
                没有目标物料？快捷新建物料
              </el-button>
            </div>
          </div>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建入库单</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="quickItemDialogOpen" title="快捷新建物料" width="420px" destroy-on-close>
      <el-form label-width="80px">
        <el-form-item label="SKU"><el-input v-model="quickItemForm.sku" placeholder="如 SKU-1001" /></el-form-item>
        <el-form-item label="名称"><el-input v-model="quickItemForm.name" placeholder="如 精密轴承" /></el-form-item>
        <el-form-item label="规格"><el-input v-model="quickItemForm.specification" placeholder="可选" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="quickItemDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="quickSubmitting" @click="handleQuickCreateItem">保存物料</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `入库单：${currentOrder.orderNo}` : '入库单详情'" size="520px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ INBOUND_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="创建时间" :span="2">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="物料">
            <template #default="{ row }">{{ itemDisplay(row.itemId) }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="80" />
          <el-table-column label="分配目标库位" width="130">
            <template #default="{ row }">{{ locationDisplay(row.targetLocationId) }}</template>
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
.line-tools { display: flex; justify-content: space-between; align-items: center; }
</style>
