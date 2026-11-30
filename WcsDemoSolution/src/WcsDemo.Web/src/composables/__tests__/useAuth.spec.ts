import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import { defineComponent } from 'vue'
import { useAuth } from '@/composables/useAuth'
import { useAuthStore } from '@/stores/auth'
import { useDeviceStore } from '@/stores/devices'
import * as realtimeMod from '@/composables/useRealtime'

vi.mock('@/composables/useRealtime', () => ({
  disconnectRealtime: vi.fn().mockResolvedValue(undefined),
}))

describe('useAuth 登出与跨会话清理', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('logoutAndRedirect 同时清空认证态、重置设备 store 并断开实时连接', async () => {
    const authStore = useAuthStore()
    authStore.setSession({
      token: 'jwt-user-a',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'userA', displayName: '用户A', isActive: true, roles: ['Admin'] },
    })

    const deviceStore = useDeviceStore()
    deviceStore.lowBatteryThreshold = 35
    deviceStore.loading = true
    deviceStore.waitingDeviceIds = new Set(['SHUTTLE-01'])
    deviceStore.recordAlert({
      level: 'error',
      title: '遗留告警',
      detail: '来自账号 A',
      occurredAt: '2026-11-30T10:00:00Z',
    })

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/dashboard', name: 'Dashboard', component: { template: '<div />' } },
        { path: '/login', name: 'Login', component: { template: '<div />' } },
      ],
    })
    await router.push('/dashboard')
    await router.isReady()

    let composable!: ReturnType<typeof useAuth>
    const Host = defineComponent({
      setup() {
        composable = useAuth()
        return () => null
      },
    })

    const { mount } = await import('@vue/test-utils')
    const wrapper = mount(Host, { global: { plugins: [router] } })

    await composable.logoutAndRedirect()

    expect(authStore.isAuthenticated).toBe(false)
    expect(deviceStore.alerts).toHaveLength(0)
    expect(deviceStore.waitingDeviceIds.size).toBe(0)
    expect(deviceStore.lowBatteryThreshold).toBe(20)
    expect(deviceStore.loading).toBe(false)
    expect(realtimeMod.disconnectRealtime).toHaveBeenCalledTimes(1)
    expect(router.currentRoute.value.name).toBe('Login')

    wrapper.unmount()
  })
})
