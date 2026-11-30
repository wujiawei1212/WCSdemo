import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import { useAuthStore } from '@/stores/auth'
import { createStarterLayout } from '@/utils/layoutTemplates'
import * as layoutsApi from '@/api/layouts'

vi.mock('@/api/layouts', () => ({
  getCurrentLayoutApi: vi.fn(),
  listLayoutVersionsApi: vi.fn(),
  getLayoutVersionApi: vi.fn(),
  publishLayoutApi: vi.fn(),
  rollbackLayoutApi: vi.fn(),
}))

vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'disconnected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => () => {}),
  }),
}))

describe('LayoutModelerView 仓库建模器页面', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()

    const template = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 2,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(layoutsApi.listLayoutVersionsApi).mockResolvedValue([
      { id: 2, versionNumber: 2, publishedAt: '2026-11-30T10:00:00Z' },
    ])
  })

  it('管理员加载当前布局后允许发布并调用 publishLayoutApi', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const template = createStarterLayout()
    vi.mocked(layoutsApi.publishLayoutApi).mockResolvedValue({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:10:00Z',
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('v2')
    const publishBtn = wrapper.get('button[data-testid="publish-layout-btn"]')
    expect(publishBtn.attributes('disabled')).toBeUndefined()
    await publishBtn.trigger('click')
    await flushPromises()

    expect(layoutsApi.publishLayoutApi).toHaveBeenCalledTimes(1)
  })

  it('非管理员（Viewer）进入建模器时展示只读提示且禁用发布按钮', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'viewer', displayName: '观察员', isActive: true, roles: ['Viewer'] },
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('只读模式')
    const publishBtn = wrapper.get('button[data-testid="publish-layout-btn"]')
    expect(publishBtn.attributes('disabled')).toBeDefined()
  })
})
