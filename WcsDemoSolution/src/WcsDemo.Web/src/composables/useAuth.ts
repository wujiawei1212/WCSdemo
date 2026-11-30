import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import { disconnectRealtime } from '@/composables/useRealtime'
import type { UserRole } from '@/types/auth'

export function useAuth() {
  const authStore = useAuthStore()
  const router = useRouter()

  const userName = computed(() => authStore.user?.userName ?? '')
  const displayName = computed(() => authStore.user?.displayName || authStore.user?.userName || '')
  const primaryRole = computed<UserRole | ''>(() => authStore.roles[0] ?? '')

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
