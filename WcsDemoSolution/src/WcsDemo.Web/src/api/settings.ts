import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  ChargingPolicyDto,
  SimulationSettingDto,
  UpdateChargingPolicyRequest,
  UpdateSimulationSettingRequest,
} from '@/types/wcs'

/** 查询全部充电策略（包含全局默认策略及单车覆盖策略） */
export function listChargingPoliciesApi(): Promise<ChargingPolicyDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ChargingPolicyDto[]>>('/v1/settings/charging-policies'))
}

/** 更新全局默认充电策略 */
export function updateGlobalChargingPolicyApi(
  payload: UpdateChargingPolicyRequest,
): Promise<ChargingPolicyDto> {
  return unwrapData(
    httpClient.put<ApiResponse<ChargingPolicyDto>>('/v1/settings/charging-policy', payload),
  )
}

/** 创建或覆盖指定穿梭车的专属充电策略 */
export function upsertDeviceChargingPolicyApi(
  deviceId: string,
  payload: UpdateChargingPolicyRequest,
): Promise<ChargingPolicyDto> {
  return unwrapData(
    httpClient.put<ApiResponse<ChargingPolicyDto>>(
      `/v1/settings/charging-policies/${encodeURIComponent(deviceId)}`,
      payload,
    ),
  )
}

/** 获取当前设备仿真与调度超时参数配置 */
export function getSimulationSettingApi(): Promise<SimulationSettingDto> {
  return unwrapData(httpClient.get<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation'))
}

/** 更新设备仿真运行与调度重试参数 */
export function updateSimulationSettingApi(
  payload: UpdateSimulationSettingRequest,
): Promise<SimulationSettingDto> {
  return unwrapData(
    httpClient.put<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation', payload),
  )
}
