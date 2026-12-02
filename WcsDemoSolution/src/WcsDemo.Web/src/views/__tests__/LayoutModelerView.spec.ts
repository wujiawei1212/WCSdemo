import { describe, it, expect, vi, beforeEach } from 'vitest'
import { nextTick } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { useAuthStore } from '@/stores/auth'
import { useLayoutStore } from '@/stores/layout'
import { createStarterLayout } from '@/utils/layoutTemplates'
import * as layoutsApi from '@/api/layouts'

const realtimeHandlers = new Map<string, Set<(payload: unknown) => void>>()
const unsubscribeSpy = vi.fn()
const connectMock = vi.fn().mockResolvedValue(undefined)
const onMock = vi.fn((event: string, handler: (payload: unknown) => void) => {
  if (!realtimeHandlers.has(event)) {
    realtimeHandlers.set(event, new Set())
  }
  realtimeHandlers.get(event)!.add(handler)
  return () => {
    unsubscribeSpy()
    realtimeHandlers.get(event)?.delete(handler)
  }
})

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
    connect: connectMock,
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: onMock,
  }),
}))

describe('LayoutModelerView 仓库建模器页面', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    realtimeHandlers.clear()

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

  it('收到 LayoutPublished 事件时展示更新提醒，点击立即刷新布局后重载并清除横幅', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    const handlers = realtimeHandlers.get('LayoutPublished')
    expect(handlers?.size).toBe(1)
    handlers?.forEach((fn) => fn({ versionNumber: 3, publishedAt: '2026-11-30T10:20:00Z' }))
    await flushPromises()

    expect(wrapper.text()).toContain('检测到服务器已发布新布局版本 v3')

    const template = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValueOnce({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:20:00Z',
    })

    const refreshBtn = wrapper
      .findAll('button')
      .find((b) => b.text().includes('立即刷新布局'))
    expect(refreshBtn).toBeDefined()
    await refreshBtn!.trigger('click')
    await flushPromises()

    expect(layoutsApi.getCurrentLayoutApi).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).not.toContain('检测到服务器已发布新布局版本 v3')
  })

  it('在 loadCurrentLayout 完成前卸载组件时仍能清理 SignalR 订阅且不触发后续连接', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    let resolveLayout!: (value: Awaited<ReturnType<typeof layoutsApi.getCurrentLayoutApi>>) => void
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolveLayout = resolve
        }),
    )

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })

    expect(onMock).toHaveBeenCalledWith('LayoutPublished', expect.any(Function))
    wrapper.unmount()

    expect(unsubscribeSpy).toHaveBeenCalledTimes(1)

    const template = createStarterLayout()
    resolveLayout({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 2,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    await flushPromises()

    expect(connectMock).not.toHaveBeenCalled()
  })

  it('非第 1 层禁用输送线格工具并自动切回 select，快速添加 Conveyor 自动切至第 1 层边界格', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    const store = useLayoutStore()
    const conveyorToolBtn = wrapper.get('[data-testid="tool-paint-conveyor"]')
    expect(conveyorToolBtn.attributes('disabled')).toBeUndefined()

    await conveyorToolBtn.trigger('click')
    expect(store.activeTool).toBe('paint-conveyor')

    // 切换至第 2 层：工具自动切回 select，按钮禁用并带提示
    store.activeLayer = 2
    await nextTick()
    expect(store.activeTool).toBe('select')
    expect(conveyorToolBtn.attributes('disabled')).toBeDefined()
    expect(conveyorToolBtn.attributes('title')).toContain('仅第 1 层可放置输送线')

    // 第 2 层点击快速添加输送线：自动切至第 1 层并落位到可用边界格
    expect(wrapper.text()).toContain('仅第 1 层边界 · 出入库出入口')
    await wrapper.get('[data-testid="quick-add-Conveyor"]').trigger('click')
    await nextTick()

    expect(store.activeLayer).toBe(1)
    const conv2 = store.draft.devices.find((d) => d.deviceId === 'CONVEYOR-02')
    expect(conv2).toBeDefined()
    expect(conv2!.layer).toBe(1)
    expect(
      conv2!.row === 1 ||
        conv2!.row === store.draft.rows ||
        conv2!.column === 1 ||
        conv2!.column === store.draft.columns,
    ).toBe(true)
    expect(store.getCell(1, conv2!.row, conv2!.column)?.kind).toBe('Conveyor')
    expect(store.validationIssues).toEqual([])

    // 第 2 层向画布内部格拖入 Conveyor：自动切回第 1 层并落位到可用边界格
    store.activeLayer = 2
    await nextTick()
    wrapper.getComponent(WarehouseCanvas).vm.$emit('drop-new-device', {
      kind: 'Conveyor',
      row: 2,
      column: 2,
    })
    await nextTick()

    expect(store.activeLayer).toBe(1)
    const conv3 = store.draft.devices.find((d) => d.deviceId === 'CONVEYOR-03')
    expect(conv3).toBeDefined()
    expect(conv3!.layer).toBe(1)
    expect(
      conv3!.row === 1 ||
        conv3!.row === store.draft.rows ||
        conv3!.column === 1 ||
        conv3!.column === store.draft.columns,
    ).toBe(true)
    expect(store.getCell(1, conv3!.row, conv3!.column)?.kind).toBe('Conveyor')
    expect(store.validationIssues).toEqual([])
  })
})
