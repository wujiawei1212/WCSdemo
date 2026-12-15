import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessage } from 'element-plus'
import InventoryView from '@/views/InventoryView.vue'
import { useAuthStore } from '@/stores/auth'
import { formatDateTime } from '@/utils/formatters'
import * as inventoryApi from '@/api/inventory'
import * as locationsApi from '@/api/locations'
import * as itemsApi from '@/api/items'

vi.mock('@/api/inventory', () => ({
  listContainersApi: vi.fn(),
  listInventoryTransactionsApi: vi.fn(),
}))
vi.mock('@/api/locations', () => ({
  listLocationsApi: vi.fn(),
  enableLocationApi: vi.fn(),
  disableLocationApi: vi.fn(),
}))
vi.mock('@/api/items', () => ({
  listItemsApi: vi.fn(),
  createItemApi: vi.fn(),
  updateItemApi: vi.fn(),
}))

function setRoleSession(role: 'Operator' | 'Viewer' | 'Admin' = 'Operator') {
  const auth = useAuthStore()
  auth.setSession({
    token: `jwt-${role.toLowerCase()}`,
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: {
      id: role === 'Viewer' ? '3' : '2',
      userName: role.toLowerCase(),
      displayName: role === 'Viewer' ? '访客' : '操作员',
      isActive: true,
      roles: [role],
    },
  })
}

