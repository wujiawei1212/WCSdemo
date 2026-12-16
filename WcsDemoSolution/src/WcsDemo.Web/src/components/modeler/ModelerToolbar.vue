<script setup lang="ts">
/**
 * 仓库建模器顶部工具栏组件。
 * 职责：承载画布编辑工具切换、撤销/重做、尺寸调整、模板重置、JSON 导入/导出、版本历史、发布入口，
 * 以及楼层切换、跨层复制、联通双向同步和实时校验状态摘要展示。
 * 权限边界：非 Admin 角色仅可使用 select/pan 工具、切换楼层、导出 JSON 与打开版本历史；
 * 其余编辑、导入 JSON（仅 Admin）、重置与发布操作均禁用。
 */
import { computed, watch } from 'vue'
import { useLayoutStore, type EditorTool } from '@/stores/layout'
import type { GridCellKind } from '@/types/layout'

const props = defineProps<{
  /** 当前登录用户是否具备 Admin 角色 */
  isAdmin: boolean
  /** 可选外部受控楼层；未传时回退读取 store.activeLayer */
  activeLayer?: number
}>()

const emit = defineEmits<{
  (e: 'open-resize'): void
  (e: 'open-versions'): void
  (e: 'publish'): void
  (e: 'import-layout'): void
  (e: 'export-layout'): void
}>()

const store = useLayoutStore()

const currentLayer = computed(() => props.activeLayer ?? store.activeLayer)

// 离开第 1 层时同步复位输送线画笔，防止在高层仍以 paint-conveyor 状态误触发绘制
watch(
  currentLayer,
  (layer) => {
    if (layer !== 1 && store.activeTool === 'paint-conveyor') {
      store.activeTool = 'select'
    }
  },
  { flush: 'sync' },
)

const tools: Array<{ key: EditorTool; label: string; hint?: string }> = [
  { key: 'select', label: '选择' },
  { key: 'pan', label: '平移', hint: '拖拽移动画布（也支持空格+拖拽）' },
  { key: 'paint-location', label: '库位' },
  { key: 'paint-aisle', label: '过道' },
  { key: 'paint-charging', label: '充电桩' },
  { key: 'paint-buffer', label: '缓冲位' },
  { key: 'paint-hoist', label: '井道口' },
  { key: 'paint-conveyor', label: '输送线格', hint: '仅第 1 层可放置输送线' },
  { key: 'fill-rect', label: '框选填充' },
  { key: 'eraser', label: '橡皮擦' },
  { key: 'connect', label: '联通线' },
]

/** 判断工具按钮禁用状态：非 Admin 仅放行查看工具，且输送线画笔限定仅第 1 层可用 */
function isToolDisabled(toolKey: EditorTool): boolean {
  if (!props.isAdmin && toolKey !== 'select' && toolKey !== 'pan') {
    return true
  }
  if (toolKey === 'paint-conveyor' && currentLayer.value !== 1) {
    return true
  }
  return false
}

function toolHint(t: { key: EditorTool; hint?: string }): string | undefined {
  if (t.key === 'paint-conveyor' && currentLayer.value !== 1) {
    return '仅第 1 层可放置输送线'
  }
  return t.hint
}

function selectTool(toolKey: EditorTool): void {
  if (isToolDisabled(toolKey)) return
  store.activeTool = toolKey
}

const fillOptions: Array<{ value: GridCellKind; label: string }> = [
  { value: 'Location', label: '库位' },
  { value: 'Aisle', label: '过道' },
  { value: 'Buffer', label: '缓冲位' },
]

const layerList = computed(() =>
  Array.from({ length: store.draft.layers }, (_, i) => i + 1),
)

// 必须同时满足 Admin 权限、零拓扑校验错误且非发布中状态才允许发布布局
const publishDisabled = computed(
  () => !props.isAdmin || store.validationIssues.length > 0 || store.publishing,
)
</script>

