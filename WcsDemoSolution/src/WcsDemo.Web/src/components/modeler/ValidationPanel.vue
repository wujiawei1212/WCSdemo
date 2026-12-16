<script setup lang="ts">
/**
 * 建模器底部实时拓扑与设备校验面板组件。
 * 数据流：接收来自 layoutValidator 的校验错误列表并展示通过/错误计数；
 * 用户点击任意错误项时触发 'focus-issue' 事件，由父级建模器视图切换楼层并定位选中对应网格或设备。
 */
import type { LayoutValidationIssue } from '@/utils/layoutValidator'

defineProps<{
  /** 当前布局草稿的实时校验问题列表（空数组表示全部通过） */
  issues: LayoutValidationIssue[]
}>()

const emit = defineEmits<{
  /** 点击错误项时请求父视图跳转并高亮定位问题坐标或设备 */
  (e: 'focus-issue', issue: LayoutValidationIssue): void
}>()
</script>

<template>
  <div class="validation-panel" :class="{ clean: issues.length === 0 }">
    <div class="panel-header">
      <span class="title">
        实时拓扑与设备校验
        <el-tag :type="issues.length === 0 ? 'success' : 'danger'" size="small">
          {{ issues.length === 0 ? '全部通过' : `${issues.length} 项错误` }}
        </el-tag>
      </span>
      <span v-if="issues.length > 0" class="hint">点击任意错误项可自动跳转定位</span>
    </div>

    <div v-if="issues.length > 0" class="issue-list">
      <button
        v-for="(issue, idx) in issues"
        :key="`${issue.code}-${idx}`"
        type="button"
        class="issue-item"
        @click="emit('focus-issue', issue)"
      >
        <span class="issue-code">{{ issue.code }}</span>
        <span class="issue-msg">{{ issue.message }}</span>
      </button>
    </div>
  </div>
</template>

<style scoped>
.validation-panel {
  background: var(--wcs-surface);
  border: 1px solid #fecaca;
  border-radius: 8px;
  padding: 8px 12px;
}

.validation-panel.clean {
  border-color: #bbf7d0;
}

.panel-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.title {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  font-size: 12px;
  font-weight: 600;
}

.hint {
  font-size: 11px;
  color: var(--wcs-text-muted);
}

.issue-list {
  margin-top: 8px;
  max-height: 112px;
  overflow-y: auto;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.issue-item {
  border: none;
  background: #fef2f2;
  color: #991b1b;
  border-radius: 4px;
  padding: 5px 8px;
  text-align: left;
  cursor: pointer;
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 12px;
}

.issue-item:hover {
  background: #fee2e2;
}

.issue-code {
  font-family: monospace;
  font-size: 11px;
  background: rgba(153, 27, 27, 0.12);
  padding: 1px 5px;
  border-radius: 3px;
  flex-shrink: 0;
}
</style>
