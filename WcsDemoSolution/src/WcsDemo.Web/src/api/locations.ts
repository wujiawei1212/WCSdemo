import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { LocationDto, LocationStatus, UpdateLocationManualRequest } from '@/types/wms'

export interface ListLocationsQuery {
  status?: LocationStatus | null
  layer?: number | null
}

export function listLocationsApi(query?: ListLocationsQuery): Promise<LocationDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.layer != null) params.layer = query.layer
  return unwrapData(httpClient.get<ApiResponse<LocationDto[]>>('/v1/locations', { params }))
}

export function enableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/enable`))
}

export function disableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/disable`))
}

export function updateLocationManualApi(
  id: number,
  payload: UpdateLocationManualRequest,
): Promise<LocationDto> {
  return unwrapData(httpClient.put<ApiResponse<LocationDto>>(`/v1/locations/${id}`, payload))
}
