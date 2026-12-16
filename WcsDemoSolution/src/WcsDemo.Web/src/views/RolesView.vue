<script setup lang="ts">
/**
 * RBAC 角色权限总览页面。
 * 数据流：并行拉取系统角色与用户列表，聚合计算各角色名下用户数量，并展示内置角色（Admin / Operator / Viewer）权限矩阵。
 * 权限边界：仅 Admin 角色可访问（由路由 meta.roles: ['Admin'] 限制），页面为只读说明与权限对照视图。
 */
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { listRolesApi, listUsersApi } from '@/api/system'
import type { RoleDto, UserSummaryDto } from '@/types/system'

const loading = ref(false)
const roles = ref<RoleDto[]>([])
const users = ref<UserSummaryDto[]>([])

const roleDescriptions: Record<string, string> = {
  Admin: '系统最高权限，拥有布局发布/回滚、充电与仿真参数配置、账号与角色管理权限。',
  Operator: '日常仓储作业权限，可执行出入库/移库单据流转、物料库位维护、设备清故障与任务重发。',
  Viewer: '只读观察权限，可浏览仪表盘、监控大屏、布局模型、单据、库存与任务时间线。',
}

/** 静态权限对照矩阵：与后端接口及前端路由/按钮门禁保持一致 */
const permissionMatrix = [
  { capability: '查看仪表盘、监控大屏、库存、任务与设备状态', admin: true, operator: true, viewer: true },
  { capability: '创建与流转入库单 / 出库单 / 业务移库单', admin: true, operator: true, viewer: false },
  { capability: '维护物料主数据、启禁用空闲库位', admin: true, operator: true, viewer: false },
  { capability: '向设备发送清故障/查状态、失败任务重新下发', admin: true, operator: true, viewer: false },
  { capability: '发布 / 回滚仓库布局版本', admin: true, operator: false, viewer: false },
  { capability: '修改全局/单车充电策略与仿真调度参数', admin: true, operator: false, viewer: false },
  { capability: '用户账号、角色分配与密码重置管理', admin: true, operator: false, viewer: false },
]

const roleCards = computed(() =>
  roles.value.map((r) => ({
    ...r,
    userCount: users.value.filter((u) => u.roles.includes(r.name as never)).length,
    description: roleDescriptions[r.name] ?? '自定义角色',
  })),
)

/** 并行加载角色定义与用户列表以统计各角色成员分布 */
async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [roleList, userList] = await Promise.all([listRolesApi(), listUsersApi()])
    roles.value = roleList
    users.value = userList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载角色信息失败')
  } finally {
    loading.value = false
  }
}

onMounted(() => void loadAll())
</script>

<template>
  <div v-loading="loading" class="page-container">
    <el-row :gutter="14">
      <el-col v-for="role in roleCards" :key="role.id" :xs="24" :md="8">
        <el-card shadow="never" class="role-card">
          <div class="role-head">
            <strong>{{ role.name }}</strong>
            <el-tag size="small" effect="plain">{{ role.userCount }} 名用户</el-tag>
          </div>
          <p class="role-desc">{{ role.description }}</p>
        </el-card>
      </el-col>
    </el-row>

    <el-card shadow="never" header="内置 RBAC 角色权限矩阵">
      <el-table :data="permissionMatrix" border>
        <el-table-column prop="capability" label="功能权限项" min-width="280" />
        <el-table-column label="Admin" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.admin ? 'success' : 'info'">{{ row.admin ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="Operator" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.operator ? 'success' : 'info'">{{ row.operator ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="Viewer" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.viewer ? 'success' : 'info'">{{ row.viewer ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.role-card { height: 100%; }
.role-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px; }
.role-desc { margin: 0; font-size: 13px; color: var(--wcs-text-muted); line-height: 1.5; }
</style>
