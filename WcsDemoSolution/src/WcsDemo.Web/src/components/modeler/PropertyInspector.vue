<script setup lang="ts">
/**
 * 建模器右侧属性检查器组件。
 * 职责与数据流：按画布当前选中状态切换三种检视面板：
 * 1. 选中网格单元：修改网格类型（Conveyor 仅第 1 层可选）、四向联通掩码及充电桩/缓冲位元数据；
 * 2. 选中设备：修改设备编号、TCP 端口、排/列/楼层（Conveyor 固定第 1 层，Lift 贯穿全层）、穿梭车初始电量或删除设备；
 * 3. 无选中对象：编辑仓库名称并展示尺寸与统计概览。
 * 交互不变量：文本与滑块字段先绑定本地 *Draft 变量，在 @change 提交时再写入 store，避免逐字输入向撤销栈灌入碎片记录。
 * 权限边界：readOnly 为 true 时所有表单输入与删除操作均禁用。
 */
import { computed, ref, watch } from 'vue'
import { useLayoutStore } from '@/stores/layout'
import type { GridCellKind, LayoutDeviceModel } from '@/types/layout'
import { DIRECTION_LIST, formatLocationCode } from '@/utils/connectivityCodec'

defineProps<{
  /** 是否为只读模式（非 Admin 角色时为 true） */
  readOnly: boolean
}>()

const store = useLayoutStore()

const cellKindOptions = computed<Array<{ value: GridCellKind; label: string; disabled?: boolean }>>(
  () => [
    { value: 'Location', label: '库位格' },
    { value: 'Aisle', label: '过道格' },
    { value: 'ChargingStation', label: '充电桩' },
    { value: 'Buffer', label: '缓冲位' },
    { value: 'HoistAccess', label: '井道口' },
    {
      value: 'Conveyor',
      label: '输送线（仅1层边界）',
      disabled: store.selectedCellModel?.layer !== 1,
    },
  ],
)

const selectedStation = computed(() => {
  const c = store.selectedCellModel
  if (!c || c.kind !== 'ChargingStation') return null
  return (
    store.draft.chargingStations.find(
      (s) => s.layer === c.layer && s.row === c.row && s.column === c.column,
    ) ?? null
  )
})

const selectedBuffer = computed(() => {
  const c = store.selectedCellModel
  if (!c || c.kind !== 'Buffer') return null
  return (
    store.draft.buffers.find(
      (b) => b.layer === c.layer && b.row === c.row && b.column === c.column,
    ) ?? null
  )
})

const locationCount = computed(
  () => store.draft.cells.filter((c) => c.kind === 'Location').length,
)

// 本地草稿缓存：隔离输入过程中的未确认文本，待 @change 提交后再入撤销栈
const stationCodeDraft = ref('')
const bufferCodeDraft = ref('')
const deviceIdDraft = ref('')
const warehouseNameDraft = ref('')
const batteryDraft = ref(100)

// 当选中坐标/设备切换或外部执行撤销/重做/版本载入时，重新对齐本地草稿状态
watch(
  () =>
    [
      selectedStation.value
        ? `${selectedStation.value.layer}:${selectedStation.value.row}:${selectedStation.value.column}`
        : '',
      selectedStation.value?.code ?? '',
    ] as const,
  ([, code]) => {
    stationCodeDraft.value = code
  },
  { immediate: true },
)

watch(
  () =>
    [
      selectedBuffer.value
        ? `${selectedBuffer.value.layer}:${selectedBuffer.value.row}:${selectedBuffer.value.column}`
        : '',
      selectedBuffer.value?.code ?? '',
    ] as const,
  ([, code]) => {
    bufferCodeDraft.value = code
  },
  { immediate: true },
)

watch(
  () => [store.selectedDeviceId ?? '', store.selectedDeviceModel?.deviceId ?? ''] as const,
  ([, deviceId]) => {
    deviceIdDraft.value = deviceId
  },
  { immediate: true },
)

watch(
  () => store.draft.warehouseName,
  (val) => {
    warehouseNameDraft.value = val
  },
  { immediate: true },
)

watch(
  () => [store.selectedDeviceId ?? '', store.selectedDeviceModel?.initialBattery ?? 100] as const,
  ([, battery]) => {
    batteryDraft.value = battery
  },
  { immediate: true },
)

function commitCellKind(val: GridCellKind): void {
  const cell = store.selectedCellModel
  if (!cell) return
  store.paintCell(cell.layer, cell.row, cell.column, val)
}

function commitBufferCapacity(val: number | undefined): void {
  const buf = selectedBuffer.value
  if (!buf || typeof val !== 'number' || Number.isNaN(val) || val < 1) return
  store.updateBufferMeta(buf.layer, buf.row, buf.column, { capacity: val })
}

/** 统一校验并提交设备的数值型属性更新，拦截清空输入框产生的 undefined/NaN */
function commitDevicePatch(
  patchFor: (val: number) => Partial<Pick<LayoutDeviceModel, 'port' | 'row' | 'column' | 'layer'>>,
  val: number | undefined,
): void {
  const dev = store.selectedDeviceModel
  if (!dev || typeof val !== 'number' || Number.isNaN(val) || val < 1) return
  store.updateDevice(dev.deviceId, patchFor(val))
}

