<script setup lang="ts">
import { computed } from 'vue'
import { useLayoutStore } from '@/stores/layout'
import type { GridCellKind } from '@/types/layout'
import { DIRECTION_LIST, formatLocationCode } from '@/utils/connectivityCodec'

defineProps<{
  readOnly: boolean
}>()

const store = useLayoutStore()

const cellKindOptions: Array<{ value: GridCellKind; label: string }> = [
  { value: 'Location', label: '库位格' },
  { value: 'Aisle', label: '过道格' },
  { value: 'ChargingStation', label: '充电桩' },
  { value: 'Buffer', label: '缓冲位' },
  { value: 'HoistAccess', label: '井道口' },
]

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

function hasDirection(flag: number): boolean {
  const c = store.selectedCellModel
  return Boolean(c && (c.connectivity & flag) !== 0)
}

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
            @update:model-value="
              (val: GridCellKind) =>
                store.paintCell(
                  store.selectedCellModel!.layer,
                  store.selectedCellModel!.row,
                  store.selectedCellModel!.column,
                  val,
                )
            "
          >
            <el-option v-for="opt in cellKindOptions" :key="opt.value" :label="opt.label" :value="opt.value" />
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
            :model-value="selectedStation.code"
            :disabled="readOnly"
            maxlength="32"
            @change="
              (val: string | number) =>
                store.updateStationMeta(
                  selectedStation!.layer,
                  selectedStation!.row,
                  selectedStation!.column,
                  String(val),
                )
            "
          />
        </el-form-item>

        <template v-if="selectedBuffer">
          <el-form-item label="缓冲位编号">
            <el-input
              :model-value="selectedBuffer.code"
              :disabled="readOnly"
              maxlength="32"
              @change="
                (val: string | number) =>
                  store.updateBufferMeta(
                    selectedBuffer!.layer,
                    selectedBuffer!.row,
                    selectedBuffer!.column,
                    { code: String(val) },
                  )
              "
            />
          </el-form-item>
          <el-form-item label="缓冲位容量">
            <el-input-number
              :model-value="selectedBuffer.capacity"
              :disabled="readOnly"
              :min="1"
              :max="10"
              style="width: 100%"
              @change="
                (val: number | undefined) =>
                  val &&
                  store.updateBufferMeta(
                    selectedBuffer!.layer,
                    selectedBuffer!.row,
                    selectedBuffer!.column,
                    { capacity: val },
                  )
              "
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
            :model-value="store.selectedDeviceModel.deviceId"
            :disabled="readOnly"
            maxlength="32"
            @change="
              (val: string | number) =>
                store.updateDevice(store.selectedDeviceModel!.deviceId, { deviceId: String(val) })
            "
          />
        </el-form-item>

        <el-form-item label="TCP 端口">
          <el-input-number
            :model-value="store.selectedDeviceModel.port"
            :disabled="readOnly"
            :min="1"
            :max="65535"
            style="width: 100%"
            @change="
              (val: number | undefined) =>
                val && store.updateDevice(store.selectedDeviceModel!.deviceId, { port: val })
            "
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
              @change="
                (val: number | undefined) =>
                  val && store.updateDevice(store.selectedDeviceModel!.deviceId, { row: val })
              "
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
              @change="
                (val: number | undefined) =>
                  val && store.updateDevice(store.selectedDeviceModel!.deviceId, { column: val })
              "
            />
          </el-form-item>
        </div>

        <el-form-item v-if="store.selectedDeviceModel.kind !== 'Lift'" label="初始楼层">
          <el-input-number
            :model-value="store.selectedDeviceModel.layer"
            :disabled="readOnly"
            :min="1"
            :max="store.draft.layers"
            style="width: 100%"
            @change="
              (val: number | undefined) =>
                val && store.updateDevice(store.selectedDeviceModel!.deviceId, { layer: val })
            "
          />
        </el-form-item>

        <el-form-item v-if="store.selectedDeviceModel.kind === 'Shuttle'" label="初始电量 (%)">
          <el-slider
            :model-value="store.selectedDeviceModel.initialBattery ?? 100"
            :disabled="readOnly"
            :min="0"
            :max="100"
            show-input
            @change="
              (val: number | number[]) =>
                typeof val === 'number' &&
                store.updateDevice(store.selectedDeviceModel!.deviceId, { initialBattery: val })
            "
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
            :model-value="store.draft.warehouseName"
            :disabled="readOnly"
            maxlength="64"
            @change="(val: string | number) => store.setWarehouseName(String(val))"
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
</style>
