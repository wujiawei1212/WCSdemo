import { httpClient, unwrapData, unwrapVoid } from './http'
import type { ApiResponse } from '@/types/api'
import type { DeviceViewDto, ReservationViewDto, TransferTaskDto } from '@/types/wcs'

export function listDevicesApi(): Promise<DeviceViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<DeviceViewDto[]>>('/v1/devices'))
}

export function getDeviceApi(deviceId: string): Promise<DeviceViewDto> {
  return unwrapData(
    httpClient.get<ApiResponse<DeviceViewDto>>(`/v1/devices/${encodeURIComponent(deviceId)}`),
  )
}

export function listReservationsApi(): Promise<ReservationViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ReservationViewDto[]>>('/v1/devices/reservations'))
}

export function clearDeviceFaultApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/clear-fault`),
  )
}

export function queryDeviceStatusApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/query-status`),
  )
}

export interface UpdateConveyorStateRequest {
  state: 'Idle' | 'Fault'
  isLoaded: boolean
}

export function confirmDevicePickupApi(deviceId: string): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.post<ApiResponse<TransferTaskDto>>(
      `/v1/devices/${encodeURIComponent(deviceId)}/confirm-pickup`,
    ),
  )
}

export function resetDeviceApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<unknown>>(`/v1/devices/${encodeURIComponent(deviceId)}/reset`),
  )
}

export function updateConveyorStateApi(
  deviceId: string,
  payload: UpdateConveyorStateRequest,
): Promise<string> {
  return unwrapVoid(
    httpClient.put<ApiResponse<unknown>>(
      `/v1/devices/${encodeURIComponent(deviceId)}/conveyor-state`,
      payload,
    ),
  )
}