function commitDevicePort(val: number | undefined): void {
  commitDevicePatch((port) => ({ port }), val)
}

function commitDeviceRow(val: number | undefined): void {
  commitDevicePatch((row) => ({ row }), val)
}

function commitDeviceColumn(val: number | undefined): void {
  commitDevicePatch((column) => ({ column }), val)
}

function commitDeviceLayer(val: number | undefined): void {
  commitDevicePatch((layer) => ({ layer }), val)
}

/** 提交充电桩编号；若裁剪后为空串则回滚为 store 原值，防止生成无编号桩位 */
function commitStationCode(val: string | number): void {
  const station = selectedStation.value
  if (!station) return
  const next = String(val).trim()
  if (!next) {
    stationCodeDraft.value = station.code
    return
  }
  stationCodeDraft.value = next
  if (next !== station.code) {
    store.updateStationMeta(station.layer, station.row, station.column, next)
  }
}

/** 提交缓冲位编号；若裁剪后为空串则回滚为 store 原值 */
function commitBufferCode(val: string | number): void {
  const buf = selectedBuffer.value
  if (!buf) return
  const next = String(val).trim()
  if (!next) {
    bufferCodeDraft.value = buf.code
    return
  }
  bufferCodeDraft.value = next
  if (next !== buf.code) {
    store.updateBufferMeta(buf.layer, buf.row, buf.column, { code: next })
  }
}

/** 提交设备编号重命名；空串时回滚，变更时由 store 同步维护选中标识 */
function commitDeviceId(val: string | number): void {
  const dev = store.selectedDeviceModel
  if (!dev) return
  const next = String(val).trim()
  if (!next) {
    deviceIdDraft.value = dev.deviceId
    return
  }
  deviceIdDraft.value = next
  if (next !== dev.deviceId) {
    store.updateDevice(dev.deviceId, { deviceId: next })
  }
}

function commitWarehouseName(val: string | number): void {
  const next = String(val).trim()
  warehouseNameDraft.value = next
  if (next !== store.draft.warehouseName) {
    store.setWarehouseName(next)
  }
}

function commitBattery(val: number | number[]): void {
  const dev = store.selectedDeviceModel
  if (!dev || typeof val !== 'number') return
  const current = dev.initialBattery ?? 100
  if (val !== current) {
    store.updateDevice(dev.deviceId, { initialBattery: val })
  }
}

function hasDirection(flag: number): boolean {
  const c = store.selectedCellModel
  return Boolean(c && (c.connectivity & flag) !== 0)
}

/** 翻转当前选中格指定方向的联通位掩码（若开启双向同步，store 会联动邻格反向位） */
function toggleDir(flag: number): void {
  const c = store.selectedCellModel
  if (!c) return
  const next = hasDirection(flag) ? c.connectivity & ~flag : c.connectivity | flag
  store.setCellConnectivity(c.layer, c.row, c.column, next)
}
</script>

