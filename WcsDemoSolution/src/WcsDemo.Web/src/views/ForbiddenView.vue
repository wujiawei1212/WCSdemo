<script setup lang="ts">
/**
 * 403 无访问权限兜底页面。
 * 职责：当已登录用户访问超出其角色权限范围的路由时由前置守卫重定向至此，提供返回默认首页入口。
 * 权限边界：所有已登录角色均可访问（meta.requiresAuth: true，无特定角色限制）。
 */
import { useRouter } from 'vue-router'
import { DEFAULT_HOME_PATH } from '@/router/guards'

const router = useRouter()
</script>

<template>
  <div class="forbidden-page">
    <el-result icon="warning" title="403 无访问权限" sub-title="当前登录角色无权访问该页面，请联系系统管理员。">
      <template #extra>
        <el-button type="primary" @click="router.push(DEFAULT_HOME_PATH)">返回仪表盘</el-button>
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