describe('InventoryView 库存、流水、库位与物料管理页', () => {
  const mountedWrappers: VueWrapper[] = []

  function mountView() {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', component: { template: '<div />' } },
        { path: '/business/inventory', component: InventoryView },
      ],
    })
    const wrapper = mount(InventoryView, {
      attachTo: document.body,
      global: { plugins: [ElementPlus, router] },
    })
    mountedWrappers.push(wrapper)
    return wrapper
  }

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    setRoleSession('Operator')

    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listInventoryTransactionsApi).mockResolvedValue([])
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([])
  })

  afterEach(() => {
    while (mountedWrappers.length > 0) {
      mountedWrappers.pop()?.unmount()
    }
    document.body.innerHTML = ''
    vi.restoreAllMocks()
  })

  it('展示容器与清障暂存信息，并支持库位禁用/启用及防重复点击', async () => {
    let resolveDisable!: (value: Awaited<ReturnType<typeof locationsApi.disableLocationApi>>) => void
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 1,
        barcode: 'CNT-STAGED-1',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 8,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 2,
        stagingBufferCode: 'BUF-L1-R3-C3',
        originalLocationId: 10,
        originalLocationCode: 'R1-C02-L1',
        stagedByTaskId: 88,
        stagedByTaskNo: 'TSK-OUT-088',
        batchNo: '20261208',
        inboundAt: '2026-12-08T08:30:00Z',
      },
    ])
    vi.mocked(inventoryApi.listInventoryTransactionsApi).mockResolvedValue([
      {
        id: 1,
        type: 'Clearance',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 8,
        containerId: 1,
        containerBarcode: 'CNT-STAGED-1',
        fromLocationId: 10,
        fromLocationCode: 'R1-C02-L1',
        toLocationId: null,
        toLocationCode: null,
        fromBufferId: null,
        fromBufferCode: null,
        toBufferId: 2,
        toBufferCode: 'BUF-L1-R3-C3',
        orderNo: 'MOV-88',
        occurredAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 10, code: 'R1-C02-L1', row: 1, column: 2, layer: 1, status: 'Free' },
      { id: 11, code: 'R1-C03-L1', row: 1, column: 3, layer: 1, status: 'Disabled' },
    ])
    vi.mocked(locationsApi.disableLocationApi).mockReturnValue(
      new Promise((resolve) => {
        resolveDisable = resolve
      }),
    )
    vi.mocked(locationsApi.enableLocationApi).mockResolvedValue({
      id: 11,
      code: 'R1-C03-L1',
      row: 1,
      column: 3,
      layer: 1,
      status: 'Free',
    })
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-01', name: '核心部件', specification: 'A1' },
    ])

    const wrapper = mountView()
    await flushPromises()

    // 容器与流水均返回真实编码时优先展示编码
    expect(wrapper.text()).toContain('CNT-STAGED-1')
    expect(wrapper.text()).toContain('清障暂存')
    expect(wrapper.text()).toContain('BUF-L1-R3-C3')
    expect(wrapper.text()).toContain('原库位 R1-C02-L1')
    expect(wrapper.text()).toContain('TSK-OUT-088')
    expect(wrapper.text()).not.toContain('缓冲位 #2')
    expect(wrapper.text()).not.toContain('原库位 #10')
    expect(wrapper.text()).not.toContain('#88')
    expect(wrapper.text()).toContain('批次')
    expect(wrapper.text()).toContain('入库时间')
    expect(wrapper.text()).toContain('20261208')
    expect(wrapper.text()).toContain(formatDateTime('2026-12-08T08:30:00Z'))

    const disableBtn = wrapper.get('[data-testid="disable-loc-10"]')
    await disableBtn.trigger('click')
    await disableBtn.trigger('click')
    await flushPromises()
    expect(locationsApi.disableLocationApi).toHaveBeenCalledTimes(1)
    expect(locationsApi.disableLocationApi).toHaveBeenCalledWith(10)

    resolveDisable({
      id: 10,
      code: 'R1-C02-L1',
      row: 1,
      column: 2,
      layer: 1,
      status: 'Disabled',
    })
    await flushPromises()

    await wrapper.get('[data-testid="enable-loc-11"]').trigger('click')
    await flushPromises()
    expect(locationsApi.enableLocationApi).toHaveBeenCalledWith(11)
  })

  it('快速切换容器流水抽屉时忽略过期异步响应', async () => {
    let resolveFirst!: (value: Awaited<ReturnType<typeof inventoryApi.listInventoryTransactionsApi>>) => void
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 1,
        barcode: 'CNT-001',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '物料A',
        quantity: 5,
        status: 'InStock',
        locationId: 10,
        locationCode: 'R1-C01-L1',
        row: 1,
        column: 1,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
        batchNo: '20261207',
        inboundAt: '2026-12-07T09:00:00Z',
      },
      {
        id: 2,
        barcode: 'CNT-002',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '物料A',
        quantity: 6,
        status: 'InStock',
        locationId: 11,
        locationCode: 'R1-C02-L1',
        row: 1,
        column: 2,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
        batchNo: '20261208',
        inboundAt: '2026-12-08T09:00:00Z',
      },
    ])

    vi.mocked(inventoryApi.listInventoryTransactionsApi)
      .mockResolvedValueOnce([]) // 初始 loadAll
      .mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            resolveFirst = resolve
          }),
      )
      .mockResolvedValueOnce([
        {
          id: 202,
          type: 'Move',
          itemId: 1,
          sku: 'SKU-01',
          itemName: '物料A',
          quantity: 6,
          containerId: 2,
          containerBarcode: 'CNT-002',
          fromLocationId: 11,
          fromLocationCode: 'R1-C02-L1',
          toLocationId: 12,
          toLocationCode: 'R1-C09-L2',
          fromBufferId: null,
          toBufferId: null,
          orderNo: 'MOV-2',
          occurredAt: '2026-11-30T11:00:00Z',
        },
      ])

    const wrapper = mountView()
    await flushPromises()

    await wrapper.get('[data-testid="container-tx-1"]').trigger('click')
    await wrapper.get('[data-testid="container-tx-2"]').trigger('click')
    await flushPromises()

    expect(document.body.textContent).toContain('容器流水：CNT-002')
    expect(document.body.textContent).toContain('R1-C09-L2')

    // 旧请求延迟返回，不应覆盖当前抽屉数据
    resolveFirst([
      {
        id: 101,
        type: 'Inbound',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '物料A',
        quantity: 5,
        containerId: 1,
        containerBarcode: 'CNT-001',
        fromLocationId: null,
        fromLocationCode: null,
        toLocationId: 10,
        toLocationCode: 'R1-C99-L1',
        fromBufferId: null,
        toBufferId: null,
        orderNo: 'IN-1',
        occurredAt: '2026-11-30T10:00:00Z',
      },
    ])
    await flushPromises()

    expect(document.body.textContent).toContain('容器流水：CNT-002')
    expect(document.body.textContent).toContain('R1-C09-L2')
    expect(document.body.textContent).not.toContain('R1-C99-L1')
  })

  it('支持新增和编辑物料，并在保存中防止重复提交', async () => {
    let resolveCreate!: (value: Awaited<ReturnType<typeof itemsApi.createItemApi>>) => void
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-01', name: '旧名称', specification: '旧规格' },
    ])
    vi.mocked(itemsApi.createItemApi).mockReturnValue(
      new Promise((resolve) => {
        resolveCreate = resolve
      }),
    )
    vi.mocked(itemsApi.updateItemApi).mockResolvedValue({
      id: 1,
      sku: 'SKU-01',
      name: '新名称',
      specification: null,
    })

    const wrapper = mountView()
    await flushPromises()

    // 新增物料
    await wrapper.get('[data-testid="create-item-btn"]').trigger('click')
    await flushPromises()

    const inputs = document.body.querySelectorAll<HTMLInputElement>('.el-dialog input')
    expect(inputs.length).toBeGreaterThanOrEqual(3)
    inputs[0].value = ' SKU-NEW '
    inputs[0].dispatchEvent(new Event('input'))
    inputs[1].value = ' 新物料 '
    inputs[1].dispatchEvent(new Event('input'))
    inputs[2].value = ' 40x30 '
    inputs[2].dispatchEvent(new Event('input'))
    await flushPromises()

    const saveBtn = document.body.querySelector<HTMLButtonElement>('[data-testid="save-item-btn"]')!
    saveBtn.click()
    saveBtn.click()
    await flushPromises()

    expect(itemsApi.createItemApi).toHaveBeenCalledTimes(1)
    expect(itemsApi.createItemApi).toHaveBeenCalledWith({
      sku: 'SKU-NEW',
      name: '新物料',
      specification: '40x30',
    })

    resolveCreate({ id: 2, sku: 'SKU-NEW', name: '新物料', specification: '40x30' })
    await flushPromises()

    // 编辑物料
    await wrapper.get('[data-testid="edit-item-1"]').trigger('click')
    await flushPromises()

    const editInputs = document.body.querySelectorAll<HTMLInputElement>('.el-dialog input')
    expect(editInputs[0].disabled).toBe(true)
    editInputs[1].value = '新名称'
    editInputs[1].dispatchEvent(new Event('input'))
    editInputs[2].value = ''
    editInputs[2].dispatchEvent(new Event('input'))
    await flushPromises()

    document.body.querySelector<HTMLButtonElement>('[data-testid="save-item-btn"]')!.click()
    await flushPromises()

    expect(itemsApi.updateItemApi).toHaveBeenCalledWith(1, {
      name: '新名称',
      specification: null,
    })
  })

  it('子工具栏直接刷新失败时显示友好错误提示', async () => {
    const errorSpy = vi.spyOn(ElMessage, 'error').mockImplementation(() => ({ close: vi.fn() }) as never)
    const wrapper = mountView()
    await flushPromises()

    vi.mocked(inventoryApi.listContainersApi).mockRejectedValueOnce(new Error('容器查询异常'))
    await wrapper.get('[data-testid="query-containers-btn"]').trigger('click')
    await flushPromises()
    expect(errorSpy).toHaveBeenCalledWith('容器查询异常')

    vi.mocked(inventoryApi.listInventoryTransactionsApi).mockRejectedValueOnce(new Error('流水查询异常'))
    await wrapper.get('[data-testid="refresh-transactions-btn"]').trigger('click')
    await flushPromises()
    expect(errorSpy).toHaveBeenCalledWith('流水查询异常')

    vi.mocked(locationsApi.listLocationsApi).mockRejectedValueOnce(new Error('库位查询异常'))
    await wrapper.get('[data-testid="refresh-locations-btn"]').trigger('click')
    await flushPromises()
    expect(errorSpy).toHaveBeenCalledWith('库位查询异常')

    vi.mocked(itemsApi.listItemsApi).mockRejectedValueOnce(new Error('物料查询异常'))
    await wrapper.get('[data-testid="refresh-items-btn"]').trigger('click')
    await flushPromises()
    expect(errorSpy).toHaveBeenCalledWith('物料查询异常')
  })

  it('Viewer 角色隐藏库位启禁用与物料维护操作按钮', async () => {
    setRoleSession('Viewer')
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 10, code: 'R1-C02-L1', row: 1, column: 2, layer: 1, status: 'Free' },
    ])
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-01', name: '核心部件', specification: 'A1' },
    ])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-testid="disable-loc-10"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="create-item-btn"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="edit-item-1"]').exists()).toBe(false)
  })

  it('支持按入库批次（年月日）筛选并向 listContainersApi 透传 batchNo', async () => {
    const wrapper = mountView()
    await flushPromises()

    const batchInput = wrapper.find('input[placeholder="按入库批次(年月日)"]')
    expect(batchInput.exists()).toBe(true)
    await batchInput.setValue('2026-12-08')
    await batchInput.trigger('change')
    await batchInput.trigger('keydown', { key: 'Enter' })
    await flushPromises()

    vi.mocked(inventoryApi.listContainersApi).mockClear()
    await wrapper.get('[data-testid="query-containers-btn"]').trigger('click')
    await flushPromises()

    expect(inventoryApi.listContainersApi).toHaveBeenCalledWith({
      sku: null,
      status: null,
      batchNo: '20261208',
    })
  })

  it('缺少真实编码字段时安全回退展示占位 ID 而不崩溃', async () => {
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 9,
        barcode: 'CNT-FALLBACK-1',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 2,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 3,
        originalLocationId: 15,
        stagedByTaskId: 99,
        batchNo: '20261209',
        inboundAt: '2026-12-09T08:30:00Z',
      },
    ])
    vi.mocked(inventoryApi.listInventoryTransactionsApi).mockResolvedValue([
      {
        id: 9,
        type: 'Restore',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 2,
        containerId: 9,
        containerBarcode: 'CNT-FALLBACK-1',
        fromLocationId: null,
        fromLocationCode: null,
        toLocationId: 15,
        toLocationCode: null,
        fromBufferId: 3,
        toBufferId: 4,
        orderNo: 'MOV-99',
        occurredAt: '2026-12-09T09:00:00Z',
      },
    ])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('CNT-FALLBACK-1')
    expect(wrapper.text()).toContain('缓冲位 #3（原库位 #15）')
    expect(wrapper.text()).toContain('#99')
    expect(wrapper.text()).toContain('缓冲位 #3')
    expect(wrapper.text()).toContain('缓冲位 #4')
  })
})
