import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessageBox } from 'element-plus'
import TasksView from '@/views/TasksView.vue'
import TaskDetailDrawer from '@/components/tasks/TaskDetailDrawer.vue'
import { useAuthStore } from '@/stores/auth'
import * as tasksApi from '@/api/tasks'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'

const unsubscribeSpy = vi.fn()
const connectMock = vi.fn().mockResolvedValue(undefined)
const onMock = vi.fn(() => unsubscribeSpy)

vi.mock('@/api/tasks', () => ({
  listTasksApi: vi.fn(),
  listTaskStepsApi: vi.fn(),
  listTaskEventsApi: vi.fn(),
  requeueTaskApi: vi.fn(),
  confirmTaskPickupApi: vi.fn(),
}))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: connectMock,
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: onMock,
  }),
}))

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/operations/tasks', name: 'Tasks', component: TasksView }],
  })
}

function setRoleSession(role: 'Operator' | 'Viewer' | 'Admin') {
  const auth = useAuthStore()
  auth.setSession({
    token: `jwt-${role.toLowerCase()}`,
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '2', userName: role.toLowerCase(), displayName: role, isActive: true, roles: [role] },
  })
}

describe('TasksView 任务中心与清障恢复时间线', () => {
  const mountedWrappers: VueWrapper[] = []

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    connectMock.mockResolvedValue(undefined)
  })

  afterEach(() => {
    while (mountedWrappers.length > 0) {
      mountedWrappers.pop()?.unmount()
    }
    document.body.innerHTML = ''
  })

  it('展示父任务与清障/恢复时间线，并支持失败任务重新下发', async () => {
    setRoleSession('Operator')

    const parentTask: TransferTaskDto = {
      id: 100,
      taskNo: 'TSK-100',
      type: 'Outbound',
      priority: 10,
      status: 'Failed',
      sourceCode: 'R1-C04-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-001',
      parentTaskId: null,
      rerouteCount: 1,
      waitingForClearance: false,
      errorCode: 'DEVICE_FAULT',
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: '2026-11-30T10:01:00Z',
      finishedAt: '2026-11-30T10:02:00Z',
    }
    const clearanceTask: TransferTaskDto = {
      id: 101,
      taskNo: 'TSK-101',
      type: 'Clearance',
      priority: 20,
      status: 'Completed',
      sourceCode: 'R1-C03-L1',
      targetCode: 'BUF-L1-01',
      orderNo: 'MOV-101',
      parentTaskId: 100,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:00:05Z',
      startedAt: '2026-11-30T10:00:10Z',
      finishedAt: '2026-11-30T10:00:40Z',
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([parentTask, clearanceTask])
    vi.mocked(tasksApi.listTaskStepsApi).mockResolvedValue([
      {
        id: 1,
        transferTaskId: 100,
        deviceId: 'SHUTTLE-01',
        command: 'MoveTo',
        argsJson: '{"row":1,"column":4}',
        segmentIndex: 1,
        resourceKey: 'Cell(1,1,4)',
        fromRow: 1,
        fromColumn: 3,
        fromLayer: 1,
        toRow: 1,
        toColumn: 4,
        toLayer: 1,
        status: 'Failed',
        errorCode: 'DEVICE_FAULT',
        createdAt: '2026-11-30T10:01:00Z',
        startedAt: '2026-11-30T10:01:00Z',
        finishedAt: '2026-11-30T10:02:00Z',
      },
    ])
    vi.mocked(tasksApi.listTaskEventsApi).mockImplementation(async (taskId) => {
      if (taskId === 100) {
        return [
          {
            id: 10,
            transferTaskId: 100,
            type: 'Clearance',
            detail: '生成清障子任务 TSK-101',
            occurredAt: '2026-11-30T10:00:05Z',
          },
        ]
      }
      return [
        {
          id: 11,
          transferTaskId: 101,
          type: 'Clearance',
          detail: '阻挡货已移入缓冲位 BUF-L1-01',
          occurredAt: '2026-11-30T10:00:40Z',
        },
      ]
    })
    vi.mocked(tasksApi.requeueTaskApi).mockResolvedValue({ ...parentTask, status: 'Queued', errorCode: null })
    vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)

    const router = createTestRouter()
    await router.push('/operations/tasks')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-100')
    expect(wrapper.text()).toContain('DEVICE_FAULT')

    // 打开详情与清障时间线抽屉
    await wrapper.get('[data-testid="detail-task-100"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('生成清障子任务 TSK-101')
    expect(document.body.textContent).toContain('阻挡货已移入缓冲位 BUF-L1-01')

    // 支持父子任务快速切换
    const childBtn = document.body.querySelector('[data-testid="select-child-task-101"]') as HTMLButtonElement
    expect(childBtn).toBeTruthy()
    childBtn.click()
    await flushPromises()
    expect(document.body.textContent).toContain('任务详情：TSK-101')

    const parentBtn = document.body.querySelector('[data-testid="select-parent-task"]') as HTMLButtonElement
    expect(parentBtn).toBeTruthy()
    parentBtn.click()
    await flushPromises()
    expect(document.body.textContent).toContain('任务详情：TSK-100')

    // 触发失败重发
    await wrapper.get('[data-testid="requeue-task-100"]').trigger('click')
    await flushPromises()
    expect(tasksApi.requeueTaskApi).toHaveBeenCalledWith(100)

    wrapper.unmount()
    expect(unsubscribeSpy).toHaveBeenCalledTimes(4)
  })

  it('Viewer 角色不可重新下发，且支持 ?taskNo= 路由预过滤', async () => {
    setRoleSession('Viewer')

    const failedTask: TransferTaskDto = {
      id: 210,
      taskNo: 'TSK-210',
      type: 'Outbound',
      priority: 10,
      status: 'Failed',
      sourceCode: 'R1-C05-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-210',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: 'DEVICE_FAULT',
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: null,
      finishedAt: '2026-11-30T10:01:00Z',
    }
    const otherTask: TransferTaskDto = {
      ...failedTask,
      id: 211,
      taskNo: 'TSK-211',
      orderNo: 'OUT-211',
    }
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([failedTask, otherTask])

    const router = createTestRouter()
    await router.push('/operations/tasks?taskNo=TSK-210')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-210')
    expect(wrapper.text()).not.toContain('TSK-211')
    expect(wrapper.find('[data-testid="requeue-task-210"]').exists()).toBe(false)
  })

  it('支持路由 ?orderNo= 预过滤且禁止重发 ORDER_CANCELLED 或无权限操作', async () => {
    setRoleSession('Operator')

    const cancelledTask: TransferTaskDto = {
      id: 201,
      taskNo: 'TSK-201',
      type: 'Outbound',
      priority: 10,
      status: 'Failed',
      sourceCode: 'R1-C01-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-201',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: 'ORDER_CANCELLED',
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: null,
      finishedAt: '2026-11-30T10:01:00Z',
    }
    const otherTask: TransferTaskDto = {
      id: 202,
      taskNo: 'TSK-202',
      type: 'Inbound',
      priority: 10,
      status: 'Failed',
      sourceCode: 'CONVEYOR-01',
      targetCode: 'R1-C02-L1',
      orderNo: 'IN-202',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: 'DEVICE_FAULT',
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: null,
      finishedAt: '2026-11-30T10:01:00Z',
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([cancelledTask, otherTask])

    const router = createTestRouter()
    await router.push('/operations/tasks?orderNo=OUT-201')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-201')
    expect(wrapper.text()).not.toContain('TSK-202')
    expect(wrapper.find('[data-testid="requeue-task-201"]').exists()).toBe(false)
  })

  it('在 listTasksApi 完成前卸载不会注册 SignalR 监听或建立连接', async () => {
    setRoleSession('Operator')

    let resolveTasks!: (value: TransferTaskDto[]) => void
    vi.mocked(tasksApi.listTasksApi).mockReturnValue(
      new Promise((resolve) => {
        resolveTasks = resolve
      }),
    )

    const router = createTestRouter()
    await router.push('/operations/tasks')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)

    wrapper.unmount()
    resolveTasks([])
    await flushPromises()

    expect(onMock).not.toHaveBeenCalled()
    expect(connectMock).not.toHaveBeenCalled()
  })

  it('在 loadTasks 期间遭遇 401 登出后跳过 SignalR 订阅与连接', async () => {
    setRoleSession('Operator')

    let resolveTasks!: (value: TransferTaskDto[]) => void
    vi.mocked(tasksApi.listTasksApi).mockReturnValue(
      new Promise((resolve) => {
        resolveTasks = resolve
      }),
    )

    const router = createTestRouter()
    await router.push('/operations/tasks')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)

    useAuthStore().logout()
    resolveTasks([])
    await flushPromises()

    expect(onMock).not.toHaveBeenCalled()
    expect(connectMock).not.toHaveBeenCalled()
  })

  it('TaskDetailDrawer 快速切换任务时丢弃过期的异步响应', async () => {
    const taskA: TransferTaskDto = {
      id: 301,
      taskNo: 'TSK-301',
      type: 'Outbound',
      priority: 10,
      status: 'Executing',
      sourceCode: 'R1-C01-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-301',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: true,
      errorCode: null,
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: '2026-11-30T10:00:05Z',
      finishedAt: null,
    }
    const taskB: TransferTaskDto = {
      id: 302,
      taskNo: 'TSK-302',
      type: 'Clearance',
      priority: 20,
      status: 'Completed',
      sourceCode: 'R1-C02-L1',
      targetCode: 'BUF-L1-01',
      orderNo: 'MOV-302',
      parentTaskId: 301,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:00:10Z',
      startedAt: '2026-11-30T10:00:15Z',
      finishedAt: '2026-11-30T10:00:40Z',
    }

    let resolveStepsA!: (val: TaskStepDto[]) => void
    let resolveEventsA!: (val: TaskEventDto[]) => void
    vi.mocked(tasksApi.listTaskStepsApi).mockImplementation((taskId) => {
      if (taskId === 301) {
        return new Promise((resolve) => {
          resolveStepsA = resolve
        })
      }
      return Promise.resolve([
        {
          id: 2,
          transferTaskId: 302,
          deviceId: 'SHUTTLE-02',
          command: 'PickUp',
          argsJson: '{}',
          segmentIndex: 1,
          resourceKey: 'Buffer(1,1,2)',
          fromRow: 1,
          fromColumn: 2,
          fromLayer: 1,
          toRow: 1,
          toColumn: 2,
          toLayer: 1,
          status: 'Completed',
          errorCode: null,
          createdAt: '2026-11-30T10:00:15Z',
          startedAt: '2026-11-30T10:00:15Z',
          finishedAt: '2026-11-30T10:00:25Z',
        },
      ])
    })
    vi.mocked(tasksApi.listTaskEventsApi).mockImplementation((taskId) => {
      if (taskId === 301) {
        return new Promise((resolve) => {
          resolveEventsA = resolve
        })
      }
      return Promise.resolve([
        {
          id: 22,
          transferTaskId: 302,
          type: 'Clearance',
          detail: '子任务 B 最新事件',
          occurredAt: '2026-11-30T10:00:30Z',
        },
      ])
    })

    const wrapper = mount(TaskDetailDrawer, {
      props: {
        modelValue: true,
        task: taskA,
        allTasks: [taskA, taskB],
      },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)

    // 快速切换到任务 B，此时任务 A 的请求尚未完成
    await wrapper.setProps({ task: taskB })
    await flushPromises()

    expect(document.body.textContent).toContain('子任务 B 最新事件')
    expect(document.body.textContent).toContain('SHUTTLE-02')

    // 任务 A 过期响应返回，不应覆盖任务 B 的步骤与时间线
    resolveStepsA([
      {
        id: 1,
        transferTaskId: 301,
        deviceId: 'STALE-SHUTTLE-A',
        command: 'MoveTo',
        argsJson: '{}',
        segmentIndex: 1,
        resourceKey: 'Cell(1,1,1)',
        fromRow: 1,
        fromColumn: 1,
        fromLayer: 1,
        toRow: 1,
        toColumn: 1,
        toLayer: 1,
        status: 'Running',
        errorCode: null,
        createdAt: '2026-11-30T10:00:05Z',
        startedAt: '2026-11-30T10:00:05Z',
        finishedAt: null,
      },
    ])
    resolveEventsA([
      {
        id: 21,
        transferTaskId: 301,
        type: 'Fault',
        detail: '过期任务 A 事件',
        occurredAt: '2026-11-30T10:00:08Z',
      },
    ])
    await flushPromises()

    expect(document.body.textContent).toContain('子任务 B 最新事件')
    expect(document.body.textContent).toContain('SHUTTLE-02')
    expect(document.body.textContent).not.toContain('过期任务 A 事件')
    expect(document.body.textContent).not.toContain('STALE-SHUTTLE-A')
  })

  it('WaitingPickup 出库任务高亮展示目标输送线并支持操作员确认搬离', async () => {
    setRoleSession('Operator')

    const waitingTask: TransferTaskDto = {
      id: 401,
      taskNo: 'TSK-401',
      type: 'Outbound',
      priority: 10,
      status: 'WaitingPickup',
      sourceCode: 'R1-C04-L1',
      targetCode: 'CONVEYOR-02',
      orderNo: 'OUT-401',
      parentTaskId: null,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: '2026-11-30T10:00:05Z',
      finishedAt: null,
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([waitingTask])
    vi.mocked(tasksApi.confirmTaskPickupApi).mockResolvedValue({
      ...waitingTask,
      status: 'Completed',
      finishedAt: '2026-11-30T10:01:00Z',
    })

    const router = createTestRouter()
    await router.push('/operations/tasks')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('待确认搬离')
    expect(wrapper.find('.task-conveyor-tag').text()).toContain('CONVEYOR-02')

    const confirmBtn = wrapper.get('[data-testid="confirm-pickup-task-401"]')
    await confirmBtn.trigger('click')
    await flushPromises()

    expect(tasksApi.confirmTaskPickupApi).toHaveBeenCalledWith(401)
  })

  it('任务中心父任务列与详情抽屉展示真实父任务号，并支持按父任务号过滤', async () => {
    setRoleSession('Operator')

    const clearanceOnly: TransferTaskDto = {
      id: 502,
      taskNo: 'TSK-CLR-502',
      type: 'Clearance',
      priority: 80,
      status: 'Completed',
      sourceCode: 'R2-C01-L01',
      targetCode: 'BUF-L1-R3-C3',
      orderNo: 'CLR-502',
      parentTaskId: 501,
      parentTaskNo: 'TSK-OUT-501',
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-12-15T10:00:00Z',
      startedAt: '2026-12-15T10:00:05Z',
      finishedAt: '2026-12-15T10:00:30Z',
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([clearanceOnly])
    vi.mocked(tasksApi.listTaskStepsApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTaskEventsApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/operations/tasks?taskNo=TSK-OUT-501')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-CLR-502')
    expect(wrapper.text()).toContain('TSK-OUT-501')
    expect(wrapper.text()).not.toContain('#501')

    await wrapper.get('[data-testid="detail-task-502"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('TSK-OUT-501')
    expect(document.body.textContent).not.toContain('#501')
  })
})
