<script setup lang="ts">
import { useRouter } from 'vue-router'
import { DEFAULT_HOME_PATH } from '@/router/guards'

const router = useRouter()
</script>

<template>
  <div class="forbidden-page">
    <el-result icon="warning" title="403 无访问权限" sub-title="当前登录角色无权访问该页面，请联系系统管理员。">
      <template #extra>
        <el-button type="primary" @click="router.push(DEFAULT_HOME_PATH)">返回仓库建模器</el-button>
      </template>
    </el-result>
  </div>
</template>

<style scoped>
.forbidden-page {
  min-height: 60vh;
  display: flex;
  align-items: center;
  justify-content: center;
}
</style>
