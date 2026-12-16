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

/** 查询系统用户列表 */
export function listUsersApi(): Promise<UserSummaryDto[]> {
  return unwrapData(httpClient.get<ApiResponse<UserSummaryDto[]>>('/v1/users'))
}

/** 新建系统用户并分配初始角色 */
export function createUserApi(payload: CreateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(httpClient.post<ApiResponse<UserSummaryDto>>('/v1/users', payload))
}

/** 更新用户显示名称与启用状态 */
export function updateUserApi(id: string, payload: UpdateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}`, payload),
  )
}

/** 重新分配指定用户的 RBAC 角色列表 */
export function updateUserRolesApi(
  id: string,
  payload: UpdateUserRolesRequest,
): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}/roles`, payload),
  )
}

/** 管理员重置指定用户登录密码 */
export function resetUserPasswordApi(
  id: string,
  payload: ResetUserPasswordRequest,
): Promise<string> {
  return unwrapData(
    httpClient.put<ApiResponse<string>>(`/v1/users/${encodeURIComponent(id)}/password`, payload),
  )
}

/** 查询系统内置角色列表 */
export function listRolesApi(): Promise<RoleDto[]> {
  return unwrapData(httpClient.get<ApiResponse<RoleDto[]>>('/v1/roles'))
}

/** 查询操作审计日志列表（默认取最近 100 条） */
export function listOperationLogsApi(take = 100): Promise<OperationLogDto[]> {
  return unwrapData(
    httpClient.get<ApiResponse<OperationLogDto[]>>('/v1/operation-logs', { params: { take } }),
  )
}
