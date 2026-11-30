import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  ChargingPolicyDto,
  SimulationSettingDto,
  UpdateChargingPolicyRequest,
  UpdateSimulationSettingRequest,
} from '@/types/wcs'

export function listChargingPoliciesApi(): Promise<ChargingPolicyDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ChargingPolicyDto[]>>('/v1/settings/charging-policies'))
}

export function updateGlobalChargingPolicyApi(
  payload: UpdateChargingPolicyRequest,
): Promise<ChargingPolicyDto> {
  return unwrapData(
    httpClient.put<ApiResponse<ChargingPolicyDto>>('/v1/settings/charging-policy', payload),
  )
}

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

export function getSimulationSettingApi(): Promise<SimulationSettingDto> {
  return unwrapData(httpClient.get<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation'))
}

export function updateSimulationSettingApi(
  payload: UpdateSimulationSettingRequest,
): Promise<SimulationSettingDto> {
  return unwrapData(
    httpClient.put<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation', payload),
  )
}
