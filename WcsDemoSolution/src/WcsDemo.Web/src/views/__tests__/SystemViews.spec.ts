import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import UsersView from '@/views/UsersView.vue'
import RolesView from '@/views/RolesView.vue'
import OperationLogsView from '@/views/OperationLogsView.vue'
import { useAuthStore } from '@/stores/auth'
import * as systemApi from '@/api/system'
import type { UserSummaryDto } from '@/types/system'

vi.mock('@/api/system', () => ({
  listUsersApi: vi.fn(),
  createUserApi: vi.fn(),
  updateUserApi: vi.fn(),
  updateUserRolesApi: vi.fn(),
  resetUserPasswordApi: vi.fn(),
  listRolesApi: vi.fn(),
  listOperationLogsApi: vi.fn(),
}))

describe('系统管理页面（用户 / 角色 / 操作日志）', () => {
  const mountedWrappers: VueWrapper[] = []

  function trackWrapper<T extends VueWrapper>(wrapper: T): T {
    mountedWrappers.push(wrapper)
    return wrapper
  }

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()

    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: 'u-admin', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    vi.mocked(systemApi.listUsersApi).mockResolvedValue([
      {
        id: 'u-admin',
        userName: 'admin',
        displayName: '系统管理员',
        isActive: true,
        createdAt: '2026-11-23T08:00:00Z',
        roles: ['Admin'],
      },
      {
        id: 'u-op',
        userName: 'op1',
        displayName: '一号操作员',
        isActive: true,
        createdAt: '2026-11-30T09:00:00Z',
        roles: ['Operator'],
      },
    ])
    vi.mocked(systemApi.listRolesApi).mockResolvedValue([
      { id: 'r-1', name: 'Admin' },
      { id: 'r-2', name: 'Operator' },
      { id: 'r-3', name: 'Viewer' },
    ])
    vi.mocked(systemApi.listOperationLogsApi).mockResolvedValue([
      {
        id: 1,
        category: 'Layout',
        message: '发布布局版本 v1',
        userName: 'admin',
        occurredAt: '2026-11-30T10:00:00Z',
      },
      {
        id: 2,
        category: 'DeviceControl',
        message: '向设备 SHUTTLE-01 发送清故障指令',
        userName: 'op1',
        occurredAt: '2026-11-30T10:05:00Z',
      },
    ])
  })

  afterEach(() => {
    while (mountedWrappers.length > 0) {
      mountedWrappers.pop()?.unmount()
    }
    document.body.innerHTML = ''
  })

  it('UsersView 加载用户列表并展示角色与状态', async () => {
    const wrapper = trackWrapper(
      mount(UsersView, {
        global: { plugins: [ElementPlus] },
      }),
    )
    await flushPromises()
    expect(wrapper.text()).toContain('admin')
    expect(wrapper.text()).toContain('一号操作员')
    expect(wrapper.text()).toContain('Operator')
  })

  it('UsersView 新增用户弹窗防重复提交并调用 createUserApi', async () => {
    let resolveCreate!: (value: UserSummaryDto) => void
    vi.mocked(systemApi.createUserApi).mockImplementation(
      () =>
        new Promise((resolve) => {
          resolveCreate = resolve
        }),
    )

    const wrapper = trackWrapper(
      mount(UsersView, {
        attachTo: document.body,
        global: { plugins: [ElementPlus] },
      }),
    )
    await flushPromises()

    await wrapper.get('[data-testid="open-create-user"]').trigger('click')
    await flushPromises()

    const userNameInput = document.body.querySelector<HTMLInputElement>('input[data-testid="create-username"]')
    const displayNameInput = document.body.querySelector<HTMLInputElement>('input[data-testid="create-displayname"]')
    const passwordInput = document.body.querySelector<HTMLInputElement>('input[data-testid="create-password"]')
    expect(userNameInput).not.toBeNull()
    expect(displayNameInput).not.toBeNull()
    expect(passwordInput).not.toBeNull()

    userNameInput!.value = 'op2'
    userNameInput!.dispatchEvent(new Event('input'))
    displayNameInput!.value = '二号操作员'
    displayNameInput!.dispatchEvent(new Event('input'))
    passwordInput!.value = 'Pass@123'
    passwordInput!.dispatchEvent(new Event('input'))
    await flushPromises()

    const submitBtn = document.body.querySelector<HTMLButtonElement>('[data-testid="submit-create-user"]')
    expect(submitBtn).not.toBeNull()
    submitBtn!.click()
    submitBtn!.click()
    await flushPromises()

    expect(systemApi.createUserApi).toHaveBeenCalledTimes(1)
    expect(systemApi.createUserApi).toHaveBeenCalledWith({
      userName: 'op2',
      displayName: '二号操作员',
      password: 'Pass@123',
      email: null,
      roles: ['Operator'],
    })

    resolveCreate({
      id: 'u-op2',
      userName: 'op2',
      displayName: '二号操作员',
      isActive: true,
      createdAt: '2026-11-30T11:00:00Z',
      roles: ['Operator'],
    })
    await flushPromises()
  })

  it('RolesView 展示角色人数统计与 RBAC 权限矩阵', async () => {
    const wrapper = trackWrapper(
      mount(RolesView, {
        global: { plugins: [ElementPlus] },
      }),
    )
    await flushPromises()
    expect(wrapper.text()).toContain('Admin')
    expect(wrapper.text()).toContain('Operator')
    expect(wrapper.text()).toContain('Viewer')
    expect(wrapper.text()).toContain('1 名用户')
    expect(wrapper.text()).toContain('0 名用户')
    expect(wrapper.text()).toContain('发布 / 回滚仓库布局')
  })

  it('OperationLogsView 展示操作日志并支持关键词过滤', async () => {
    const wrapper = trackWrapper(
      mount(OperationLogsView, {
        global: { plugins: [ElementPlus] },
      }),
    )
    await flushPromises()
    expect(wrapper.text()).toContain('发布布局版本 v1')
    expect(wrapper.text()).toContain('DeviceControl')

    await wrapper.get('input[data-testid="log-keyword-input"]').setValue('SHUTTLE-01')
    await flushPromises()
    expect(wrapper.text()).toContain('向设备 SHUTTLE-01 发送清故障指令')
    expect(wrapper.text()).not.toContain('发布布局版本 v1')
  })
})
