<script setup lang="ts">
import { computed } from 'vue'
import { useLayoutStore, type EditorTool } from '@/stores/layout'
import type { GridCellKind } from '@/types/layout'

const props = defineProps<{
  isAdmin: boolean
}>()

const emit = defineEmits<{
  (e: 'open-resize'): void
  (e: 'open-versions'): void
  (e: 'publish'): void
}>()

const store = useLayoutStore()

const tools: Array<{ key: EditorTool; label: string; hint?: string }> = [
  { key: 'select', label: '选择' },
  { key: 'pan', label: '平移', hint: '拖拽移动画布（也支持空格+拖拽）' },
  { key: 'paint-location', label: '库位' },
  { key: 'paint-aisle', label: '过道' },
  { key: 'paint-charging', label: '充电桩' },
  { key: 'paint-buffer', label: '缓冲位' },
  { key: 'paint-hoist', label: '井道口' },
  { key: 'fill-rect', label: '框选填充' },
  { key: 'eraser', label: '橡皮擦' },
  { key: 'connect', label: '联通线' },
]

const fillOptions: Array<{ value: GridCellKind; label: string }> = [
  { value: 'Location', label: '库位' },
  { value: 'Aisle', label: '过道' },
  { value: 'Buffer', label: '缓冲位' },
]

const layerList = computed(() =>
  Array.from({ length: store.draft.layers }, (_, i) => i + 1),
)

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
            :type="store.activeTool === t.key ? 'primary' : 'default'"
            :disabled="!isAdmin && t.key !== 'select' && t.key !== 'pan'"
            :title="t.hint"
            @click="store.activeTool = t.key"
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
