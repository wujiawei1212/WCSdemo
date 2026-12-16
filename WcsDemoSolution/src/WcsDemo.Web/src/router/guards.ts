import type { Router } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'

/** 路由元信息扩展字段 */
export interface AppRouteMeta {
  /** 页面标题 */
  title?: string
  /** 是否需要登录鉴权（未显式设为 false 时默认需要鉴权） */
  requiresAuth?: boolean
  /** 允许访问的 RBAC 角色列表（为空或未设置时不限制具体角色） */
  roles?: UserRole[]
  /** 所属导航分组键 */
  group?: string
}

/** 侧边栏单条导航菜单项 */
export interface NavItem {
  path: string
  title: string
  roles?: UserRole[]
}

/** 侧边栏导航分组配置 */
export interface NavGroup {
  key: string
  label: string
  items: NavItem[]
}

/** 已登录用户的默认首页路径 */
export const DEFAULT_HOME_PATH = '/dashboard'

/** 全局侧边栏导航菜单树（按 RBAC 角色过滤可见项） */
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

/** 注册全局前置路由守卫：处理登录页跳转、刷新会话校验与 RBAC 角色门禁 */
export function installAuthGuard(router: Router): void {
  router.beforeEach(async (to) => {
    const authStore = useAuthStore()
    const meta = (to.meta ?? {}) as AppRouteMeta
    const requiresAuth = meta.requiresAuth !== false

    if (to.name === 'Login') {
      if (authStore.isAuthenticated) {
        const redirect = typeof to.query.redirect === 'string' ? to.query.redirect : DEFAULT_HOME_PATH
        // 仅允许站内相对路径回跳（拦截 // 协议相对路径），防止开放重定向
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

    // 页面整页刷新后 localStorage 仅有缓存快照，需向 /auth/me 复核角色与启用状态后才放行
    if (!authStore.sessionVerified) {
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
