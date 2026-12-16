import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { ContainerStatus, ContainerViewDto, InventoryTransactionViewDto } from '@/types/wms'

/** 容器库存查询条件 */
export interface ListContainersQuery {
  sku?: string | null
  itemId?: number | null
  status?: ContainerStatus | null
  /** 生产批次号（可选精确/模糊筛选参数） */
  batchNo?: string | null
}

/** 库存流水查询条件 */
export interface ListTransactionsQuery {
  containerId?: number | null
  take?: number
}

/** 按条件查询容器库存视图列表 */
export function listContainersApi(query?: ListContainersQuery): Promise<ContainerViewDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.sku?.trim()) params.sku = query.sku.trim()
  if (query?.itemId != null) params.itemId = query.itemId
  if (query?.status) params.status = query.status
  if (query?.batchNo?.trim()) params.batchNo = query.batchNo.trim()
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto[]>>('/v1/inventory/containers', { params }))
}

/** 根据容器 ID 查询单条容器库存详情 */
export function getContainerByIdApi(id: number): Promise<ContainerViewDto> {
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto>>(`/v1/inventory/containers/${id}`))
}

/** 查询库存变动流水列表（按时间倒序截取指定条数） */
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
