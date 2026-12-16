<script setup lang="ts">
/**
 * 布局版本历史与回滚抽屉组件。
 * 数据流：展示服务端已发布的布局版本列表并高亮当前生效版本（currentVersion）。
 * 权限边界：所有角色均可点击「载入画布预览」将指定版本载入本地草稿比对；
 * 仅 Admin 角色对非当前生效版本可见并触发「回滚至此版本」（服务端仅允许在空仓状态下回滚）。
 */
import type { LayoutVersionSummary } from '@/types/layout'
import { formatBeijingDateTimeChinese } from '@/utils/formatters'

defineProps<{
  /** 抽屉显隐双向绑定值 */
  modelValue: boolean
  /** 已发布版本摘要列表 */
  versions: LayoutVersionSummary[]
  /** 当前线上生效版本号 */
  currentVersion: number | null
  /** 是否具备 Admin 权限（控制回滚按钮可见性） */
  isAdmin: boolean
  /** 载入或回滚请求进行中状态 */
  loading: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', visible: boolean): void
  /** 请求将指定历史版本载入建模器画布预览 */
  (e: 'load-version', versionNumber: number): void
  /** 请求将线上生效布局回滚至指定版本 */
  (e: 'rollback-version', versionNumber: number): void
}>()

function formatTime(iso: string): string {
  return formatBeijingDateTimeChinese(iso)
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
