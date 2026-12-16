import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CreateItemRequest, ItemDto, UpdateItemRequest } from '@/types/wms'

/** 查询全部物料主数据 */
export function listItemsApi(): Promise<ItemDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ItemDto[]>>('/v1/items'))
}

/** 新增物料主数据 */
export function createItemApi(payload: CreateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.post<ApiResponse<ItemDto>>('/v1/items', payload))
}

/** 更新物料名称与规格描述 */
export function updateItemApi(id: number, payload: UpdateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.put<ApiResponse<ItemDto>>(`/v1/items/${id}`, payload))
}
