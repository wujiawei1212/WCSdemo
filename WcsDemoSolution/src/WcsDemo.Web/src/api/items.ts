import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CreateItemRequest, ItemDto, UpdateItemRequest } from '@/types/wms'

export function listItemsApi(): Promise<ItemDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ItemDto[]>>('/v1/items'))
}

export function createItemApi(payload: CreateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.post<ApiResponse<ItemDto>>('/v1/items', payload))
}

export function updateItemApi(id: number, payload: UpdateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.put<ApiResponse<ItemDto>>(`/v1/items/${id}`, payload))
}
