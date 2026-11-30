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

export function listInboundOrdersApi(status?: InboundOrderStatus | null): Promise<InboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<InboundOrderDto[]>>('/v1/inbound-orders', { params }))
}

export function createInboundOrderApi(payload: CreateInboundOrderRequest): Promise<InboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<InboundOrderDto>>('/v1/inbound-orders', payload))
}

export function getInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

export function receiveInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/receive`),
  )
}

export function cancelInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

export function listOutboundOrdersApi(status?: OutboundOrderStatus | null): Promise<OutboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<OutboundOrderDto[]>>('/v1/outbound-orders', { params }))
}

export function createOutboundOrderApi(payload: CreateOutboundOrderRequest): Promise<OutboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<OutboundOrderDto>>('/v1/outbound-orders', payload))
}

export function getOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

export function allocateOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(
      `/v1/outbound-orders/${encodeURIComponent(orderNo)}/allocate`,
    ),
  )
}

export function pickOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/pick`),
  )
}

export function cancelOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

export function listMoveOrdersApi(status?: MoveOrderStatus | null): Promise<MoveOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<MoveOrderDto[]>>('/v1/move-orders', { params }))
}

export function createMoveOrderApi(payload: CreateMoveOrderRequest): Promise<MoveOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<MoveOrderDto>>('/v1/move-orders', payload))
}

export function getMoveOrderApi(orderNo: string): Promise<MoveOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<MoveOrderDto>>(`/v1/move-orders/${encodeURIComponent(orderNo)}`),
  )
}
