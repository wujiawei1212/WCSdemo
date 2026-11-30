<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { listOperationLogsApi } from '@/api/system'
import type { OperationLogDto } from '@/types/system'
import { formatDateTime } from '@/utils/formatters'

const loading = ref(false)
const logs = ref<OperationLogDto[]>([])
const take = ref(100)
const categoryFilter = ref('')
const keyword = ref('')

const categories = computed(() =>
  Array.from(new Set(logs.value.map((l) => l.category))).sort(),
)

const filteredLogs = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  return logs.value.filter((log) => {
    if (categoryFilter.value && log.category !== categoryFilter.value) return false
    if (!kw) return true
    return (
      log.message.toLowerCase().includes(kw) ||
      (log.userName ?? '').toLowerCase().includes(kw) ||
      log.category.toLowerCase().includes(kw)
    )
  })
})

async function loadLogs(): Promise<void> {
  loading.value = true
  try {
    logs.value = await listOperationLogsApi(take.value)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载操作日志失败')
  } finally {
    loading.value = false
  }
}

onMounted(() => void loadLogs())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="categoryFilter" clearable placeholder="全部分类" style="width: 150px">
          <el-option v-for="c in categories" :key="c" :label="c" :value="c" />
        </el-select>
        <el-input
          v-model="keyword"
          data-testid="log-keyword-input"
          clearable
          placeholder="搜索操作内容 / 操作人"
          style="width: 240px"
        />
        <el-select v-model="take" style="width: 120px" @change="loadLogs">
          <el-option label="最近 100" :value="100" />
          <el-option label="最近 200" :value="200" />
          <el-option label="最近 500" :value="500" />
        </el-select>
      </div>
      <el-button :icon="Refresh" :loading="loading" @click="loadLogs">刷新</el-button>
    </div>

    <el-table v-loading="loading" :data="filteredLogs" border stripe>
      <el-table-column prop="id" label="ID" width="80" />
      <el-table-column prop="category" label="模块分类" width="145">
        <template #default="{ row }">
          <el-tag size="small" effect="plain">{{ row.category }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column prop="message" label="审计详情" min-width="300" />
      <el-table-column prop="userName" label="操作人" width="130">
        <template #default="{ row }">{{ row.userName || 'system' }}</template>
      </el-table-column>
      <el-table-column label="操作时间" width="175">
        <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
      </el-table-column>
    </el-table>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters { display: flex; gap: 10px; flex-wrap: wrap; }
</style>
