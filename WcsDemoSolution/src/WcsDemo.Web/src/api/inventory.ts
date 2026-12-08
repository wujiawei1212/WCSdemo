import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { ContainerStatus, ContainerViewDto, InventoryTransactionViewDto } from '@/types/wms'

export interface ListContainersQuery {
  sku?: string | null
  itemId?: number | null
  status?: ContainerStatus | null
  batchNo?: string | null
}

export interface ListTransactionsQuery {
  containerId?: number | null
  take?: number
}

export function listContainersApi(query?: ListContainersQuery): Promise<ContainerViewDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.sku?.trim()) params.sku = query.sku.trim()
  if (query?.itemId != null) params.itemId = query.itemId
  if (query?.status) params.status = query.status
  if (query?.batchNo?.trim()) params.batchNo = query.batchNo.trim()
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto[]>>('/v1/inventory/containers', { params }))
}

export function getContainerByIdApi(id: number): Promise<ContainerViewDto> {
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto>>(`/v1/inventory/containers/${id}`))
}

export function listInventoryTransactionsApi(
  query?: ListTransactionsQuery,
): Promise<InventoryTransactionViewDto[]> {
  const params: Record<string, number> = {}
  if (query?.containerId != null) params.containerId = query.containerId
  if (query?.take != null) params.take = query.take
  return unwrapData(
    httpClient.get<ApiResponse<InventoryTransactionViewDto[]>>('/v1/inventory/transactions', { params }),
  )
}
