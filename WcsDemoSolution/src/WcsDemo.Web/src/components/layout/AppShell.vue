<script setup lang="ts">
/**
 * 应用主布局壳层组件（左侧可折叠导航栏 + 顶部状态栏 + 路由内容区）。
 * 数据流与权限边界：基于 useAuth() 暴露的当前用户角色过滤 APP_NAV_GROUPS 菜单分组，
 * 自动隐藏当前角色无权访问的路由入口及空分组，并在顶栏展示当前路由标题、角色徽标与退出登录按钮。
 */
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Expand, Fold, SwitchButton } from '@element-plus/icons-vue'
import { APP_NAV_GROUPS } from '@/router/guards'
import { useAuth } from '@/composables/useAuth'

const route = useRoute()
const router = useRouter()
const { displayName, primaryRole, hasAnyRole, logoutAndRedirect } = useAuth()
const collapsed = ref(false)

/** 按当前角色过滤可见导航菜单，并剔除过滤后无子项的分组 */
const visibleGroups = computed(() =>
  APP_NAV_GROUPS.map((group) => ({
    ...group,
    items: group.items.filter((item) => hasAnyRole(item.roles)),
  })).filter((group) => group.items.length > 0),
)

const currentTitle = computed(() => String(route.meta?.title || 'WCS + WMS 智能立库'))

const roleTagType = computed(() => {
  if (primaryRole.value === 'Admin') return 'danger'
  if (primaryRole.value === 'Operator') return 'warning'
  return 'info'
})

/** 切换导航路由（忽略当前已激活路径，避免重复推入相同历史记录） */
function handleSelect(path: string): void {
  if (path !== route.path) {
    void router.push(path)
  }
}
</script>

<template>
  <div class="app-shell">
    <aside class="app-sidebar" :class="{ collapsed }">
      <div class="brand-bar">
        <span class="brand-dot" />
        <span v-if="!collapsed" class="brand-title">WCS + WMS 立库</span>
      </div>

      <el-scrollbar class="nav-scroll">
        <div v-for="group in visibleGroups" :key="group.key" class="nav-group">
          <div v-if="!collapsed" class="nav-group-label">{{ group.label }}</div>
          <button
            v-for="item in group.items"
            :key="item.path"
            type="button"
            class="nav-item"
            :class="{ active: route.path === item.path }"
            :title="item.title"
            @click="handleSelect(item.path)"
          >
            <span class="nav-item-text">{{ collapsed ? item.title.slice(0, 1) : item.title }}</span>
          </button>
        </div>
      </el-scrollbar>
    </aside>

    <div class="app-main">
      <header class="app-header">
        <div class="header-left">
          <el-button text @click="collapsed = !collapsed">
            <el-icon :size="18">
              <Expand v-if="collapsed" />
              <Fold v-else />
            </el-icon>
          </el-button>
          <span class="page-title">{{ currentTitle }}</span>
        </div>

        <div class="header-right">
          <el-tag :type="roleTagType" size="small" effect="plain">{{ primaryRole || '访客' }}</el-tag>
          <span class="user-name">{{ displayName }}</span>
          <el-button size="small" plain :icon="SwitchButton" @click="logoutAndRedirect">
            退出登录
          </el-button>
        </div>
      </header>

      <main class="app-content">
        <router-view />
      </main>
    </div>
  </div>
</template>

<style scoped>
.app-shell {
  display: flex;
  width: 100%;
  height: 100vh;
  overflow: hidden;
}

.app-sidebar {
  width: 224px;
  background: var(--wcs-sidebar-bg);
  color: var(--wcs-sidebar-text);
  display: flex;
  flex-direction: column;
  transition: width 0.2s ease;
  flex-shrink: 0;
}

.app-sidebar.collapsed {
  width: 64px;
}

.brand-bar {
  height: 54px;
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 0 18px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
  font-weight: 600;
  color: #f9fafb;
}

.brand-dot {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: #38bdf8;
  flex-shrink: 0;
}

.nav-scroll {
  flex: 1;
  padding: 10px 8px;
}

.nav-group {
  margin-bottom: 14px;
}

.nav-group-label {
  font-size: 11px;
  color: #9ca3af;
  padding: 4px 10px;
  letter-spacing: 0.04em;
}

.nav-item {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: space-between;
  border: none;
  background: transparent;
  color: #d1d5db;
  padding: 9px 12px;
  border-radius: 6px;
  cursor: pointer;
  font-size: 13px;
  text-align: left;
  margin-bottom: 2px;
}

.nav-item:hover {
  background: rgba(255, 255, 255, 0.08);
  color: #ffffff;
}

.nav-item.active {
  background: #2563eb;
  color: #ffffff;
  font-weight: 500;
}

.app-main {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-width: 0;
  background: var(--wcs-bg);
}

.app-header {
  height: 54px;
  background: var(--wcs-surface);
  border-bottom: 1px solid var(--wcs-border);
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 18px;
  flex-shrink: 0;
}

.header-left,
.header-right {
  display: flex;
  align-items: center;
  gap: 12px;
}

.page-title {
  font-size: 16px;
  font-weight: 600;
}

.user-name {
  font-size: 13px;
  color: var(--wcs-text);
}

.app-content {
  flex: 1;
  overflow: auto;
  min-height: 0;
}
</style>
