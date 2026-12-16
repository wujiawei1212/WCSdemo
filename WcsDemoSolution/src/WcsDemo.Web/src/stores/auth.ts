import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { getCurrentUserApi, loginApi } from '@/api/auth'
import type { CurrentUser, LoginRequest, UserRole } from '@/types/auth'

/** localStorage 会话持久化键名 */
export const AUTH_STORAGE_KEY = 'wcs_demo_auth_session_v1'

/** 本地持久化的登录会话快照 */
export interface StoredSession {
  token: string
  expiresAt: string
  user: CurrentUser | null
}

function readStoredSession(): StoredSession | null {
  try {
    const raw = localStorage.getItem(AUTH_STORAGE_KEY)
    if (!raw) return null
    const parsed = JSON.parse(raw) as Partial<StoredSession>
    if (typeof parsed.token !== 'string' || typeof parsed.expiresAt !== 'string') return null
    return {
      token: parsed.token,
      expiresAt: parsed.expiresAt,
      user: parsed.user ?? null,
    }
  } catch {
    return null
  }
}

/** 认证与会话 Pinia 状态存储（管理 JWT、本地持久化及整页刷新后的 `/auth/me` 会话复核） */
export const useAuthStore = defineStore('auth', () => {
  const initial = readStoredSession()
  const token = ref<string | null>(initial?.token ?? null)
  const expiresAt = ref<string | null>(initial?.expiresAt ?? null)
  const user = ref<CurrentUser | null>(initial?.user ?? null)
  // 区分「仅从 localStorage 恢复的快照」与「已经过后端 /auth/me 校验的可信会话」
  const sessionVerified = ref(false)

  const isExpired = computed(() => {
    if (!expiresAt.value) return true
    const ts = Date.parse(expiresAt.value)
    return Number.isNaN(ts) || ts <= Date.now()
  })

  const isAuthenticated = computed(() => Boolean(token.value) && !isExpired.value)

  const roles = computed<UserRole[]>(() => user.value?.roles ?? [])

  const isAdmin = computed(() => roles.value.includes('Admin'))

  const isOperatorOrAbove = computed(
    () => roles.value.includes('Admin') || roles.value.includes('Operator'),
  )

  /** 判断当前用户是否具备任一目标角色（未传入限制角色时默认放行） */
  function hasAnyRole(allowed?: readonly UserRole[]): boolean {
    if (!allowed || allowed.length === 0) return true
    return allowed.some((r) => roles.value.includes(r))
  }

  function persist(): void {
    if (!token.value || !expiresAt.value) {
      localStorage.removeItem(AUTH_STORAGE_KEY)
      return
    }
    const payload: StoredSession = {
      token: token.value,
      expiresAt: expiresAt.value,
      user: user.value,
    }
    localStorage.setItem(AUTH_STORAGE_KEY, JSON.stringify(payload))
  }

  /** 写入已认证会话并持久化至 localStorage */
  function setSession(session: StoredSession): void {
    token.value = session.token
    expiresAt.value = session.expiresAt
    user.value = session.user
    sessionVerified.value = true
    persist()
  }

  /** 提交账号密码登录并建立本地会话 */
  async function login(payload: LoginRequest): Promise<void> {
    const res = await loginApi(payload)
    setSession({
      token: res.token,
      expiresAt: res.expiresAt,
      user: {
        id: res.userName,
        userName: res.userName,
        displayName: res.displayName,
        isActive: true,
        roles: res.roles,
      },
    })
  }

  /** 刷新页面后向后端复核当前 Token 有效性并同步最新角色权限，失败则清退会话 */
  async function restoreSession(): Promise<boolean> {
    if (!isAuthenticated.value) {
      logout()
      return false
    }
    try {
      const me = await getCurrentUserApi()
      user.value = me
      sessionVerified.value = true
      persist()
      return true
    } catch {
      logout()
      return false
    }
  }

  /** 清空内存登录态并移除本地存储会话 */
  function logout(): void {
    token.value = null
    expiresAt.value = null
    user.value = null
    sessionVerified.value = false
    localStorage.removeItem(AUTH_STORAGE_KEY)
  }

  return {
    token,
    expiresAt,
    user,
    roles,
    sessionVerified,
    isAuthenticated,
    isAdmin,
    isOperatorOrAbove,
    hasAnyRole,
    setSession,
    login,
    restoreSession,
    logout,
  }
})
