import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import AppShell from '@/components/layout/AppShell.vue'
import LoginView from '@/views/LoginView.vue'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import PlaceholderView from '@/views/PlaceholderView.vue'
import ForbiddenView from '@/views/ForbiddenView.vue'
import { DEFAULT_HOME_PATH, installAuthGuard } from './guards'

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
        component: PlaceholderView,
        meta: { title: '仪表盘', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'], phaseNote: '仪表盘图表与统计指标将在阶段 7 实现。' },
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
        component: PlaceholderView,
        meta: { title: '实时监控大屏', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'], phaseNote: '监控大屏实时动画与预约调试层将在阶段 7 实现。' },
      },
      {
        path: 'business/inbound',
        name: 'InboundOrders',
        component: PlaceholderView,
        meta: { title: '入库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/outbound',
        name: 'OutboundOrders',
        component: PlaceholderView,
        meta: { title: '出库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/moves',
        name: 'MoveOrders',
        component: PlaceholderView,
        meta: { title: '移库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/inventory',
        name: 'Inventory',
        component: PlaceholderView,
        meta: { title: '库存查询', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/tasks',
        name: 'Tasks',
        component: PlaceholderView,
        meta: { title: '任务中心', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/devices',
        name: 'Devices',
        component: PlaceholderView,
        meta: { title: '设备管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'system/users',
        name: 'Users',
        component: PlaceholderView,
        meta: { title: '用户管理', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/roles',
        name: 'Roles',
        component: PlaceholderView,
        meta: { title: '角色权限', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/logs',
        name: 'OperationLogs',
        component: PlaceholderView,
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

const router = createRouter({
  history: createWebHistory(),
  routes,
})

installAuthGuard(router)

export default router
