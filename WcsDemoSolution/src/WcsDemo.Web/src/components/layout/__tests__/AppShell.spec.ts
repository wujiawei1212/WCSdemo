import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import AppShell from '@/components/layout/AppShell.vue'
import { useAuthStore } from '@/stores/auth'

describe('AppShell 导航壳层', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
  })

  it('按角色过滤系统管理分组菜单', async () => {
    const authStore = useAuthStore()
    authStore.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'viewer1', displayName: '观察员', isActive: true, roles: ['Viewer'] },
    })

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        {
          path: '/',
          component: AppShell,
          children: [
            { path: 'warehouse/modeler', component: { template: '<div>建模</div>' }, meta: { title: '仓库建模器' } },
          ],
        },
      ],
    })
    await router.push('/warehouse/modeler')
    await router.isReady()

    const wrapper = mount(AppShell, {
      global: { plugins: [ElementPlus, router] },
    })

    expect(wrapper.text()).toContain('仓库建模器')
    expect(wrapper.text()).toContain('观察员')
    expect(wrapper.text()).not.toContain('用户管理')
    expect(wrapper.text()).not.toContain('P7')
  })
})
