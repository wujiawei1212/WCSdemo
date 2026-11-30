import type { Router } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'

export interface AppRouteMeta {
  title?: string
  requiresAuth?: boolean
  roles?: UserRole[]
  group?: string
  phaseNote?: string
}

export interface NavItem {
  path: string
  title: string
  roles?: UserRole[]
  implementedInPhase6?: boolean
}

export interface NavGroup {
  key: string
  label: string
  items: NavItem[]
}

export const DEFAULT_HOME_PATH = '/warehouse/modeler'

export const APP_NAV_GROUPS: ReadonlyArray<NavGroup> = [
  {
    key: 'overview',
    label: '概览',
    items: [{ path: '/dashboard', title: '仪表盘', roles: ['Admin', 'Operator', 'Viewer'] }],
  },
  {
    key: 'warehouse',
    label: '仓库',
    items: [
      {
        path: '/warehouse/modeler',
        title: '仓库建模器',
        roles: ['Admin', 'Operator', 'Viewer'],
        implementedInPhase6: true,
      },
      { path: '/warehouse/monitor', title: '实时监控大屏', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'business',
    label: '业务',
    items: [
      { path: '/business/inbound', title: '入库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/outbound', title: '出库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/moves', title: '移库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/inventory', title: '库存查询', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'operations',
    label: '作业',
    items: [
      { path: '/operations/tasks', title: '任务中心', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/operations/devices', title: '设备管理', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'system',
    label: '系统',
    items: [
      { path: '/system/users', title: '用户管理', roles: ['Admin'] },
      { path: '/system/roles', title: '角色权限', roles: ['Admin'] },
      { path: '/system/logs', title: '操作日志', roles: ['Admin'] },
    ],
  },
]

export function installAuthGuard(router: Router): void {
  router.beforeEach(async (to) => {
    const authStore = useAuthStore()
    const meta = (to.meta ?? {}) as AppRouteMeta
    const requiresAuth = meta.requiresAuth !== false

    if (to.name === 'Login') {
      if (authStore.isAuthenticated) {
        const redirect = typeof to.query.redirect === 'string' ? to.query.redirect : DEFAULT_HOME_PATH
        return redirect.startsWith('/') && !redirect.startsWith('//') ? redirect : DEFAULT_HOME_PATH
      }
      return true
    }

    if (!requiresAuth) {
      return true
    }

    if (!authStore.isAuthenticated) {
      authStore.logout()
      return { name: 'Login', query: { redirect: to.fullPath } }
    }

    if (!authStore.sessionVerified && !authStore.user) {
      const restored = await authStore.restoreSession()
      if (!restored) {
        return { name: 'Login', query: { redirect: to.fullPath } }
      }
    }

    if (meta.roles && !authStore.hasAnyRole(meta.roles)) {
      return { name: 'Forbidden' }
    }

    return true
  })
}
