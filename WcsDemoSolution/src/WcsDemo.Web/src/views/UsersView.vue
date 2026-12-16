<script setup lang="ts">
/**
 * 系统用户管理页面。
 * 数据流：加载系统账号列表，支持新增用户、修改显示名与启停状态、分配 RBAC 角色以及重置登录密码。
 * 权限边界：仅 Admin 角色可访问（由路由 meta.roles: ['Admin'] 限制）；内置自我保护约束，禁止停用自身账号或移除自身的 Admin 角色。
 */
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  createUserApi,
  listUsersApi,
  resetUserPasswordApi,
  updateUserApi,
  updateUserRolesApi,
} from '@/api/system'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'
import type { UserSummaryDto } from '@/types/system'
import { formatDateTime } from '@/utils/formatters'

const ALL_ROLES: UserRole[] = ['Admin', 'Operator', 'Viewer']

const authStore = useAuthStore()
const loading = ref(false)
const saving = ref(false)
const users = ref<UserSummaryDto[]>([])

const createOpen = ref(false)
const createForm = reactive({
  userName: '',
  displayName: '',
  password: '',
  email: '',
  roles: ['Operator'] as UserRole[],
})

const editOpen = ref(false)
const editingUser = ref<UserSummaryDto | null>(null)
const editForm = reactive({
  displayName: '',
  isActive: true,
})

const roleOpen = ref(false)
const roleTarget = ref<UserSummaryDto | null>(null)
const selectedRoles = ref<UserRole[]>([])

const passwordOpen = ref(false)
const passwordTarget = ref<UserSummaryDto | null>(null)
const passwordForm = reactive({
  newPassword: '',
  confirmPassword: '',
})

/** 拉取全量系统用户摘要列表 */
async function loadUsers(): Promise<void> {
  loading.value = true
  try {
    users.value = await listUsersApi()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载用户列表失败')
  } finally {
    loading.value = false
  }
}

/** 判断目标用户是否为当前登录账号自身，用于禁止自我停用或自撤 Admin 权限 */
function isSelf(user: UserSummaryDto): boolean {
  return authStore.user?.id === user.id || authStore.user?.userName === user.userName
}

function openCreate(): void {
  createForm.userName = ''
  createForm.displayName = ''
  createForm.password = ''
  createForm.email = ''
  createForm.roles = ['Operator']
  createOpen.value = true
}

/** 提交新增用户表单，创建成功后刷新列表 */
async function handleCreate(): Promise<void> {
  if (saving.value) return
  if (!createForm.userName.trim() || !createForm.displayName.trim() || !createForm.password) {
    ElMessage.warning('请填写用户名、显示名与初始密码')
    return
  }
  if (createForm.roles.length === 0) {
    ElMessage.warning('请至少选择一个角色')
    return
  }
  saving.value = true
  try {
    await createUserApi({
      userName: createForm.userName.trim(),
      displayName: createForm.displayName.trim(),
      password: createForm.password,
      email: createForm.email.trim() || null,
      roles: [...createForm.roles],
    })
    ElMessage.success('用户创建成功')
    createOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建用户失败')
  } finally {
    saving.value = false
  }
}

function openEdit(user: UserSummaryDto): void {
  editingUser.value = user
  editForm.displayName = user.displayName
  editForm.isActive = user.isActive
  editOpen.value = true
}

/** 保存用户显示名与启用状态变更 */
async function handleUpdate(): Promise<void> {
  if (saving.value) return
  if (!editingUser.value || !editForm.displayName.trim()) {
    ElMessage.warning('显示名不能为空')
    return
  }
  saving.value = true
  try {
    await updateUserApi(editingUser.value.id, {
      displayName: editForm.displayName.trim(),
      isActive: editForm.isActive,
    })
    ElMessage.success('用户信息已更新')
    editOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新用户失败')
  } finally {
    saving.value = false
  }
}

function openRoles(user: UserSummaryDto): void {
  roleTarget.value = user
  selectedRoles.value = [...user.roles]
  roleOpen.value = true
}

/** 提交角色分配变更，前置拦截移除当前登录管理员自身 Admin 角色的操作 */
async function handleUpdateRoles(): Promise<void> {
  if (saving.value) return
  if (!roleTarget.value || selectedRoles.value.length === 0) {
    ElMessage.warning('至少需要保留一个角色')
    return
  }
  if (isSelf(roleTarget.value) && !selectedRoles.value.includes('Admin')) {
    ElMessage.warning('不能移除当前登录管理员自身的 Admin 角色')
    return
  }
  saving.value = true
  try {
    await updateUserRolesApi(roleTarget.value.id, { roles: [...selectedRoles.value] })
    ElMessage.success('用户角色已更新')
    roleOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新角色失败')
  } finally {
    saving.value = false
  }
}

