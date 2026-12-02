<script setup lang="ts">
import { ElMessage } from 'element-plus'
import { useLayoutStore } from '@/stores/layout'
import type { DeviceKind } from '@/types/layout'
import { findAvailableConveyorBoundaryCoord } from '@/utils/layoutTemplates'

defineProps<{
  readOnly: boolean
}>()

const store = useLayoutStore()

const paletteItems: Array<{ kind: DeviceKind; name: string; desc: string; color: string }> = [
  { kind: 'Shuttle', name: '四向穿梭车', desc: '端口 5101+ · 网格四向移动', color: '#0284c7' },
  { kind: 'Lift', name: '提升机', desc: '端口 5301+ · 自动生成全层井道口', color: '#7c3aed' },
  { kind: 'Conveyor', name: '输送线', desc: '端口 5201+ · 仅第 1 层边界 · 出入库出入口', color: '#0f766e' },
]

function onDragStart(evt: DragEvent, kind: DeviceKind): void {
  evt.dataTransfer?.setData('application/wcs-device-kind', kind)
}

function quickAdd(kind: DeviceKind): void {
  if (kind === 'Conveyor') {
    const wasOtherLayer = store.activeLayer !== 1
    const preferredRow = store.selectedCell?.layer === 1 ? store.selectedCell.row : undefined
    const preferredCol = store.selectedCell?.layer === 1 ? store.selectedCell.column : undefined
    const target = findAvailableConveyorBoundaryCoord(store.draft, preferredRow, preferredCol)
    store.activeLayer = 1
    store.addDevice('Conveyor', 1, target.row, target.column)
    if (wasOtherLayer) {
      ElMessage.info(
        `输送线仅支持放置在第 1 层边界，已自动切换至第 1 层并落位到 R${target.row}-C${target.column}`,
      )
    } else if (
      preferredRow !== undefined &&
      preferredCol !== undefined &&
      (target.row !== preferredRow || target.column !== preferredCol)
    ) {
      ElMessage.info(
        `输送线仅支持放置在第 1 层边界可用格，已自动落位到 R${target.row}-C${target.column}`,
      )
    }
    return
  }
  const row = store.selectedCell?.row ?? 1
  const col = store.selectedCell?.column ?? 1
  store.addDevice(kind, store.activeLayer, row, col)
}
</script>

<template>
  <div class="device-palette">
    <div class="panel-title">设备元件箱</div>
    <p class="panel-tip">拖拽到画布指定格，或点击快速添加</p>

    <div class="palette-list">
      <div
        v-for="item in paletteItems"
        :key="item.kind"
        class="palette-card"
        :class="{ disabled: readOnly }"
        :draggable="!readOnly"
        @dragstart="onDragStart($event, item.kind)"
      >
        <div class="card-head">
          <span class="kind-dot" :style="{ backgroundColor: item.color }" />
          <span class="kind-name">{{ item.name }}</span>
          <el-button
            size="small"
            link
            type="primary"
            :data-testid="`quick-add-${item.kind}`"
            :disabled="readOnly"
            @click="quickAdd(item.kind)"
          >
            + 添加
          </el-button>
        </div>
        <div class="kind-desc">{{ item.desc }}</div>
      </div>
    </div>

    <div class="panel-title sub">已放置设备（{{ store.draft.devices.length }}）</div>
    <el-scrollbar class="device-list-scroll">
      <div
        v-for="dev in store.draft.devices"
        :key="dev.deviceId"
        class="device-row"
        :class="{ selected: store.selectedDeviceId === dev.deviceId }"
        @click="store.selectDevice(dev.deviceId)"
      >
        <div class="dev-id">{{ dev.deviceId }}</div>
        <div class="dev-meta">
          :{{ dev.port }} · L{{ dev.layer }}-R{{ dev.row }}-C{{ dev.column }}
        </div>
      </div>
    </el-scrollbar>
  </div>
</template>

<style scoped>
.device-palette {
  width: 220px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  display: flex;
  flex-direction: column;
  flex-shrink: 0;
  min-height: 0;
}

.panel-title {
  font-size: 13px;
  font-weight: 600;
  color: var(--wcs-text);
}

.panel-title.sub {
  margin-top: 14px;
  margin-bottom: 8px;
}

.panel-tip {
  margin: 4px 0 10px;
  font-size: 11px;
  color: var(--wcs-text-muted);
}

.palette-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.palette-card {
  border: 1px solid #e2e8f0;
  border-radius: 6px;
  padding: 8px 10px;
  background: #f8fafc;
  cursor: grab;
}

.palette-card.disabled {
  opacity: 0.6;
  cursor: not-allowed;
}

.card-head {
  display: flex;
  align-items: center;
  gap: 6px;
}

.kind-dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
}

.kind-name {
  font-size: 12px;
  font-weight: 600;
  flex: 1;
}

.kind-desc {
  margin-top: 4px;
  font-size: 11px;
  color: #64748b;
}

.device-list-scroll {
  flex: 1;
  min-height: 120px;
}

.device-row {
  padding: 7px 8px;
  border-radius: 6px;
  cursor: pointer;
  margin-bottom: 4px;
  border: 1px solid transparent;
}

.device-row:hover {
  background: #f1f5f9;
}

.device-row.selected {
  background: #eff6ff;
  border-color: #93c5fd;
}

.dev-id {
  font-size: 12px;
  font-weight: 600;
}

.dev-meta {
  font-size: 11px;
  color: #64748b;
}
</style>
