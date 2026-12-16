<script setup lang="ts">
/**
 * 入库单管理页面。
 * 数据流：并行拉取入库单、物料主数据、库位及当前发布布局中的输送线列表；支持新建多明细入库单（含第 1 层入库输送线绑定与快捷新建物料）、收货确认（分配库位并生成入库任务）及取消入库单。
 * 权限边界：所有已登录角色可查看列表、详情与跳转关联任务；仅 isOperatorOrAbove 可新建入库单、执行收货确认与取消，并通过 busyOrders 按单号防并发重复提交。
 */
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
import { getCurrentLayoutApi } from '@/api/layouts'
import { listLocationsApi } from '@/api/locations'
import { useAuth } from '@/composables/useAuth'
import type { LayoutDeviceModel } from '@/types/layout'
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
const conveyors = ref<LayoutDeviceModel[]>([])
const busyOrders = ref<Record<string, boolean>>({})

const createDialogOpen = ref(false)
const quickItemDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<InboundOrderDto | null>(null)

const createForm = reactive({
  orderNo: '',
  sourceConveyorId: '',
  lines: [{ itemId: null as number | null, quantity: 10 }],
})

const quickItemForm = reactive({
  sku: '',
  name: '',
  specification: '',
})

const itemMap = computed(() => new Map(items.value.map((i) => [i.id, i])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))
const conveyorMap = computed(() => new Map(conveyors.value.map((c) => [c.deviceId, c])))

function isOrderBusy(orderNo: string): boolean {
  return Boolean(busyOrders.value[orderNo])
}

/** 更新指定入库单的操作锁状态，防止同一单据在异步请求完成前被重复触发 */
function setOrderBusy(orderNo: string, busy: boolean): void {
  if (busy) {
    busyOrders.value = { ...busyOrders.value, [orderNo]: true }
  } else {
    const next = { ...busyOrders.value }
    delete next[orderNo]
    busyOrders.value = next
  }
}

/** 并行加载入库单、物料、库位与当前布局输送线；允许仓库尚未发布布局时降级为空输送线列表 */
async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, itemList, locList, layout] = await Promise.all([
      listInboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
      getCurrentLayoutApi().catch(() => null),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
    conveyors.value = layout ? layout.devices.filter((d) => d.kind === 'Conveyor') : []
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载入库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.orderNo = ''
  createForm.sourceConveyorId = conveyors.value[0]?.deviceId ?? ''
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

/** 校验入库输送线与明细行（物料非空、数量 > 0）后创建入库单 */
async function handleCreate(): Promise<void> {
  if (submitting.value) return
  if (!createForm.sourceConveyorId.trim()) {
    ElMessage.warning('请选择入库输送线')
    return
  }
  const validLines = createForm.lines.filter((l) => l.itemId != null && l.quantity > 0)
  if (validLines.length !== createForm.lines.length || validLines.length === 0) {
    ElMessage.warning('请为每条明细选择物料并填写大于 0 的数量')
    return
  }
  submitting.value = true
  try {
    await createInboundOrderApi({
      orderNo: createForm.orderNo.trim() || null,
      sourceConveyorId: createForm.sourceConveyorId.trim(),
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

/** 在新建入库单弹窗内快捷创建物料主数据并回填首行空明细 */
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
    // 若首行尚未选定物料，自动绑定新建物料以减少二次下拉操作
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

/** 经二次确认后执行收货，触发后端库位分配、拓扑可达性校验与入库任务生成 */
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

/** 经二次确认后取消尚未完成的入库单 */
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

function formatConveyorOption(device: LayoutDeviceModel): string {
  return `${device.deviceId} (${device.layer}层 R${device.row}-C${device.column})`
}

function conveyorDisplay(deviceId: string | null | undefined): string {
  if (!deviceId) return '--'
  const dev = conveyorMap.value.get(deviceId)
  return dev ? formatConveyorOption(dev) : deviceId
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
      <el-table-column label="入库输送线" min-width="195">
        <template #default="{ row }">
          <el-tag v-if="row.sourceConveyorId" size="small" type="success" effect="plain">
            {{ conveyorDisplay(row.sourceConveyorId) }}
          </el-tag>
          <span v-else>--</span>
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
        <el-form-item label="入库输送线" required>
          <el-select
            v-model="createForm.sourceConveyorId"
            data-testid="inbound-source-conveyor-select"
            placeholder="请选择入库输送线"
            style="width: 100%"
          >
            <el-option
              v-for="conv in conveyors"
              :key="conv.deviceId"
              :label="formatConveyorOption(conv)"
              :value="conv.deviceId"
            />
          </el-select>
          <div v-if="conveyors.length === 0" class="conveyor-empty-tip">
            当前未发布含输送线的仓库布局，请先在仓库建模器配置并发布输送线。
          </div>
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
          <el-descriptions-item label="入库输送线" :span="2">
            {{ conveyorDisplay(currentOrder.sourceConveyorId) }}
          </el-descriptions-item>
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
.conveyor-empty-tip { margin-top: 4px; font-size: 12px; color: #d97706; }
</style>
