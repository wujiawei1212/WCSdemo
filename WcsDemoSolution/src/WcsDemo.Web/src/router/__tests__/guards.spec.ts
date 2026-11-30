import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createRouter, createMemoryHistory } from 'vue-router'
import { setActivePinia, createPinia } from 'pinia'
import { installAuthGuard } from '@/router/guards'
import { AUTH_STORAGE_KEY, useAuthStore } from '@/stores/auth'
import * as authApi from '@/api/auth'

vi.mock('@/api/auth', () => ({
  loginApi: vi.fn(),
  getCurrentUserApi: vi.fn(),
}))

const Dummy = { template: '<div />' }

function makeRouter() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'Login', component: Dummy, meta: { requiresAuth: false } },
      { path: '/403', name: 'Forbidden', component: Dummy, meta: { requiresAuth: true } },
      {
        path: '/dashboard',
        name: 'Dashboard',
        component: Dummy,
        meta: { requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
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
    vi.clearAllMocks()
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
    expect(router.currentRoute.value.path).toBe('/dashboard')
  })

  it('冷刷新命中带 user 缓存时仍校验 /auth/me 并刷新最新角色', async () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'cached-jwt',
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: { id: '2', userName: 'v1', displayName: '访客', isActive: true, roles: ['Viewer'] },
      }),
    )
    vi.mocked(authApi.getCurrentUserApi).mockResolvedValue({
      id: '2',
      userName: 'v1',
      displayName: '系统管理员',
      isActive: true,
      roles: ['Admin'],
    })

    const store = useAuthStore()
    expect(store.sessionVerified).toBe(false)

    const router = makeRouter()
    await router.push('/system/users')

    expect(authApi.getCurrentUserApi).toHaveBeenCalledTimes(1)
    expect(store.sessionVerified).toBe(true)
    expect(store.isAdmin).toBe(true)
    expect(router.currentRoute.value.name).toBe('Users')
  })

  it('冷刷新命中带 user 缓存但 /auth/me 校验失败时登出并跳转登录页', async () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'revoked-jwt',
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
      }),
    )
    vi.mocked(authApi.getCurrentUserApi).mockRejectedValue(new Error('401'))

    const store = useAuthStore()
    const router = makeRouter()
    await router.push('/system/users')

    expect(authApi.getCurrentUserApi).toHaveBeenCalledTimes(1)
    expect(store.token).toBeNull()
    expect(router.currentRoute.value.name).toBe('Login')
    expect(router.currentRoute.value.query.redirect).toBe('/system/users')
  })

  it('冷刷新访问 /system/users 触发 401 且 onUnauthorized 仅在已匹配路由时跳转，不覆盖深链 redirect', async () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'revoked-jwt',
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
      }),
    )

    const store = useAuthStore()
    const router = makeRouter()
    const pushSpy = vi.spyOn(router, 'push')

    const onUnauthorized = () => {
      store.logout()
      if (router.currentRoute.value.matched.length > 0 && router.currentRoute.value.name !== 'Login') {
        void router.push({
          name: 'Login',
          query: { redirect: router.currentRoute.value.fullPath },
        })
      }
    }

    vi.mocked(authApi.getCurrentUserApi).mockImplementation(async () => {
      onUnauthorized()
      throw new Error('401')
    })

    await router.push('/system/users')

    expect(pushSpy).toHaveBeenCalledTimes(1)
    expect(router.currentRoute.value.path).toBe('/login')
    expect(router.currentRoute.value.name).toBe('Login')
    expect(router.currentRoute.value.query.redirect).toBe('/system/users')
    expect(router.currentRoute.value.query.redirect).not.toBe('/')
  })
})
