<script setup lang="ts">
/**
 * 仓库 2D 网格数字孪生建模器页面。
 * 职责：串联工具栏、设备面板、Konva 交互画布、属性检视器、拓扑校验面板与版本历史抽屉，支持尺寸调整、草稿编辑、JSON 便携导入/导出（上限 5 MB）、校验聚焦与版本发布/回滚。
 * 实时与交互：监听 Ctrl/Cmd+Z（撤销）、Ctrl/Cmd+Shift+Z 或 Ctrl/Cmd+Y（重做）、Delete（删除选中设备）快捷键；订阅 SignalR LayoutPublished 事件提示外部新版本发布。
 * 权限边界：仅 Admin 角色可编辑草稿、导入 JSON、调整尺寸及发布/回滚版本；其余角色自动进入只读模式（readOnly）。
 */
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { useAuthStore } from '@/stores/auth'
import { useRealtime } from '@/composables/useRealtime'
import { useLayoutStore } from '@/stores/layout'
import type { DeviceKind } from '@/types/layout'
import { findAvailableConveyorBoundaryCoord } from '@/utils/layoutTemplates'
import {
  buildLayoutExportPayload,
  formatLayoutExportFileName,
  parseImportedLayoutJson,
} from '@/utils/layoutPortability'
import type { LayoutValidationIssue } from '@/utils/layoutValidator'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import ModelerToolbar from '@/components/modeler/ModelerToolbar.vue'
import DevicePalette from '@/components/modeler/DevicePalette.vue'
import PropertyInspector from '@/components/modeler/PropertyInspector.vue'
import ValidationPanel from '@/components/modeler/ValidationPanel.vue'
import VersionHistoryDrawer from '@/components/modeler/VersionHistoryDrawer.vue'

const authStore = useAuthStore()
const realtime = useRealtime()
const store = useLayoutStore()

const isAdmin = computed(() => authStore.isAdmin)
const readOnly = computed(() => !isAdmin.value)
const versionsDrawerVisible = ref(false)
const resizeDialogVisible = ref(false)
const resizeForm = reactive({ rows: 3, columns: 4, layers: 2 })
const externalUpdateNotice = ref<string | null>(null)
const importInputRef = ref<HTMLInputElement | null>(null)

const MAX_IMPORT_FILE_BYTES = 5 * 1024 * 1024

function stripExtension(fileName: string): string {
  return fileName.replace(/\.[^.]+$/, '')
}

/** 将当前画布草稿与已发布版本号打包为带校验元数据的 JSON 文件下载 */
function handleExportLayout(): void {
  const payload = buildLayoutExportPayload(store.draft, store.currentPublishedVersion)
  const jsonText = JSON.stringify(payload, null, 2)
  const blob = new Blob([jsonText], { type: 'application/json;charset=utf-8' })
  const url = URL.createObjectURL(blob)

  try {
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = formatLayoutExportFileName(
      store.draft.warehouseName,
      store.currentPublishedVersion,
    )
    document.body.appendChild(anchor)
    anchor.click()
    document.body.removeChild(anchor)
  } finally {
    URL.revokeObjectURL(url)
  }

  const issueCount = store.validationIssues.length
  if (issueCount === 0) {
    ElMessage.success('布局 JSON 导出成功')
  } else {
    ElMessage.warning(`布局 JSON 已导出，但当前草稿存在 ${issueCount} 项待修复问题`)
  }
}

function triggerImportFile(): void {
  if (!isAdmin.value) return
  importInputRef.value?.click()
}

/** 读取并校验用户选择的布局 JSON 文件，解析通过后写入草稿栈（支持 Ctrl+Z 撤销） */
async function handleImportFileChange(evt: Event): Promise<void> {
  const input = evt.target as HTMLInputElement | null
  try {
    if (!isAdmin.value) return
    const file = input?.files?.[0]
    if (!file) return

    if (file.size > MAX_IMPORT_FILE_BYTES) {
      ElMessage.error('导入文件大小不能超过 5 MB')
      return
    }

    const text = await file.text()
    const result = parseImportedLayoutJson(text, stripExtension(file.name))
    if (!result.ok) {
      ElMessage.error(result.error)
      return
    }

    store.importDraft(result.draft)
    const issueCount = store.validationIssues.length
    if (issueCount === 0) {
      ElMessage.success('导入成功，可按 Ctrl+Z 撤销，确认后点击发布布局生效')
    } else {
      ElMessage.warning(`已导入草稿，存在 ${issueCount} 项待修复问题，请在下方校验面板定位并修复`)
    }
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '读取导入文件失败')
  } finally {
    // 清空 input 值以允许连续重复导入同一路径文件
    if (input) {
      input.value = ''
    }
  }
}

