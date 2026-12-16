import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CurrentUser, LoginRequest, LoginResponse } from '@/types/auth'

/** 账号密码登录并获取 JWT 令牌与角色列表 */
export function loginApi(payload: LoginRequest): Promise<LoginResponse> {
  return unwrapData(httpClient.post<ApiResponse<LoginResponse>>('/v1/auth/login', payload))
}

/** 获取当前已认证用户的最新档案与角色权限 */
export function getCurrentUserApi(): Promise<CurrentUser> {
  return unwrapData(httpClient.get<ApiResponse<CurrentUser>>('/v1/auth/me'))
}
