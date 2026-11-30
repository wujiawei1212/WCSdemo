export type UserRole = 'Admin' | 'Operator' | 'Viewer'

export interface LoginRequest {
  userName: string
  password: string
}

export interface LoginResponse {
  token: string
  expiresAt: string
  userName: string
  displayName: string
  roles: UserRole[]
}

export interface CurrentUser {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  roles: UserRole[]
}
