import { describe, it, expect, beforeEach } from 'vitest'
import { createRouter, createMemoryHistory } from 'vue-router'
import { setActivePinia, createPinia } from 'pinia'
import { installAuthGuard } from '@/router/guards'
import { useAuthStore } from '@/stores/auth'

const Dummy = { template: '<div />' }

function makeRouter() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'Login', component: Dummy, meta: { requiresAuth: false } },
      { path: '/403', name: 'Forbidden', component: Dummy, meta: { requiresAuth: true } },
      {
        path: '/warehouse/modeler',
        name: 'LayoutModeler',
        component: Dummy,
        meta: { requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: '/system/users',
        name: 'Users',
        component: Dummy,
        meta: { requiresAuth: true, roles: ['Admin'] },
      },
    ],
  })
  installAuthGuard(router)
  return router
}

describe('RBAC 路由守卫', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
  })

  it('未登录访问受保护页面时重定向至登录页并携带 redirect', async () => {
    const router = makeRouter()
    await router.push('/warehouse/modeler')
    expect(router.currentRoute.value.name).toBe('Login')
    expect(router.currentRoute.value.query.redirect).toBe('/warehouse/modeler')
  })

  it('已登录但缺少角色权限时重定向至 403', async () => {
    const store = useAuthStore()
    store.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'v1', displayName: '访客', isActive: true, roles: ['Viewer'] },
    })

    const router = makeRouter()
    await router.push('/system/users')
    expect(router.currentRoute.value.name).toBe('Forbidden')

    await router.push('/warehouse/modeler')
    expect(router.currentRoute.value.name).toBe('LayoutModeler')
  })

  it('已登录访问 /login 时自动跳转默认主页', async () => {
    const store = useAuthStore()
    store.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const router = makeRouter()
    await router.push('/login')
    expect(router.currentRoute.value.path).toBe('/warehouse/modeler')
  })
})
