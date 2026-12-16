import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import AppShell from '@/components/layout/AppShell.vue'
import LoginView from '@/views/LoginView.vue'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import ForbiddenView from '@/views/ForbiddenView.vue'
import { DEFAULT_HOME_PATH, installAuthGuard } from './guards'

/** 应用路由表（按概览、仓库、业务、作业与系统管理模块组织，未匹配路径兜底回首页） */
const routes: RouteRecordRaw[] = [
  {
    path: '/login',
    name: 'Login',
    component: LoginView,
    meta: { title: '登录', requiresAuth: false },
  },
  {
    path: '/',
    component: AppShell,
    redirect: DEFAULT_HOME_PATH,
    meta: { requiresAuth: true },
    children: [
      {
        path: 'dashboard',
        name: 'Dashboard',
        component: () => import('@/views/DashboardView.vue'),
        meta: { title: '仪表盘', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'warehouse/modeler',
        name: 'LayoutModeler',
        component: LayoutModelerView,
        meta: { title: '仓库建模器', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'warehouse/monitor',
        name: 'LiveMonitor',
        component: () => import('@/views/LiveMonitorView.vue'),
        meta: { title: '实时监控大屏', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/inbound',
        name: 'InboundOrders',
        component: () => import('@/views/InboundOrdersView.vue'),
        meta: { title: '入库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/outbound',
        name: 'OutboundOrders',
        component: () => import('@/views/OutboundOrdersView.vue'),
        meta: { title: '出库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/moves',
        name: 'MoveOrders',
        component: () => import('@/views/MoveOrdersView.vue'),
        meta: { title: '移库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/inventory',
        name: 'Inventory',
        component: () => import('@/views/InventoryView.vue'),
        meta: { title: '库存查询', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/tasks',
        name: 'Tasks',
        component: () => import('@/views/TasksView.vue'),
        meta: { title: '任务中心', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/devices',
        name: 'Devices',
        component: () => import('@/views/DevicesView.vue'),
        meta: { title: '设备管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'system/users',
        name: 'Users',
        component: () => import('@/views/UsersView.vue'),
        meta: { title: '用户管理', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/roles',
        name: 'Roles',
        component: () => import('@/views/RolesView.vue'),
        meta: { title: '角色权限', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/logs',
        name: 'OperationLogs',
        component: () => import('@/views/OperationLogsView.vue'),
        meta: { title: '操作日志', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: '403',
        name: 'Forbidden',
        component: ForbiddenView,
        meta: { title: '无权限', requiresAuth: true },
      },
    ],
  },
  {
    path: '/:pathMatch(.*)*',
    redirect: DEFAULT_HOME_PATH,
  },
]

/** 全局 Vue Router 实例（已挂载 RBAC 与登录态前置守卫） */
const router = createRouter({
  history: createWebHistory(),
  routes,
})

installAuthGuard(router)

export default router
