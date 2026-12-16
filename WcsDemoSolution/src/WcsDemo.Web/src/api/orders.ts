import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  CreateInboundOrderRequest,
  CreateMoveOrderRequest,
  CreateOutboundOrderRequest,
  InboundOrderDto,
  InboundOrderStatus,
  MoveOrderDto,
  MoveOrderStatus,
  OutboundOrderDto,
  OutboundOrderStatus,
} from '@/types/wms'

/** 查询入库单列表（可按状态筛选） */
export function listInboundOrdersApi(status?: InboundOrderStatus | null): Promise<InboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<InboundOrderDto[]>>('/v1/inbound-orders', { params }))
}

/** 创建入库单 */
export function createInboundOrderApi(payload: CreateInboundOrderRequest): Promise<InboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<InboundOrderDto>>('/v1/inbound-orders', payload))
}

/** 根据单号查询入库单详情 */
export function getInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

/** 触发入库单收货并下发 WCS 入库搬运任务 */
export function receiveInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/receive`),
  )
}

/** 取消尚未完成收货的入库单 */
export function cancelInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

/** 查询出库单列表（可按状态筛选） */
export function listOutboundOrdersApi(status?: OutboundOrderStatus | null): Promise<OutboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<OutboundOrderDto[]>>('/v1/outbound-orders', { params }))
}

/** 创建出库单 */
export function createOutboundOrderApi(payload: CreateOutboundOrderRequest): Promise<OutboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<OutboundOrderDto>>('/v1/outbound-orders', payload))
}

/** 根据单号查询出库单详情 */
export function getOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

/** 为出库单按 FIFO 分配在库容器并预留库位 */
export function allocateOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(
      `/v1/outbound-orders/${encodeURIComponent(orderNo)}/allocate`,
    ),
  )
}

/** 执行出库拣货并下发 WCS 出库搬运任务（含浅位阻挡自动清障） */
export function pickOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/pick`),
  )
}

/** 取消出库单并释放已分配预留 */
export function cancelOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

/** 查询移库单列表（可按状态筛选） */
export function listMoveOrdersApi(status?: MoveOrderStatus | null): Promise<MoveOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<MoveOrderDto[]>>('/v1/move-orders', { params }))
}

/** 创建移库单并立即触发容器移库调度 */
export function createMoveOrderApi(payload: CreateMoveOrderRequest): Promise<MoveOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<MoveOrderDto>>('/v1/move-orders', payload))
}

/** 根据单号查询移库单详情 */
export function getMoveOrderApi(orderNo: string): Promise<MoveOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<MoveOrderDto>>(`/v1/move-orders/${encodeURIComponent(orderNo)}`),
  )
}
