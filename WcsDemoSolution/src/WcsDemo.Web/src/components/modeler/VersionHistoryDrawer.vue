<script setup lang="ts">
import type { LayoutVersionSummary } from '@/types/layout'

defineProps<{
  modelValue: boolean
  versions: LayoutVersionSummary[]
  currentVersion: number | null
  isAdmin: boolean
  loading: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', visible: boolean): void
  (e: 'load-version', versionNumber: number): void
  (e: 'rollback-version', versionNumber: number): void
}>()

function formatTime(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  const y = date.getFullYear()
  const m = String(date.getMonth() + 1).padStart(2, '0')
  const d = String(date.getDate()).padStart(2, '0')
  const hh = String(date.getHours()).padStart(2, '0')
  const mm = String(date.getMinutes()).padStart(2, '0')
  const ss = String(date.getSeconds()).padStart(2, '0')
  return `${y}年${m}月${d}日 ${hh}:${mm}:${ss}`
}
</script>

<template>
  <el-drawer
    :model-value="modelValue"
    title="布局版本历史与回滚"
    size="420px"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-empty v-if="versions.length === 0" description="暂无已发布布局版本" />

    <div v-else class="version-list">
      <div v-for="ver in versions" :key="ver.id" class="version-card">
        <div class="ver-head">
          <span class="ver-no">版本 v{{ ver.versionNumber }}</span>
          <el-tag v-if="ver.versionNumber === currentVersion" type="success" size="small">
            当前生效
          </el-tag>
        </div>
        <div class="ver-time">发布时间：{{ formatTime(ver.publishedAt) }}</div>
        <div class="ver-actions">
          <el-button size="small" :loading="loading" @click="emit('load-version', ver.versionNumber)">
            载入画布预览
          </el-button>
          <el-popconfirm
            v-if="isAdmin && ver.versionNumber !== currentVersion"
            :title="`确认回滚生效布局至版本 v${ver.versionNumber}？（空仓状态才允许回滚）`"
            confirm-button-text="确认回滚"
            cancel-button-text="取消"
            @confirm="emit('rollback-version', ver.versionNumber)"
          >
            <template #reference>
              <el-button size="small" type="warning" plain :loading="loading">
                回滚至此版本
              </el-button>
            </template>
          </el-popconfirm>
        </div>
      </div>
    </div>
  </el-drawer>
</template>

<style scoped>
.version-list {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.version-card {
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  background: #f8fafc;
}

.ver-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 6px;
}

.ver-no {
  font-weight: 600;
  font-size: 14px;
}

.ver-time {
  font-size: 12px;
  color: var(--wcs-text-muted);
  margin-bottom: 10px;
}

.ver-actions {
  display: flex;
  gap: 8px;
}
</style>
