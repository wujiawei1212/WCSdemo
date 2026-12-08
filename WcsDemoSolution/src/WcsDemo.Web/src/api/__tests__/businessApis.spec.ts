import { describe, it, expect, vi, beforeEach } from 'vitest'
import { httpClient } from '@/api/http'
import { listItemsApi, createItemApi, updateItemApi } from '@/api/items'
import { listLocationsApi, enableLocationApi, disableLocationApi } from '@/api/locations'
import {
  getContainerByIdApi,
  listContainersApi,
  listInventoryTransactionsApi,
} from '@/api/inventory'
import {
  listInboundOrdersApi,
  createInboundOrderApi,
  getInboundOrderApi,
  receiveInboundOrderApi,
  cancelInboundOrderApi,
  listOutboundOrdersApi,
  createOutboundOrderApi,
  getOutboundOrderApi,
  allocateOutboundOrderApi,
  pickOutboundOrderApi,
  cancelOutboundOrderApi,
  listMoveOrdersApi,
  createMoveOrderApi,
  getMoveOrderApi,
} from '@/api/orders'

describe('WMS 业务 API 客户端', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  it('物料与库位接口使用正确路径与参数', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, sku: 'SKU-1', name: '电机', specification: null }, message: null },
    })
    const putSpy = vi.spyOn(httpClient, 'put').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, sku: 'SKU-1', name: '伺服电机', specification: '24V' }, message: null },
    })

    await listItemsApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/items')

    await createItemApi({ sku: 'SKU-1', name: '电机' })
    expect(postSpy).toHaveBeenCalledWith('/v1/items', { sku: 'SKU-1', name: '电机' })

    await updateItemApi(1, { name: '伺服电机', specification: '24V' })
    expect(putSpy).toHaveBeenCalledWith('/v1/items/1', { name: '伺服电机', specification: '24V' })

    await listLocationsApi({ status: 'Free', layer: 2 })
    expect(getSpy).toHaveBeenCalledWith('/v1/locations', { params: { status: 'Free', layer: 2 } })

    await enableLocationApi(7)
    expect(postSpy).toHaveBeenCalledWith('/v1/locations/7/enable')

    await disableLocationApi(7)
    expect(postSpy).toHaveBeenCalledWith('/v1/locations/7/disable')
  })

  it('库存与单据流转接口正确拼装路由与查询参数', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, orderNo: 'IN-001', status: 'Created', createdAt: '', lines: [] }, message: null },
    })

    await listContainersApi({ sku: 'SKU-1', status: 'Staged' })
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/containers', {
      params: { sku: 'SKU-1', status: 'Staged' },
    })

    await listContainersApi({ sku: 'SKU-1', batchNo: '20261208' })
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/containers', {
      params: { sku: 'SKU-1', batchNo: '20261208' },
    })

    await getContainerByIdApi(9)
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/containers/9')

    await listInventoryTransactionsApi({ containerId: 9, take: 200 })
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/transactions', {
      params: { containerId: 9, take: 200 },
    })

    await listInboundOrdersApi('Receiving')
    expect(getSpy).toHaveBeenCalledWith('/v1/inbound-orders', { params: { status: 'Receiving' } })

    await createInboundOrderApi({ lines: [{ itemId: 1, quantity: 10 }] })
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders', { lines: [{ itemId: 1, quantity: 10 }] })

    await getInboundOrderApi('IN-001')
    expect(getSpy).toHaveBeenCalledWith('/v1/inbound-orders/IN-001')

    await receiveInboundOrderApi('IN-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders/IN-001/receive')

    await cancelInboundOrderApi('IN-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders/IN-001/cancel')

    await listOutboundOrdersApi('Allocated')
    expect(getSpy).toHaveBeenCalledWith('/v1/outbound-orders', { params: { status: 'Allocated' } })

    await createOutboundOrderApi({ lines: [{ itemId: 1, quantity: 2 }] })
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders', { lines: [{ itemId: 1, quantity: 2 }] })

    await getOutboundOrderApi('OUT-001')
    expect(getSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001')

    await allocateOutboundOrderApi('OUT-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001/allocate')

    await pickOutboundOrderApi('OUT-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001/pick')

    await cancelOutboundOrderApi('OUT-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001/cancel')

    await listMoveOrdersApi('Executing')
    expect(getSpy).toHaveBeenCalledWith('/v1/move-orders', { params: { status: 'Executing' } })

    await createMoveOrderApi({ containerId: 3, targetLocationId: 12 })
    expect(postSpy).toHaveBeenCalledWith('/v1/move-orders', { containerId: 3, targetLocationId: 12 })

    await getMoveOrderApi('MV-001')
    expect(getSpy).toHaveBeenCalledWith('/v1/move-orders/MV-001')
  })
})
