import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { getCurrentUserApi, loginApi } from '@/api/auth'
import type { CurrentUser, LoginRequest, UserRole } from '@/types/auth'

export const AUTH_STORAGE_KEY = 'wcs_demo_auth_session_v1'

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

export const useAuthStore = defineStore('auth', () => {
  const initial = readStoredSession()
  const token = ref<string | null>(initial?.token ?? null)
  const expiresAt = ref<string | null>(initial?.expiresAt ?? null)
  const user = ref<CurrentUser | null>(initial?.user ?? null)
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

  function setSession(session: StoredSession): void {
    token.value = session.token
    expiresAt.value = session.expiresAt
    user.value = session.user
    sessionVerified.value = true
    persist()
  }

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
