import type { UserRole } from './auth'

/** 系统用户列表摘要 DTO */
export interface UserSummaryDto {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  createdAt: string
  roles: UserRole[]
}

/** 创建用户请求载荷 */
export interface CreateUserRequest {
  userName: string
  password: string
  displayName: string
  roles: UserRole[]
  email?: string | null
}

/** 更新用户资料与启停状态请求载荷 */
export interface UpdateUserRequest {
  displayName: string
  isActive: boolean
}

/** 更新用户角色请求载荷 */
export interface UpdateUserRolesRequest {
  roles: UserRole[]
}

/** 管理员重置用户密码请求载荷 */
export interface ResetUserPasswordRequest {
  newPassword: string
}

/** 系统内置角色 DTO */
export interface RoleDto {
  id: string
  name: string
}

/** 系统操作审计日志 DTO */
export interface OperationLogDto {
  id: number
  category: string
  message: string
  userName: string | null
  occurredAt: string
}