<template>
  <div class="modeler-toolbar">
    <div class="toolbar-row">
      <div class="toolbar-group">
        <span class="group-label">工具：</span>
        <el-button-group size="small">
          <el-button
            v-for="t in tools"
            :key="t.key"
            :data-testid="`tool-${t.key}`"
            :type="store.activeTool === t.key ? 'primary' : 'default'"
            :disabled="isToolDisabled(t.key)"
            :title="toolHint(t)"
            @click="selectTool(t.key)"
          >
            {{ t.label }}
          </el-button>
        </el-button-group>

        <el-select
          v-if="store.activeTool === 'fill-rect'"
          v-model="store.fillCellKind"
          size="small"
          style="width: 96px"
        >
          <el-option v-for="opt in fillOptions" :key="opt.value" :label="opt.label" :value="opt.value" />
        </el-select>
      </div>

      <div class="toolbar-group">
        <el-button size="small" :disabled="!isAdmin || !store.canUndo" @click="store.undo()">
          撤销
        </el-button>
        <el-button size="small" :disabled="!isAdmin || !store.canRedo" @click="store.redo()">
          重做
        </el-button>
        <el-button size="small" :disabled="!isAdmin" @click="emit('open-resize')">
          尺寸({{ store.draft.rows }}×{{ store.draft.columns }}×{{ store.draft.layers }})
        </el-button>
        <el-button size="small" :disabled="!isAdmin" @click="store.initFromTemplate()">
          重置模板
        </el-button>
        <el-button
          size="small"
          data-testid="import-layout-btn"
          :disabled="!isAdmin || store.loading || store.publishing"
          @click="emit('import-layout')"
        >
          导入 JSON
        </el-button>
        <el-button
          size="small"
          data-testid="export-layout-btn"
          :disabled="store.loading"
          @click="emit('export-layout')"
        >
          导出 JSON
        </el-button>
        <el-button size="small" @click="emit('open-versions')">
          版本历史
          <el-tag v-if="store.currentPublishedVersion" size="small" type="success" class="ver-tag">
            v{{ store.currentPublishedVersion }}
          </el-tag>
        </el-button>
        <el-button
          type="primary"
          size="small"
          data-testid="publish-layout-btn"
          :loading="store.publishing"
          :disabled="publishDisabled"
          @click="emit('publish')"
        >
          发布布局
        </el-button>
      </div>
    </div>

    <div class="toolbar-row secondary">
      <div class="toolbar-group">
        <span class="group-label">当前楼层：</span>
        <el-radio-group v-model="store.activeLayer" size="small">
          <el-radio-button v-for="layer in layerList" :key="layer" :value="layer">
            L{{ layer }}
          </el-radio-button>
        </el-radio-group>
        <el-button
          v-if="store.draft.layers > 1"
          size="small"
          link
          type="primary"
          :disabled="!isAdmin"
          @click="store.copyLayerToOthers(store.activeLayer)"
        >
          复制 L{{ store.activeLayer }} 到其他层
        </el-button>
      </div>

      <div class="toolbar-group">
        <el-checkbox v-model="store.autoSyncSymmetry" size="small" :disabled="!isAdmin">
          联通自动双向同步
        </el-checkbox>
        <el-tag v-if="store.validationIssues.length === 0" type="success" size="small">
          拓扑校验通过
        </el-tag>
        <el-tag v-else type="danger" size="small">
          待修复问题：{{ store.validationIssues.length }}
        </el-tag>
      </div>
    </div>
  </div>
</template>

<style scoped>
.modeler-toolbar {
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 10px 12px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.toolbar-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 8px;
}

.toolbar-row.secondary {
  padding-top: 6px;
  border-top: 1px dashed #e5e7eb;
}

.toolbar-group {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

.group-label {
  font-size: 12px;
  color: var(--wcs-text-muted);
}

.ver-tag {
  margin-left: 6px;
}
</style>