<template>
  <div class="property-inspector">
    <!-- 网格属性 -->
    <template v-if="store.selectedCellModel">
      <div class="panel-title">网格单元属性</div>
      <div class="coord-badge">
        L{{ store.selectedCellModel.layer }} · R{{ store.selectedCellModel.row }} · C{{ store.selectedCellModel.column }}
        <span v-if="store.selectedCellModel.kind === 'Location'" class="loc-code">
          ({{ formatLocationCode(store.selectedCellModel.row, store.selectedCellModel.column, store.selectedCellModel.layer) }})
        </span>
      </div>

      <el-form label-position="top" size="small">
        <el-form-item label="网格类型">
          <el-select
            :model-value="store.selectedCellModel.kind"
            :disabled="readOnly"
            style="width: 100%"
            @update:model-value="commitCellKind"
          >
            <el-option
              v-for="opt in cellKindOptions"
              :key="opt.value"
              :label="opt.label"
              :value="opt.value"
              :disabled="opt.disabled"
            />
          </el-select>
        </el-form-item>

        <el-form-item label="四向联通关系">
          <div class="dir-grid">
            <el-checkbox
              v-for="dir in DIRECTION_LIST"
              :key="dir.name"
              :model-value="hasDirection(dir.flag)"
              :disabled="readOnly"
              @change="toggleDir(dir.flag)"
            >
              {{ dir.label }}
            </el-checkbox>
          </div>
        </el-form-item>

        <el-form-item v-if="selectedStation" label="充电桩编号">
          <el-input
            v-model="stationCodeDraft"
            :disabled="readOnly"
            maxlength="32"
            @change="commitStationCode"
          />
        </el-form-item>

        <template v-if="selectedBuffer">
          <el-form-item label="缓冲位编号">
            <el-input
              v-model="bufferCodeDraft"
              :disabled="readOnly"
              maxlength="32"
              @change="commitBufferCode"
            />
          </el-form-item>
          <el-form-item label="缓冲位容量">
            <el-input-number
              :model-value="selectedBuffer.capacity"
              :disabled="readOnly"
              :min="1"
              :max="10"
              style="width: 100%"
              @change="commitBufferCapacity"
            />
          </el-form-item>
        </template>
      </el-form>
    </template>


    <!-- 设备属性 -->
    <template v-else-if="store.selectedDeviceModel">
      <div class="panel-title">设备属性</div>
      <el-tag size="small" class="kind-tag">{{ store.selectedDeviceModel.kind }}</el-tag>

      <el-form label-position="top" size="small">
        <el-form-item label="设备编号">
          <el-input
            v-model="deviceIdDraft"
            :disabled="readOnly"
            maxlength="32"
            @change="commitDeviceId"
          />
        </el-form-item>

        <el-form-item label="TCP 端口">
          <el-input-number
            :model-value="store.selectedDeviceModel.port"
            :disabled="readOnly"
            :min="1"
            :max="65535"
            style="width: 100%"
            @change="commitDevicePort"
          />
        </el-form-item>

        <div class="coord-inputs">
          <el-form-item label="排 (Row)">
            <el-input-number
              :model-value="store.selectedDeviceModel.row"
              :disabled="readOnly"
              :min="1"
              :max="store.draft.rows"
              controls-position="right"
              style="width: 100%"
              @change="commitDeviceRow"
            />
          </el-form-item>
          <el-form-item label="列 (Col)">
            <el-input-number
              :model-value="store.selectedDeviceModel.column"
              :disabled="readOnly"
              :min="1"
              :max="store.draft.columns"
              controls-position="right"
              style="width: 100%"
              @change="commitDeviceColumn"
            />
          </el-form-item>
        </div>

        <el-form-item v-if="store.selectedDeviceModel.kind === 'Conveyor'" label="所在楼层">
          <div class="fixed-layer-badge" data-testid="conveyor-fixed-layer">第 1 层（固定）</div>
        </el-form-item>

        <el-form-item v-else-if="store.selectedDeviceModel.kind !== 'Lift'" label="初始楼层">
          <el-input-number
            :model-value="store.selectedDeviceModel.layer"
            :disabled="readOnly"
            :min="1"
            :max="store.draft.layers"
            style="width: 100%"
            @change="commitDeviceLayer"
          />
        </el-form-item>

        <el-form-item v-if="store.selectedDeviceModel.kind === 'Shuttle'" label="初始电量 (%)">
          <el-slider
            v-model="batteryDraft"
            :disabled="readOnly"
            :min="0"
            :max="100"
            show-input
            @change="commitBattery"
          />
        </el-form-item>

        <el-button
          type="danger"
          plain
          size="small"
          style="width: 100%"
          :disabled="readOnly"
          @click="store.removeDevice(store.selectedDeviceModel.deviceId)"
        >
          删除设备
        </el-button>
      </el-form>
    </template>

    <!-- 仓库概览 -->
    <template v-else>
      <div class="panel-title">仓库基础配置</div>
      <el-form label-position="top" size="small" style="margin-top: 10px">
        <el-form-item label="仓库名称">
          <el-input
            v-model="warehouseNameDraft"
            :disabled="readOnly"
            maxlength="64"
            @change="commitWarehouseName"
          />
        </el-form-item>
      </el-form>

      <el-descriptions :column="1" size="small" border>
        <el-descriptions-item label="仓库尺寸">
          {{ store.draft.rows }} 排 × {{ store.draft.columns }} 列 × {{ store.draft.layers }} 层
        </el-descriptions-item>
        <el-descriptions-item label="生成库位数">{{ locationCount }} 个</el-descriptions-item>
        <el-descriptions-item label="充电桩数">{{ store.draft.chargingStations.length }} 个</el-descriptions-item>
        <el-descriptions-item label="缓冲位数">{{ store.draft.buffers.length }} 个</el-descriptions-item>
        <el-descriptions-item label="设备总数">{{ store.draft.devices.length }} 台</el-descriptions-item>
      </el-descriptions>
    </template>
  </div>
</template>

<style scoped>
.property-inspector {
  width: 268px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  flex-shrink: 0;
  overflow-y: auto;
}

.panel-title {
  font-size: 13px;
  font-weight: 600;
  margin-bottom: 8px;
}

.coord-badge {
  font-size: 12px;
  background: #f1f5f9;
  color: #334155;
  padding: 6px 8px;
  border-radius: 6px;
  margin-bottom: 12px;
}

.loc-code {
  color: #1d4ed8;
  font-weight: 600;
}

.dir-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 6px;
}

.kind-tag {
  margin-bottom: 10px;
}

.coord-inputs {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
}

.fixed-layer-badge {
  width: 100%;
  font-size: 12px;
  color: #115e59;
  background: #ccfbf1;
  border: 1px solid #99f6e4;
  border-radius: 4px;
  padding: 4px 10px;
  line-height: 1.6;
}
</style>
