<script setup lang="ts">
/**
 * 库存与仓储基础数据管理页面。
 * 职责：通过多标签页组织「在库容器」「库存流水」「库位管理」与「物料主数据」四个子视图，并支持容器级历史流水抽屉回溯。
 * 数据流：在库容器支持按 SKU、状态及 YYYYMMDD 入库批次（后端基于 UTC+8 北京时间生成）筛选；库存流水与容器流水优先展示真实库位/缓冲位编码，缺失时兜底显示缓冲位 ID。
 * 权限边界：所有已登录角色可只读检索四个标签页；仅 isOperatorOrAbove 可启禁用空闲/已禁用库位及新增/编辑物料主数据。
 */
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { listContainersApi, listInventoryTransactionsApi } from '@/api/inventory'
import { disableLocationApi, enableLocationApi, listLocationsApi } from '@/api/locations'
import { createItemApi, listItemsApi, updateItemApi } from '@/api/items'
import { useAuth } from '@/composables/useAuth'
import type {
  ContainerStatus,
  ContainerViewDto,
  InventoryTransactionType,
  InventoryTransactionViewDto,
  ItemDto,
  LocationDto,
  LocationStatus,
} from '@/types/wms'
import {
  CONTAINER_STATUS_META,
  INVENTORY_TX_META,
  LOCATION_STATUS_META,
  formatDateTime,
} from '@/utils/formatters'

const { isOperatorOrAbove } = useAuth()

const activeTab = ref<'containers' | 'transactions' | 'locations' | 'items'>('containers')
const loading = ref(false)

// 容器
const containers = ref<ContainerViewDto[]>([])
const containerFilter = reactive({
  sku: '',
  status: '' as ContainerStatus | '',
  batchNo: '',
})
const txDrawerOpen = ref(false)
const drawerLoading = ref(false)
const drawerContainer = ref<ContainerViewDto | null>(null)
const drawerTransactions = ref<InventoryTransactionViewDto[]>([])
// 使用递增请求序号防止快速切换不同容器抽屉时，后发先至或先发后至覆盖当前容器流水
let containerTxRequestId = 0

// 流水
const transactions = ref<InventoryTransactionViewDto[]>([])
const txTake = ref(100)

// 库位
const locations = ref<LocationDto[]>([])
const busyLocations = ref<Record<number, boolean>>({})
const locationFilter = reactive({
  status: '' as LocationStatus | '',
  layer: null as number | null,
})

// 物料
const items = ref<ItemDto[]>([])
const itemDialogOpen = ref(false)
const savingItem = ref(false)
const editingItemId = ref<number | null>(null)
const itemForm = reactive({
  sku: '',
  name: '',
  specification: '',
})

function isLocationBusy(locationId: number): boolean {
  return Boolean(busyLocations.value[locationId])
}

function setLocationBusy(locationId: number, busy: boolean): void {
  if (busy) {
    busyLocations.value = { ...busyLocations.value, [locationId]: true }
  } else {
    const next = { ...busyLocations.value }
    delete next[locationId]
    busyLocations.value = next
  }
}

async function fetchContainers(): Promise<void> {
  containers.value = await listContainersApi({
    sku: containerFilter.sku || null,
    status: containerFilter.status || null,
    batchNo: containerFilter.batchNo || null,
  })
}

async function fetchTransactions(): Promise<void> {
  transactions.value = await listInventoryTransactionsApi({ take: txTake.value })
}

async function fetchLocations(): Promise<void> {
  locations.value = await listLocationsApi({
    status: locationFilter.status || null,
    layer: locationFilter.layer,
  })
}

async function fetchItems(): Promise<void> {
  items.value = await listItemsApi()
}

async function loadContainers(): Promise<void> {
  try {
    await fetchContainers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载在库容器失败')
  }
}

async function loadTransactions(): Promise<void> {
  try {
    await fetchTransactions()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载库存流水失败')
  }
}

async function loadLocations(): Promise<void> {
  try {
    await fetchLocations()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载库位列表失败')
  }
}

async function loadItems(): Promise<void> {
  try {
    await fetchItems()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载物料列表失败')
  }
}

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    await Promise.all([fetchContainers(), fetchTransactions(), fetchLocations(), fetchItems()])
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载库存数据失败')
  } finally {
    loading.value = false
  }
}

function resetLocationFilters(): void {
  locationFilter.layer = null
  locationFilter.status = ''
  void loadLocations()
}

