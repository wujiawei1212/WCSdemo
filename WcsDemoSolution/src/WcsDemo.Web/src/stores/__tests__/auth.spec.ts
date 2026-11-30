import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { useAuthStore, AUTH_STORAGE_KEY } from '@/stores/auth'
import * as authApi from '@/api/auth'

vi.mock('@/api/auth', () => ({
  loginApi: vi.fn(),
  getCurrentUserApi: vi.fn(),
}))

describe('useAuthStore 认证状态管理', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('登录成功后持久化令牌与用户信息并正确计算角色权限', async () => {
    vi.mocked(authApi.loginApi).mockResolvedValue({
      token: 'jwt-abc',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      userName: 'admin',
      displayName: '系统管理员',
      roles: ['Admin'],
    })

    const store = useAuthStore()
    await store.login({ userName: 'admin', password: 'Admin@123' })

    expect(store.isAuthenticated).toBe(true)
    expect(store.isAdmin).toBe(true)
    expect(store.isOperatorOrAbove).toBe(true)
    expect(store.user?.displayName).toBe('系统管理员')
    expect(localStorage.getItem(AUTH_STORAGE_KEY)).toContain('jwt-abc')
  })

  it('令牌过期时视为未认证并在登出后清理缓存', () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'old-jwt',
        expiresAt: new Date(Date.now() - 10_000).toISOString(),
        user: { id: '1', userName: 'viewer', displayName: '观察员', isActive: true, roles: ['Viewer'] },
      }),
    )

    const store = useAuthStore()
    expect(store.isAuthenticated).toBe(false)

    store.logout()
    expect(store.token).toBeNull()
    expect(localStorage.getItem(AUTH_STORAGE_KEY)).toBeNull()
  })

  it('restoreSession 调用 /auth/me 刷新最新角色并在失败时登出', async () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'valid-jwt',
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: null,
      }),
    )
    vi.mocked(authApi.getCurrentUserApi).mockResolvedValue({
      id: 'u-1',
      userName: 'op1',
      displayName: '操作员',
      isActive: true,
      roles: ['Operator'],
    })

    const store = useAuthStore()
    const ok = await store.restoreSession()
    expect(ok).toBe(true)
    expect(store.isOperatorOrAbove).toBe(true)
    expect(store.isAdmin).toBe(false)

    vi.mocked(authApi.getCurrentUserApi).mockRejectedValue(new Error('401'))
    const ok2 = await store.restoreSession()
    expect(ok2).toBe(false)
    expect(store.token).toBeNull()
  })
})