let unsubscribeLayoutEvent: (() => void) | null = null
let isUnmounted = false

function openResizeDialog(): void {
  resizeForm.rows = store.draft.rows
  resizeForm.columns = store.draft.columns
  resizeForm.layers = store.draft.layers
  resizeDialogVisible.value = true
}

function confirmResize(): void {
  store.resizeWarehouse(resizeForm.rows, resizeForm.columns, resizeForm.layers)
  resizeDialogVisible.value = false
  ElMessage.success(`仓库尺寸已调整为 ${resizeForm.rows}×${resizeForm.columns}×${resizeForm.layers}`)
}

/** 校验无阻塞错误后发布当前草稿版本，触发后端 WCS 与设备模拟器热重载 */
async function handlePublish(): Promise<void> {
  if (store.validationIssues.length > 0) {
    ElMessage.warning('请先修复全部拓扑或设备校验错误后再发布')
    return
  }
  try {
    await store.publishCurrentDraft()
    externalUpdateNotice.value = null
    ElMessage.success(`布局版本 v${store.currentPublishedVersion} 发布成功，WCS 与模拟器将热重载`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '布局发布失败')
  }
}

async function handleLoadVersion(versionNumber: number): Promise<void> {
  try {
    await store.loadVersion(versionNumber)
    versionsDrawerVisible.value = false
    ElMessage.info(`已将历史版本 v${versionNumber} 载入画布草稿`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载历史版本失败')
  }
}

async function handleRollback(versionNumber: number): Promise<void> {
  try {
    await store.rollbackToVersion(versionNumber)
    versionsDrawerVisible.value = false
    externalUpdateNotice.value = null
    ElMessage.success(`已回滚至版本 v${versionNumber}`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '布局回滚失败')
  }
}

/** 处理设备拖拽落位：输送线强制约束至第 1 层边界可用格，其余设备落位于当前激活楼层 */
function handleDropNewDevice(payload: { kind: DeviceKind; row: number; column: number }): void {
  if (payload.kind === 'Conveyor') {
    const wasOtherLayer = store.activeLayer !== 1
    const target = findAvailableConveyorBoundaryCoord(store.draft, payload.row, payload.column)
    store.activeLayer = 1
    store.addDevice('Conveyor', 1, target.row, target.column)
    if (wasOtherLayer) {
      ElMessage.info(
        `输送线仅支持放置在第 1 层边界，已自动切换至第 1 层并落位到 R${target.row}-C${target.column}`,
      )
    } else if (target.row !== payload.row || target.column !== payload.column) {
      ElMessage.info(
        `输送线仅支持放置在第 1 层边界可用格，已自动落位到 R${target.row}-C${target.column}`,
      )
    }
    return
  }
  store.addDevice(payload.kind, store.activeLayer, payload.row, payload.column)
}

/** 点击校验问题项时自动切换到对应楼层并聚焦选中相关设备或网格单元 */
function handleFocusIssue(issue: LayoutValidationIssue): void {
  if (issue.layer) {
    store.activeLayer = issue.layer
  }
  if (issue.deviceId) {
    store.selectDevice(issue.deviceId)
  } else if (issue.layer && issue.row && issue.column) {
    store.selectCell({ layer: issue.layer, row: issue.row, column: issue.column })
  }
}

/** 全局快捷键处理：只读模式或焦点位于表单输入控件时直接跳过，避免干扰文本输入 */
function handleKeydown(evt: KeyboardEvent): void {
  if (readOnly.value) return
  const target = evt.target as HTMLElement | null
  if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return

  if ((evt.ctrlKey || evt.metaKey) && evt.key.toLowerCase() === 'z') {
    evt.preventDefault()
    if (evt.shiftKey) {
      store.redo()
    } else {
      store.undo()
    }
  } else if ((evt.ctrlKey || evt.metaKey) && evt.key.toLowerCase() === 'y') {
    evt.preventDefault()
    store.redo()
  } else if (evt.key === 'Delete' && store.selectedDeviceId) {
    evt.preventDefault()
    store.removeDevice(store.selectedDeviceId)
  }
}

async function handleRefreshCurrentLayout(): Promise<void> {
  try {
    await store.loadCurrentLayout()
    externalUpdateNotice.value = null
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载当前仓库布局失败')
  }
}

onMounted(async () => {
  window.addEventListener('keydown', handleKeydown)
  unsubscribeLayoutEvent = realtime.on('LayoutPublished', (ev) => {
    if (store.currentPublishedVersion !== ev.versionNumber) {
      externalUpdateNotice.value = `检测到服务器已发布新布局版本 v${ev.versionNumber}，点击刷新以同步最新布局。`
    }
  })

  try {
    await store.loadCurrentLayout()
  } catch (err) {
    if (!isUnmounted) {
      ElMessage.error(err instanceof Error ? err.message : '加载当前仓库布局失败')
    }
  }

  if (!isUnmounted) {
    realtime.connect().catch(() => {
      // 建模器离线编辑不因 SignalR 未连接阻塞
    })
  }
})

onBeforeUnmount(() => {
  isUnmounted = true
  window.removeEventListener('keydown', handleKeydown)
  unsubscribeLayoutEvent?.()
  unsubscribeLayoutEvent = null
})
</script>

<template>
  <div v-loading="store.loading" class="modeler-page">
    <el-alert
      v-if="readOnly"
      title="当前账号为只读模式（仅 Admin 角色允许编辑、发布与回滚仓库布局）"
      type="info"
      show-icon
      :closable="false"
    />

    <el-alert
      v-if="store.isEmptyServerLayout"
      title="仓库尚未发布任何布局版本：已自动载入标准演示模板（3×4×2，含双提升机与充电桩），微调后点击「发布布局」即可生效。"
      type="warning"
      show-icon
      :closable="false"
    />

    <el-alert
      v-if="externalUpdateNotice"
      :title="externalUpdateNotice"
      type="success"
      show-icon
      @close="externalUpdateNotice = null"
    >
      <template #default>
        <el-button size="small" type="primary" link @click="handleRefreshCurrentLayout">
          立即刷新布局
        </el-button>
      </template>
    </el-alert>

    <ModelerToolbar
      :is-admin="isAdmin"
      :active-layer="store.activeLayer"
      @open-resize="openResizeDialog"
      @open-versions="versionsDrawerVisible = true"
      @publish="handlePublish"
      @import-layout="triggerImportFile"
      @export-layout="handleExportLayout"
    />

    <input
      ref="importInputRef"
      type="file"
      accept=".json,application/json"
      data-testid="import-layout-input"
      class="hidden-file-input"
      @change="handleImportFileChange"
    />

    <div class="modeler-workspace">
      <DevicePalette :read-only="readOnly" />

      <div class="canvas-pane">
        <WarehouseCanvas
          mode="editor"
          :rows="store.draft.rows"
          :columns="store.draft.columns"
          :layer="store.activeLayer"
          :cells="store.activeLayerCells"
          :devices="store.activeLayerDevices"
          :tool="store.activeTool"
          :selected-cell="store.selectedCell"
          :selected-device-id="store.selectedDeviceId"
          :invalid-cell-keys="store.invalidCellKeys"
          :read-only="readOnly"
          @select-cell="store.selectCell"
          @select-device="store.selectDevice"
          @paint-cell="(p) => store.paintCell(store.activeLayer, p.row, p.column, p.kind)"
          @erase-cell="(p) => store.eraseCell(store.activeLayer, p.row, p.column)"
          @batch-fill="
            (r) => store.batchFillRect(store.activeLayer, r.r1, r.c1, r.r2, r.c2, store.fillCellKind)
          "
          @toggle-edge="
            (e) => store.toggleEdgeConnectivity(store.activeLayer, e.row, e.column, e.direction)
          "
          @move-device="(m) => store.moveDevice(m.deviceId, store.activeLayer, m.row, m.column)"
          @drop-new-device="handleDropNewDevice"
        />
      </div>

      <PropertyInspector :read-only="readOnly" />
    </div>

    <ValidationPanel :issues="store.validationIssues" @focus-issue="handleFocusIssue" />

    <VersionHistoryDrawer
      v-model="versionsDrawerVisible"
      :versions="store.versions"
      :current-version="store.currentPublishedVersion"
      :is-admin="isAdmin"
      :loading="store.loading || store.publishing"
      @load-version="handleLoadVersion"
      @rollback-version="handleRollback"
    />

    <el-dialog v-model="resizeDialogVisible" title="调整仓库尺寸" width="380px">
      <el-form label-width="96px" size="default">
        <el-form-item label="排数 (Rows)">
          <el-input-number v-model="resizeForm.rows" :min="2" :max="20" />
        </el-form-item>
        <el-form-item label="列数 (Columns)">
          <el-input-number v-model="resizeForm.columns" :min="3" :max="30" />
        </el-form-item>
        <el-form-item label="层数 (Layers)">
          <el-input-number v-model="resizeForm.layers" :min="1" :max="12" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="resizeDialogVisible = false">取消</el-button>
        <el-button type="primary" @click="confirmResize">应用尺寸</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.modeler-page {
  height: 100%;
  padding: 12px;
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
}

.modeler-workspace {
  flex: 1;
  display: flex;
  gap: 10px;
  min-height: 440px;
}

.canvas-pane {
  flex: 1;
  min-width: 0;
  min-height: 440px;
}

.hidden-file-input {
  display: none;
}
</style>