/** 打开指定容器的流水抽屉并拉取最近 100 条流水，借助请求序号丢弃已过期的异步响应 */
async function openContainerTx(container: ContainerViewDto): Promise<void> {
  const requestId = ++containerTxRequestId
  drawerContainer.value = container
  drawerTransactions.value = []
  txDrawerOpen.value = true
  drawerLoading.value = true
  try {
    const result = await listInventoryTransactionsApi({ containerId: container.id, take: 100 })
    if (requestId !== containerTxRequestId) return
    drawerTransactions.value = result
  } catch (err) {
    if (requestId !== containerTxRequestId) return
    ElMessage.error(err instanceof Error ? err.message : '加载容器流水失败')
  } finally {
    if (requestId === containerTxRequestId) {
      drawerLoading.value = false
    }
  }
}

/** 抽屉关闭时递增序号使在途请求结果失效，并复位加载态 */
function handleDrawerClose(): void {
  containerTxRequestId++
  drawerLoading.value = false
}

/** 切换空闲（Free）与已禁用（Disabled）库位状态，通过 busyLocations 按库位 ID 防重提交 */
async function handleToggleLocation(loc: LocationDto): Promise<void> {
  if (isLocationBusy(loc.id)) return
  setLocationBusy(loc.id, true)
  try {
    if (loc.status === 'Disabled') {
      await enableLocationApi(loc.id)
      ElMessage.success(`库位 ${loc.code} 已启用`)
    } else {
      await disableLocationApi(loc.id)
      ElMessage.success(`库位 ${loc.code} 已禁用`)
    }
    await loadLocations()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新库位状态失败')
  } finally {
    setLocationBusy(loc.id, false)
  }
}

function openCreateItem(): void {
  editingItemId.value = null
  itemForm.sku = ''
  itemForm.name = ''
  itemForm.specification = ''
  itemDialogOpen.value = true
}

function openEditItem(item: ItemDto): void {
  editingItemId.value = item.id
  itemForm.sku = item.sku
  itemForm.name = item.name
  itemForm.specification = item.specification ?? ''
  itemDialogOpen.value = true
}

/** 提交新增或编辑物料主数据（编辑模式下 SKU 不可修改，仅提交名称与规格） */
async function handleSaveItem(): Promise<void> {
  if (savingItem.value) return
  if (!itemForm.name.trim() || (!editingItemId.value && !itemForm.sku.trim())) {
    ElMessage.warning('请填写完整的 SKU 与物料名称')
    return
  }
  savingItem.value = true
  try {
    if (editingItemId.value) {
      await updateItemApi(editingItemId.value, {
        name: itemForm.name.trim(),
        specification: itemForm.specification.trim() || null,
      })
      ElMessage.success('物料更新成功')
    } else {
      await createItemApi({
        sku: itemForm.sku.trim(),
        name: itemForm.name.trim(),
        specification: itemForm.specification.trim() || null,
      })
      ElMessage.success('物料创建成功')
    }
    itemDialogOpen.value = false
    await loadItems()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存物料失败')
  } finally {
    savingItem.value = false
  }
}

