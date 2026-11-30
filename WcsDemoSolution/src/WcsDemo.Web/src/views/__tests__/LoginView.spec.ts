import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import LoginView from '@/views/LoginView.vue'
import * as authApi from '@/api/auth'

vi.mock('@/api/auth', () => ({
  loginApi: vi.fn(),
  getCurrentUserApi: vi.fn(),
}))

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'Login', component: LoginView },
      { path: '/warehouse/modeler', name: 'LayoutModeler', component: { template: '<div>建模器</div>' } },
      { path: '/dashboard', name: 'Dashboard', component: { template: '<div>仪表盘</div>' } },
    ],
  })
}

describe('LoginView 登录页', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('登录成功后跳转目标页面', async () => {
    vi.mocked(authApi.loginApi).mockResolvedValue({
      token: 'jwt-123',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      userName: 'admin',
      displayName: '系统管理员',
      roles: ['Admin'],
    })

    const router = createTestRouter()
    await router.push('/login?redirect=/dashboard')
    await router.isReady()

    const wrapper = mount(LoginView, {
      global: { plugins: [ElementPlus, router] },
    })

    await wrapper.get('input[data-testid="username-input"]').setValue('admin')
    await wrapper.get('input[data-testid="password-input"]').setValue('Admin@123')
    await wrapper.get('button[data-testid="login-submit"]').trigger('click')
    await flushPromises()

    expect(authApi.loginApi).toHaveBeenCalledWith({ userName: 'admin', password: 'Admin@123' })
    expect(router.currentRoute.value.path).toBe('/dashboard')
  })

  it('忽略协议相对路径 redirect 防止开放重定向', async () => {
    vi.mocked(authApi.loginApi).mockResolvedValue({
      token: 'jwt-123',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      userName: 'admin',
      displayName: '系统管理员',
      roles: ['Admin'],
    })

    const router = createTestRouter()
    await router.push('/login?redirect=//evil.com/phish')
    await router.isReady()

    const wrapper = mount(LoginView, {
      global: { plugins: [ElementPlus, router] },
    })

    await wrapper.get('input[data-testid="username-input"]').setValue('admin')
    await wrapper.get('input[data-testid="password-input"]').setValue('Admin@123')
    await wrapper.get('button[data-testid="login-submit"]').trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.path).toBe('/warehouse/modeler')
  })

  it('登录失败时展示后端错误消息', async () => {
    vi.mocked(authApi.loginApi).mockRejectedValue(new Error('用户名或密码错误'))

    const router = createTestRouter()
    await router.push('/login')
    await router.isReady()

    const wrapper = mount(LoginView, {
      global: { plugins: [ElementPlus, router] },
    })

    await wrapper.get('input[data-testid="username-input"]').setValue('admin')
    await wrapper.get('input[data-testid="password-input"]').setValue('wrong')
    await wrapper.get('button[data-testid="login-submit"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('用户名或密码错误')
  })
})
