import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { disconnectRealtime } from '@/composables/useRealtime'
import type { UserRole } from '@/types/auth'

/** 封装当前登录用户、RBAC 权限判定与安全登出跳转的组合式函数 */
export function useAuth() {
  const authStore = useAuthStore()
  const router = useRouter()

  const userName = computed(() => authStore.user?.userName ?? '')
  const displayName = computed(() => authStore.user?.displayName || authStore.user?.userName || '')
  const primaryRole = computed<UserRole | ''>(() => authStore.roles[0] ?? '')

  /** 清理本地认证态、重置设备实时订阅并断开 SignalR 后跳转至登录页 */
  async function logoutAndRedirect(): Promise<void> {
    authStore.logout()
    useDeviceStore().reset()
    await disconnectRealtime()
    await router.push({ name: 'Login' })
  }

  return {
    authStore,
    userName,
    displayName,
    primaryRole,
    isAuthenticated: computed(() => authStore.isAuthenticated),
    isAdmin: computed(() => authStore.isAdmin),
    isOperatorOrAbove: computed(() => authStore.isOperatorOrAbove),
    hasAnyRole: (roles?: readonly UserRole[]) => authStore.hasAnyRole(roles),
    logoutAndRedirect,
  }
}