/** 格式化库存流水节点编码：优先展示库位/缓冲位真实编码，无编码时兜底显示缓冲位 ID */
function formatTxNode(
  locCode: string | null,
  bufferId: number | null,
  bufferCode?: string | null,
): string {
  if (locCode) return locCode
  if (bufferCode) return bufferCode
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <el-tabs v-model="activeTab" type="border-card">
      <el-tab-pane label="在库容器" name="containers">
        <div class="sub-toolbar">
          <div class="filters">
            <el-input v-model="containerFilter.sku" clearable placeholder="按 SKU 精确筛选" style="width: 180px" />
            <el-select v-model="containerFilter.status" clearable placeholder="容器状态" style="width: 130px">
              <el-option v-for="(meta, key) in CONTAINER_STATUS_META" :key="key" :label="meta.label" :value="key" />
            </el-select>
            <el-date-picker
              v-model="containerFilter.batchNo"
              type="date"
              value-format="YYYYMMDD"
              format="YYYY-MM-DD"
              editable
              clearable
              placeholder="按入库批次(年月日)"
              data-testid="batch-filter-input"
              style="width: 185px"
            />
            <el-button type="primary" plain data-testid="query-containers-btn" @click="loadContainers">查询</el-button>
          </div>
          <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新全部</el-button>
        </div>

        <el-table v-loading="loading" :data="containers" border stripe>
          <el-table-column prop="barcode" label="容器条码" width="160" />
          <el-table-column prop="sku" label="SKU" width="130" />
          <el-table-column prop="itemName" label="物料名称" min-width="140" />
          <el-table-column prop="quantity" label="数量" width="80" />
          <el-table-column prop="batchNo" label="批次" width="110">
            <template #default="{ row }">{{ row.batchNo || '--' }}</template>
          </el-table-column>
          <el-table-column label="入库时间" width="170">
            <template #default="{ row }">{{ formatDateTime(row.inboundAt) }}</template>
          </el-table-column>
          <el-table-column label="状态" width="110">
            <template #default="{ row }">
              <el-tag size="small" :type="CONTAINER_STATUS_META[row.status as ContainerStatus]?.type ?? 'info'">
                {{ CONTAINER_STATUS_META[row.status as ContainerStatus]?.label ?? row.status }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="所在库位 / 暂存位" min-width="220">
            <template #default="{ row }">
              <span v-if="row.locationCode">{{ row.locationCode }}</span>
              <el-tag v-else-if="row.stagingBufferId != null" size="small" type="warning">
                {{ row.stagingBufferCode || `缓冲位 #${row.stagingBufferId}` }}（原库位 {{ row.originalLocationCode || (row.originalLocationId != null ? `#${row.originalLocationId}` : '--') }}）
              </el-tag>
              <span v-else>--</span>
            </template>
          </el-table-column>
          <el-table-column label="清障关联任务" width="195" show-overflow-tooltip>
            <template #default="{ row }">{{ row.stagedByTaskNo || (row.stagedByTaskId ? `#${row.stagedByTaskId}` : '--') }}</template>
          </el-table-column>
          <el-table-column label="操作" width="110" fixed="right">
            <template #default="{ row }">
              <el-button
                size="small"
                link
                type="primary"
                :data-testid="`container-tx-${row.id}`"
                @click="openContainerTx(row)"
              >
                流水
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="库存流水" name="transactions">
        <div class="sub-toolbar">
          <div class="filters">
            <el-select v-model="txTake" style="width: 130px" @change="loadTransactions">
              <el-option label="最近 50 条" :value="50" />
              <el-option label="最近 100 条" :value="100" />
              <el-option label="最近 200 条" :value="200" />
              <el-option label="最近 500 条" :value="500" />
            </el-select>
          </div>
          <el-button :icon="Refresh" data-testid="refresh-transactions-btn" @click="loadTransactions">刷新流水</el-button>
        </div>

        <el-table :data="transactions" border stripe>
          <el-table-column label="类型" width="105">
            <template #default="{ row }">
              <el-tag size="small" :type="INVENTORY_TX_META[row.type as InventoryTransactionType]?.type ?? 'info'">
                {{ INVENTORY_TX_META[row.type as InventoryTransactionType]?.label ?? row.type }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="containerBarcode" label="容器条码" width="150">
            <template #default="{ row }">{{ row.containerBarcode || '--' }}</template>
          </el-table-column>
          <el-table-column label="物料" min-width="150">
            <template #default="{ row }">{{ row.sku }} - {{ row.itemName }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="75" />
          <el-table-column label="位置变更" min-width="185">
            <template #default="{ row }">
              {{ formatTxNode(row.fromLocationCode, row.fromBufferId, row.fromBufferCode) }} →
              {{ formatTxNode(row.toLocationCode, row.toBufferId, row.toBufferCode) }}
            </template>
          </el-table-column>
          <el-table-column prop="orderNo" label="关联单号" width="150">
            <template #default="{ row }">{{ row.orderNo || '--' }}</template>
          </el-table-column>
          <el-table-column label="发生时间" width="170">
            <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="库位管理" name="locations">
        <div class="sub-toolbar">
          <div class="filters">
            <el-select v-model="locationFilter.status" clearable placeholder="库位状态" style="width: 130px" @change="loadLocations">
              <el-option v-for="(meta, key) in LOCATION_STATUS_META" :key="key" :label="meta.label" :value="key" />
            </el-select>
            <el-input-number
              v-model="locationFilter.layer"
              :min="1"
              :max="20"
              placeholder="楼层"
              controls-position="right"
              style="width: 120px"
              @change="loadLocations"
            />
            <el-button plain @click="resetLocationFilters">重置</el-button>
          </div>
          <el-button :icon="Refresh" data-testid="refresh-locations-btn" @click="loadLocations">刷新库位</el-button>
        </div>

        <el-table :data="locations" border stripe>
          <el-table-column prop="code" label="库位编码" width="150" />
          <el-table-column prop="layer" label="层" width="70" />
          <el-table-column prop="row" label="排" width="70" />
          <el-table-column prop="column" label="列" width="70" />
          <el-table-column label="状态" width="120">
            <template #default="{ row }">
              <el-tag size="small" :type="LOCATION_STATUS_META[row.status as LocationStatus]?.type ?? 'info'">
                {{ LOCATION_STATUS_META[row.status as LocationStatus]?.label ?? row.status }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="操作" width="130">
            <template #default="{ row }">
              <el-button
                v-if="isOperatorOrAbove && row.status === 'Free'"
                size="small"
                link
                type="danger"
                :loading="isLocationBusy(row.id)"
                :disabled="isLocationBusy(row.id)"
                :data-testid="`disable-loc-${row.id}`"
                @click="handleToggleLocation(row)"
              >
                禁用
              </el-button>
              <el-button
                v-else-if="isOperatorOrAbove && row.status === 'Disabled'"
                size="small"
                link
                type="success"
                :loading="isLocationBusy(row.id)"
                :disabled="isLocationBusy(row.id)"
                :data-testid="`enable-loc-${row.id}`"
                @click="handleToggleLocation(row)"
              >
                启用
              </el-button>
              <span v-else class="muted">--</span>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="物料主数据" name="items">
        <div class="sub-toolbar">
          <div />
          <div class="filters">
            <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" data-testid="create-item-btn" @click="openCreateItem">
              新增物料
            </el-button>
            <el-button :icon="Refresh" data-testid="refresh-items-btn" @click="loadItems">刷新</el-button>
          </div>
        </div>

        <el-table :data="items" border stripe>
          <el-table-column prop="sku" label="SKU" width="160" />
          <el-table-column prop="name" label="物料名称" min-width="180" />
          <el-table-column prop="specification" label="规格说明" min-width="180">
            <template #default="{ row }">{{ row.specification || '--' }}</template>
          </el-table-column>
          <el-table-column v-if="isOperatorOrAbove" label="操作" width="110">
            <template #default="{ row }">
              <el-button size="small" link type="primary" :data-testid="`edit-item-${row.id}`" @click="openEditItem(row)">
                编辑
              </el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>

    <el-drawer
      v-model="txDrawerOpen"
      :title="drawerContainer ? `容器流水：${drawerContainer.barcode}` : '容器流水'"
      size="560px"
      @close="handleDrawerClose"
    >
      <el-table v-loading="drawerLoading" :data="drawerTransactions" border size="small">
        <el-table-column label="类型" width="95">
          <template #default="{ row }">
            <el-tag size="small" :type="INVENTORY_TX_META[row.type as InventoryTransactionType]?.type ?? 'info'">
              {{ INVENTORY_TX_META[row.type as InventoryTransactionType]?.label ?? row.type }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="变更">
          <template #default="{ row }">
            {{ formatTxNode(row.fromLocationCode, row.fromBufferId, row.fromBufferCode) }} →
            {{ formatTxNode(row.toLocationCode, row.toBufferId, row.toBufferCode) }}
          </template>
        </el-table-column>
        <el-table-column label="时间" width="160">
          <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
        </el-table-column>
      </el-table>
    </el-drawer>

    <el-dialog v-model="itemDialogOpen" :title="editingItemId ? '编辑物料' : '新增物料'" width="440px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="SKU">
          <el-input v-model="itemForm.sku" :disabled="Boolean(editingItemId)" placeholder="唯一编码，如 SKU-001" />
        </el-form-item>
        <el-form-item label="名称">
          <el-input v-model="itemForm.name" placeholder="物料名称" />
        </el-form-item>
        <el-form-item label="规格">
          <el-input v-model="itemForm.specification" placeholder="可选规格描述" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :disabled="savingItem" @click="itemDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="savingItem" :disabled="savingItem" data-testid="save-item-btn" @click="handleSaveItem">
          保存
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; }
.sub-toolbar { display: flex; justify-content: space-between; align-items: center; margin-bottom: 12px; gap: 10px; flex-wrap: wrap; }
.filters { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
.muted { color: var(--wcs-text-muted); }
</style>
