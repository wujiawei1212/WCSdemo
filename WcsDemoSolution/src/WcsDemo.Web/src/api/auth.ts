import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CurrentUser, LoginRequest, LoginResponse } from '@/types/auth'

export function loginApi(payload: LoginRequest): Promise<LoginResponse> {
  return unwrapData(httpClient.post<ApiResponse<LoginResponse>>('/v1/auth/login', payload))
}

export function getCurrentUserApi(): Promise<CurrentUser> {
  return unwrapData(httpClient.get<ApiResponse<CurrentUser>>('/v1/auth/me'))
}
