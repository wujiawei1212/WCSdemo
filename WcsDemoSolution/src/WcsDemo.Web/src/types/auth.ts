/** 系统 RBAC 角色枚举（Admin 全权限；Operator 可执行作业与建模；Viewer 只读） */
export type UserRole = 'Admin' | 'Operator' | 'Viewer'

/** 登录请求载荷 */
export interface LoginRequest {
  userName: string
  password: string
}

/** 登录成功响应载荷（含 JWT 令牌与过期时间） */
export interface LoginResponse {
  token: string
  expiresAt: string
  userName: string
  displayName: string
  roles: UserRole[]
}

/** 当前登录用户信息（由 `/v1/auth/me` 返回） */
export interface CurrentUser {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  roles: UserRole[]
}
