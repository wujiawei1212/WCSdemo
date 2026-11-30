import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  CreateUserRequest,
  OperationLogDto,
  ResetUserPasswordRequest,
  RoleDto,
  UpdateUserRequest,
  UpdateUserRolesRequest,
  UserSummaryDto,
} from '@/types/system'

export function listUsersApi(): Promise<UserSummaryDto[]> {
  return unwrapData(httpClient.get<ApiResponse<UserSummaryDto[]>>('/v1/users'))
}

export function createUserApi(payload: CreateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(httpClient.post<ApiResponse<UserSummaryDto>>('/v1/users', payload))
}

export function updateUserApi(id: string, payload: UpdateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}`, payload),
  )
}

export function updateUserRolesApi(
  id: string,
  payload: UpdateUserRolesRequest,
): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}/roles`, payload),
  )
}

export function resetUserPasswordApi(
  id: string,
  payload: ResetUserPasswordRequest,
): Promise<string> {
  return unwrapData(
    httpClient.put<ApiResponse<string>>(`/v1/users/${encodeURIComponent(id)}/password`, payload),
  )
}

export function listRolesApi(): Promise<RoleDto[]> {
  return unwrapData(httpClient.get<ApiResponse<RoleDto[]>>('/v1/roles'))
}

export function listOperationLogsApi(take = 100): Promise<OperationLogDto[]> {
  return unwrapData(
    httpClient.get<ApiResponse<OperationLogDto[]>>('/v1/operation-logs', { params: { take } }),
  )
}
