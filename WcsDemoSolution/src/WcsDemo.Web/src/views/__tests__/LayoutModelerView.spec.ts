import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { nextTick } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { useAuthStore } from '@/stores/auth'
import { useLayoutStore } from '@/stores/layout'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { buildLayoutExportPayload } from '@/utils/layoutPortability'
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

vi.mock('@/api/layouts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/api/layouts')>()
  return {
    ...actual,
    getCurrentLayoutApi: vi.fn(),
    listLayoutVersionsApi: vi.fn(),
    getLayoutVersionApi: vi.fn(),
    publishLayoutApi: vi.fn(),
    rollbackLayoutApi: vi.fn(),
  }
})

vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'disconnected' },
    connect: connectMock,
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: onMock,
  }),
}))

describe('LayoutModelerView 仓库建模器页面', () => {
  const activeSpies: Array<{ mockRestore: () => void }> = []
  const trackSpy = <T extends { mockRestore: () => void }>(spy: T): T => {
    activeSpies.push(spy)
    return spy
  }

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

  afterEach(() => {
    while (activeSpies.length > 0) {
      activeSpies.pop()?.mockRestore()
    }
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

  it('Admin 点击导出按钮触发 JSON Blob 下载，无校验错弹 success，存在校验问题仍允许导出并弹 warning', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const successSpy = trackSpy(
      vi.spyOn(ElMessage, 'success').mockImplementation(() => ({ close: vi.fn() })),
    )
    const warningSpy = trackSpy(
      vi.spyOn(ElMessage, 'warning').mockImplementation(() => ({ close: vi.fn() })),
    )

    const createdBlobs: Blob[] = []
    const origCreateObjectUrl = URL.createObjectURL
    const origRevokeObjectUrl = URL.revokeObjectURL
    const createObjectUrlSpy = vi.fn((obj: Blob | MediaSource) => {
      createdBlobs.push(obj as Blob)
      return 'blob:layout-export-url'
    })
    const revokeObjectUrlSpy = vi.fn()
    URL.createObjectURL = createObjectUrlSpy
    URL.revokeObjectURL = revokeObjectUrlSpy
    trackSpy({
      mockRestore: () => {
        URL.createObjectURL = origCreateObjectUrl
        URL.revokeObjectURL = origRevokeObjectUrl
      },
    })

    let lastDownloadName = ''
    let anchorClickCount = 0
    const origCreateElement = document.createElement.bind(document)
    trackSpy(
      vi.spyOn(document, 'createElement').mockImplementation(((
        tagName: string,
        options?: ElementCreationOptions,
      ) => {
        const el = origCreateElement(tagName, options)
        if (tagName.toLowerCase() === 'a') {
          vi.spyOn(el as HTMLAnchorElement, 'click').mockImplementation(() => {
            anchorClickCount += 1
            lastDownloadName = (el as HTMLAnchorElement).download
          })
        }
        return el
      }) as typeof document.createElement),
    )

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    const exportBtn = wrapper.get('button[data-testid="export-layout-btn"]')
    expect(exportBtn.attributes('disabled')).toBeUndefined()

    // 1. 无校验错误：正常下载并弹出 success
    await exportBtn.trigger('click')
    await flushPromises()

    expect(createObjectUrlSpy).toHaveBeenCalledTimes(1)
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:layout-export-url')
    expect(anchorClickCount).toBe(1)
    expect(lastDownloadName).toMatch(/\.json$/)
    expect(createdBlobs[0]?.type).toContain('application/json')
    expect(successSpy).toHaveBeenCalledTimes(1)
    expect(warningSpy).not.toHaveBeenCalled()

    // 2. 存在校验错误：仍允许导出并弹出 warning
    const store = useLayoutStore()
    store.draft.devices = []
    await nextTick()
    expect(store.validationIssues.length).toBeGreaterThan(0)

    await exportBtn.trigger('click')
    await flushPromises()

    expect(createObjectUrlSpy).toHaveBeenCalledTimes(2)
    expect(revokeObjectUrlSpy).toHaveBeenCalledTimes(2)
    expect(anchorClickCount).toBe(2)
    expect(warningSpy).toHaveBeenCalledTimes(1)
  })

  it('Admin 导入合法 JSON 更新草稿并弹成功提示，含拓扑告警弹 warning，非法 JSON 或超大文件弹 error 且不破坏现有草稿', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const successSpy = trackSpy(
      vi.spyOn(ElMessage, 'success').mockImplementation(() => ({ close: vi.fn() })),
    )
    const warningSpy = trackSpy(
      vi.spyOn(ElMessage, 'warning').mockImplementation(() => ({ close: vi.fn() })),
    )
    const errorSpy = trackSpy(
      vi.spyOn(ElMessage, 'error').mockImplementation(() => ({ close: vi.fn() })),
    )

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    const store = useLayoutStore()
    const importDraftSpy = vi.spyOn(store, 'importDraft')
    const fileInput = wrapper.get('input[data-testid="import-layout-input"]')
    const inputEl = fileInput.element as HTMLInputElement

    const dispatchFile = async (file: File) => {
      Object.defineProperty(inputEl, 'files', {
        value: [file],
        configurable: true,
      })
      await fileInput.trigger('change')
      await flushPromises()
    }

    const createJsonFile = (content: string, name: string, overrideSize?: number) => {
      const file = new File([content], name, { type: 'application/json' })
      Object.defineProperty(file, 'text', {
        value: () => Promise.resolve(content),
        configurable: true,
      })
      if (overrideSize !== undefined) {
        Object.defineProperty(file, 'size', {
          value: overrideSize,
          configurable: true,
        })
      }
      return file
    }

    // 1. 合法无告警 JSON
    const validDraft = createStarterLayout({ warehouseName: '导入目标仓' })
    const validPayload = JSON.stringify(buildLayoutExportPayload(validDraft, 5))
    await dispatchFile(createJsonFile(validPayload, 'valid.json'))

    expect(importDraftSpy).toHaveBeenCalledTimes(1)
    expect(store.draft.warehouseName).toBe('导入目标仓')
    expect(store.validationIssues).toEqual([])
    expect(successSpy).toHaveBeenCalledTimes(1)
    expect(successSpy.mock.calls[0]?.[0]).toContain('Ctrl+Z')

    // 2. 合法结构但含业务拓扑告警（移除全部设备）
    const warnDraft = createStarterLayout({ warehouseName: '待修复仓' })
    warnDraft.devices = []
    const warnPayload = JSON.stringify(buildLayoutExportPayload(warnDraft, null))
    await dispatchFile(createJsonFile(warnPayload, 'warn.json'))

    expect(importDraftSpy).toHaveBeenCalledTimes(2)
    expect(store.draft.warehouseName).toBe('待修复仓')
    expect(store.validationIssues.length).toBeGreaterThan(0)
    expect(warningSpy).toHaveBeenCalledTimes(1)
    expect(warningSpy.mock.calls[0]?.[0]).toContain('待修复问题')

    // 3. 非法 JSON：弹 error 且不破坏现有草稿
    const draftBeforeError = store.draft.warehouseName
    await dispatchFile(createJsonFile('{ invalid json', 'broken.json'))

    expect(errorSpy).toHaveBeenCalledTimes(1)
    expect(store.draft.warehouseName).toBe(draftBeforeError)
    expect(importDraftSpy).toHaveBeenCalledTimes(2)

    // 4. 超大文件（> 5MB）：弹 error 且不破坏现有草稿
    await dispatchFile(createJsonFile('{}', 'huge.json', 5 * 1024 * 1024 + 1))

    expect(errorSpy).toHaveBeenCalledTimes(2)
    expect(errorSpy.mock.calls[1]?.[0]).toContain('5 MB')
    expect(store.draft.warehouseName).toBe(draftBeforeError)
    expect(importDraftSpy).toHaveBeenCalledTimes(2)
  })

  it('重复选择同一文件时清空 input.value 以支持再次触发导入', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    trackSpy(vi.spyOn(ElMessage, 'success').mockImplementation(() => ({ close: vi.fn() })))

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    const store = useLayoutStore()
    const importDraftSpy = vi.spyOn(store, 'importDraft')
    const fileInput = wrapper.get('input[data-testid="import-layout-input"]')
    const inputEl = fileInput.element as HTMLInputElement

    const assignedValues: string[] = []
    let currentValue = 'C:\\fakepath\\same-layout.json'
    Object.defineProperty(inputEl, 'value', {
      get: () => currentValue,
      set: (val: string) => {
        currentValue = val
        assignedValues.push(val)
      },
      configurable: true,
    })

    const draftJson = JSON.stringify(buildLayoutExportPayload(createStarterLayout({ warehouseName: '重复导入仓' }), 1))
    const sameFile = new File([draftJson], 'same-layout.json', { type: 'application/json' })
    Object.defineProperty(sameFile, 'text', {
      value: () => Promise.resolve(draftJson),
      configurable: true,
    })

    Object.defineProperty(inputEl, 'files', {
      value: [sameFile],
      configurable: true,
    })

    await fileInput.trigger('change')
    await flushPromises()

    expect(inputEl.value).toBe('')
    expect(assignedValues).toContain('')
    expect(importDraftSpy).toHaveBeenCalledTimes(1)

    // 模拟用户再次选择同名文件
    currentValue = 'C:\\fakepath\\same-layout.json'
    await fileInput.trigger('change')
    await flushPromises()

    expect(inputEl.value).toBe('')
    expect(importDraftSpy).toHaveBeenCalledTimes(2)
  })

  it('Viewer 与 Operator 只读角色下允许点击导出按钮但禁用导入按钮', async () => {
    for (const role of ['Viewer', 'Operator'] as const) {
      setActivePinia(createPinia())
      const auth = useAuthStore()
      auth.setSession({
        token: `jwt-${role.toLowerCase()}`,
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: { id: role, userName: role.toLowerCase(), displayName: role, isActive: true, roles: [role] },
      })

      const wrapper = mount(LayoutModelerView, {
        global: { plugins: [ElementPlus] },
      })
      await flushPromises()

      const exportBtn = wrapper.get('button[data-testid="export-layout-btn"]')
      const importBtn = wrapper.get('button[data-testid="import-layout-btn"]')

      expect(exportBtn.attributes('disabled')).toBeUndefined()
      expect(importBtn.attributes('disabled')).toBeDefined()

      wrapper.unmount()
    }
  })
})
