import { httpClient, unwrapData, unwrapVoid } from './http'
import type { ApiResponse } from '@/types/api'
import type { DeviceViewDto, ReservationViewDto, TransferTaskDto } from '@/types/wcs'

/** 查询全仓设备运行视图列表 */
export function listDevicesApi(): Promise<DeviceViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<DeviceViewDto[]>>('/v1/devices'))
}

/** 查询单台设备运行详情 */
export function getDeviceApi(deviceId: string): Promise<DeviceViewDto> {
  return unwrapData(
    httpClient.get<ApiResponse<DeviceViewDto>>(`/v1/devices/${encodeURIComponent(deviceId)}`),
  )
}

/** 查询当前活跃的空间预约占用记录（网格/井道/充电桩/缓冲位/输送线口） */
export function listReservationsApi(): Promise<ReservationViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ReservationViewDto[]>>('/v1/devices/reservations'))
}

/** 下发设备清除故障指令 */
export function clearDeviceFaultApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/clear-fault`),
  )
}

/** 主动向设备查询一次实时状态快照 */
export function queryDeviceStatusApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/query-status`),
  )
}

/** 手动设置输送线状态请求参数 */
export interface UpdateConveyorStateRequest {
  state: 'Idle' | 'Fault'
  isLoaded: boolean
}

/** 确认输送线出库物料已被人工搬离，释放站台并推进关联任务收尾 */
export function confirmDevicePickupApi(deviceId: string): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.post<ApiResponse<TransferTaskDto>>(
      `/v1/devices/${encodeURIComponent(deviceId)}/confirm-pickup`,
    ),
  )
}

/** 复位设备状态（清理异常并重置关联预约） */
export function resetDeviceApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<unknown>>(`/v1/devices/${encodeURIComponent(deviceId)}/reset`),
  )
}

/** 手动更新指定输送线的运行状态与载货状态（常用于调试或异常纠正） */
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
