<script setup lang="ts">
/**
 * 系统登录页面。
 * 数据流：校验表单后调用 authStore.login 获取 JWT 与用户信息，并按 query.redirect 安全回跳目标页或 DEFAULT_HOME_PATH。
 * 权限边界：公开路由（meta.requiresAuth: false），内置默认管理员演示账号（admin / Admin@123）一键填入功能。
 */
import { reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Lock, User } from '@element-plus/icons-vue'
import { useAuthStore } from '@/stores/auth'
import { DEFAULT_HOME_PATH } from '@/router/guards'

const route = useRoute()
const router = useRouter()
const authStore = useAuthStore()

const form = reactive({
  userName: '',
  password: '',
})
const loading = ref(false)
const errorMessage = ref('')

/** 一键填充默认管理员演示账号凭据，便于本地联调与演示 */
function fillDemoAdmin(): void {
  form.userName = 'admin'
  form.password = 'Admin@123'
}

/** 校验凭据并执行登录，成功后跳转到经过站内安全校验的目标路径 */
async function handleSubmit(): Promise<void> {
  errorMessage.value = ''
  if (!form.userName.trim() || !form.password) {
    errorMessage.value = '请输入用户名和密码'
    return
  }

  loading.value = true
  try {
    await authStore.login({
      userName: form.userName.trim(),
      password: form.password,
    })
    const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : DEFAULT_HOME_PATH
    // 仅放行单斜杠开头的站内相对路径，拦截 '//' 协议相对外链以防开放重定向
    const safeRedirect = redirect.startsWith('/') && !redirect.startsWith('//') ? redirect : DEFAULT_HOME_PATH
    await router.push(safeRedirect)
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '登录失败，请稍后重试'
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="login-page">
    <div class="login-card">
      <div class="login-header">
        <h1>WCS + WMS 智能立库系统</h1>
        <p>四向穿梭车调度 · 2D 数字孪生建模 · 实时仓储监控</p>
      </div>

      <el-alert
        v-if="errorMessage"
        :title="errorMessage"
        type="error"
        show-icon
        :closable="false"
        class="login-alert"
      />

      <el-form label-position="top" @submit.prevent="handleSubmit">
        <el-form-item label="用户名">
          <el-input
            v-model="form.userName"
            data-testid="username-input"
            placeholder="请输入用户名"
            size="large"
            :prefix-icon="User"
            autocomplete="username"
          />
        </el-form-item>

        <el-form-item label="密码">
          <el-input
            v-model="form.password"
            data-testid="password-input"
            type="password"
            show-password
            placeholder="请输入密码"
            size="large"
            :prefix-icon="Lock"
            autocomplete="current-password"
            @keyup.enter="handleSubmit"
          />
        </el-form-item>

        <el-button
          type="primary"
          size="large"
          class="submit-btn"
          data-testid="login-submit"
          :loading="loading"
          @click="handleSubmit"
        >
          登录系统
        </el-button>
      </el-form>

      <div class="demo-hint">
        <span>默认管理员演示账号：<code>admin</code> / <code>Admin@123</code></span>
        <el-button link type="primary" size="small" @click="fillDemoAdmin">一键填入</el-button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.login-page {
  min-height: 100vh;
  display: flex;
  align-items: center;
  justify-content: center;
  background: linear-gradient(135deg, #0f172a 0%, #1e293b 55%, #1d4ed8 100%);
  padding: 20px;
}

.login-card {
  width: 100%;
  max-width: 420px;
  background: #ffffff;
  border-radius: 12px;
  padding: 32px;
  box-shadow: 0 24px 48px rgba(15, 23, 42, 0.35);
}

.login-header {
  text-align: center;
  margin-bottom: 24px;
}

.login-header h1 {
  margin: 0 0 8px;
  font-size: 22px;
  color: #0f172a;
}

.login-header p {
  margin: 0;
  font-size: 13px;
  color: #64748b;
}

.login-alert {
  margin-bottom: 16px;
}

.submit-btn {
  width: 100%;
  margin-top: 8px;
}

.demo-hint {
  margin-top: 20px;
  padding-top: 14px;
  border-top: 1px solid #e5e7eb;
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 12px;
  color: #6b7280;
}

.demo-hint code {
  background: #f1f5f9;
  padding: 2px 6px;
  border-radius: 4px;
  color: #0f172a;
}
</style>
