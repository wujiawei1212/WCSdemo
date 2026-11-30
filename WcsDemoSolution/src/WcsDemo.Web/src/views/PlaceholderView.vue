<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'

const route = useRoute()
const router = useRouter()

const title = computed(() => String(route.meta?.title || '功能建设中'))
const phaseNote = computed(() => String(route.meta?.phaseNote || '该页面将在阶段 7 交付。'))
</script>

<template>
  <div class="placeholder-wrap">
    <el-card class="placeholder-card" shadow="never">
      <el-empty :description="`${title} — ${phaseNote}`">
        <el-button type="primary" @click="router.push('/warehouse/modeler')">
          前往仓库建模器
        </el-button>
      </el-empty>
    </el-card>
  </div>
</template>

<style scoped>
.placeholder-wrap {
  padding: 24px;
}

.placeholder-card {
  max-width: 680px;
  margin: 40px auto;
}
</style>
