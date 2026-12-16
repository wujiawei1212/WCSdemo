import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { LocationDto, LocationStatus, UpdateLocationManualRequest } from '@/types/wms'

/** 库位列表筛选条件 */
export interface ListLocationsQuery {
  status?: LocationStatus | null
  layer?: number | null
}

/** 按状态与楼层查询库位列表 */
export function listLocationsApi(query?: ListLocationsQuery): Promise<LocationDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.layer != null) params.layer = query.layer
  return unwrapData(httpClient.get<ApiResponse<LocationDto[]>>('/v1/locations', { params }))
}

/** 启用指定库位（恢复可分配状态） */
export function enableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/enable`))
}

/** 禁用指定库位（禁止入库分配） */
export function disableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/disable`))
}

/** 人工盘点修正库位状态与挂靠容器库存 */
export function updateLocationManualApi(
  id: number,
  payload: UpdateLocationManualRequest,
): Promise<LocationDto> {
  return unwrapData(httpClient.put<ApiResponse<LocationDto>>(`/v1/locations/${id}`, payload))
}
