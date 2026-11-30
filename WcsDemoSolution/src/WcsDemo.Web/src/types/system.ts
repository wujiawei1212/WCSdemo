import type { UserRole } from './auth'

export interface UserSummaryDto {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  createdAt: string
  roles: UserRole[]
}

export interface CreateUserRequest {
  userName: string
  password: string
  displayName: string
  roles: UserRole[]
  email?: string | null
}

export interface UpdateUserRequest {
  displayName: string
  isActive: boolean
}

export interface UpdateUserRolesRequest {
  roles: UserRole[]
}

export interface ResetUserPasswordRequest {
  newPassword: string
}

export interface RoleDto {
  id: string
  name: string
}

export interface OperationLogDto {
  id: number
  category: string
  message: string
  userName: string | null
  occurredAt: string
}