function openResetPassword(user: UserSummaryDto): void {
  passwordTarget.value = user
  passwordForm.newPassword = ''
  passwordForm.confirmPassword = ''
  passwordOpen.value = true
}

/** 校验两次密码一致后调用管理员重置密码接口 */
async function handleResetPassword(): Promise<void> {
  if (saving.value) return
  if (!passwordTarget.value || !passwordForm.newPassword) {
    ElMessage.warning('请输入新密码')
    return
  }
  if (passwordForm.newPassword !== passwordForm.confirmPassword) {
    ElMessage.warning('两次输入密码不一致')
    return
  }
  saving.value = true
  try {
    await resetUserPasswordApi(passwordTarget.value.id, { newPassword: passwordForm.newPassword })
    ElMessage.success(`已重置用户 ${passwordTarget.value.userName} 密码`)
    passwordOpen.value = false
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '重置密码失败')
  } finally {
    saving.value = false
  }
}

onMounted(() => void loadUsers())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <strong>系统账号列表 ({{ users.length }})</strong>
      <div class="actions">
        <el-button data-testid="open-create-user" type="primary" :icon="Plus" @click="openCreate">
          新增用户
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadUsers">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="users" border stripe>
      <el-table-column prop="userName" label="用户名" width="150" />
      <el-table-column prop="displayName" label="显示名" width="160" />
      <el-table-column label="角色" min-width="180">
        <template #default="{ row }">
          <el-tag
            v-for="r in row.roles"
            :key="r"
            size="small"
            :type="r === 'Admin' ? 'danger' : r === 'Operator' ? 'warning' : 'info'"
            style="margin-right: 6px"
          >
            {{ r }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="100">
        <template #default="{ row }">
          <el-tag size="small" :type="row.isActive ? 'success' : 'info'">
            {{ row.isActive ? '启用' : '停用' }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="240" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openEdit(row)">编辑</el-button>
          <el-button size="small" link type="warning" @click="openRoles(row)">分配角色</el-button>
          <el-button size="small" link type="danger" @click="openResetPassword(row)">重置密码</el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createOpen" title="新增用户" width="460px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="用户名">
          <el-input v-model="createForm.userName" data-testid="create-username" />
        </el-form-item>
        <el-form-item label="显示名">
          <el-input v-model="createForm.displayName" data-testid="create-displayname" />
        </el-form-item>
        <el-form-item label="初始密码">
          <el-input v-model="createForm.password" data-testid="create-password" type="password" show-password />
        </el-form-item>
        <el-form-item label="邮箱"><el-input v-model="createForm.email" placeholder="可选" /></el-form-item>
        <el-form-item label="分配角色">
          <el-checkbox-group v-model="createForm.roles">
            <el-checkbox v-for="r in ALL_ROLES" :key="r" :value="r">{{ r }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createOpen = false">取消</el-button>
        <el-button data-testid="submit-create-user" type="primary" :loading="saving" @click="handleCreate">
          创建
        </el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="editOpen" title="编辑用户" width="420px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="显示名"><el-input v-model="editForm.displayName" /></el-form-item>
        <el-form-item label="账号状态">
          <el-switch
            v-model="editForm.isActive"
            active-text="启用"
            inactive-text="停用"
            :disabled="Boolean(editingUser && isSelf(editingUser))"
          />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="editOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleUpdate">保存</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="roleOpen" :title="`分配角色：${roleTarget?.userName || ''}`" width="420px" destroy-on-close>
      <el-checkbox-group v-model="selectedRoles">
        <el-checkbox v-for="r in ALL_ROLES" :key="r" :value="r">{{ r }}</el-checkbox>
      </el-checkbox-group>
      <template #footer>
        <el-button @click="roleOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleUpdateRoles">保存角色</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="passwordOpen" :title="`重置密码：${passwordTarget?.userName || ''}`" width="420px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="新密码"><el-input v-model="passwordForm.newPassword" type="password" show-password /></el-form-item>
        <el-form-item label="确认密码"><el-input v-model="passwordForm.confirmPassword" type="password" show-password /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="passwordOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleResetPassword">确认重置</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.actions { display: flex; gap: 10px; }
</style>
