<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import {
  listChargingPoliciesApi,
  updateGlobalChargingPolicyApi,
  upsertDeviceChargingPolicyApi,
} from '@/api/settings'
import { useAuth } from '@/composables/useAuth'
import type { ChargingPolicyDto, ChargingPriority } from '@/types/wcs'

const props = defineProps<{
  modelValue: boolean
  initialDeviceId?: string | null
  shuttleIds: string[]
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'saved'): void
}>()

const { isAdmin } = useAuth()
const loading = ref(false)
const saving = ref(false)
const policies = ref<ChargingPolicyDto[]>([])
const targetScope = ref<string>('__GLOBAL__')

const form = reactive({
  criticalBatteryThreshold: 10,
  lowBatteryThreshold: 20,
  targetChargeLevel: 90,
  allowChargeDuringTask: false,
  chargeTaskPriority: 'High' as ChargingPriority,
})

const scopeOptions = computed(() => [
  { label: '全局默认策略（同步仿真目标电量）', value: '__GLOBAL__' },
  ...props.shuttleIds.map((id) => ({ label: `单车覆写：${id}`, value: id })),
])

function applyPolicyForScope(scope: string): void {
  const matched =
    scope === '__GLOBAL__'
      ? policies.value.find((p) => !p.deviceId)
      : policies.value.find((p) => p.deviceId === scope) ?? policies.value.find((p) => !p.deviceId)
  if (!matched) return
  form.criticalBatteryThreshold = matched.criticalBatteryThreshold
  form.lowBatteryThreshold = matched.lowBatteryThreshold
  form.targetChargeLevel = matched.targetChargeLevel
  form.allowChargeDuringTask = matched.allowChargeDuringTask
  form.chargeTaskPriority = matched.chargeTaskPriority
}

async function loadPolicies(): Promise<void> {
  loading.value = true
  try {
    policies.value = await listChargingPoliciesApi()
    targetScope.value = props.initialDeviceId || '__GLOBAL__'
    applyPolicyForScope(targetScope.value)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载充电策略失败')
  } finally {
    loading.value = false
  }
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) void loadPolicies()
  },
  { immediate: true },
)

watch(targetScope, (scope) => {
  applyPolicyForScope(scope)
})

async function handleSave(): Promise<void> {
  if (!isAdmin.value) return
  if (
    !(
      form.criticalBatteryThreshold <= form.lowBatteryThreshold &&
      form.lowBatteryThreshold <= form.targetChargeLevel
    )
  ) {
    ElMessage.warning('阈值必须满足：紧急电量 ≤ 低电量阈值 ≤ 目标电量')
    return
  }

  saving.value = true
  try {
    const payload = {
      lowBatteryThreshold: form.lowBatteryThreshold,
      criticalBatteryThreshold: form.criticalBatteryThreshold,
      targetChargeLevel: form.targetChargeLevel,
      allowChargeDuringTask: form.allowChargeDuringTask,
      chargeTaskPriority: form.chargeTaskPriority,
    }
    if (targetScope.value === '__GLOBAL__') {
      await updateGlobalChargingPolicyApi(payload)
    } else {
      await upsertDeviceChargingPolicyApi(targetScope.value, payload)
    }
    ElMessage.success('充电策略已保存')
    emit('saved')
    emit('update:modelValue', false)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存充电策略失败')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="穿梭车充电策略配置"
    width="520px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-alert
      v-if="!isAdmin"
      type="info"
      :closable="false"
      show-icon
      title="当前账号仅具备只读查看权限，如需修改策略请使用 Admin 账号登录。"
      style="margin-bottom: 14px"
    />

    <el-form v-loading="loading" label-width="140px" :disabled="!isAdmin">
      <el-form-item label="作用范围">
        <el-select v-model="targetScope" style="width: 100%" :disabled="false">
          <el-option
            v-for="opt in scopeOptions"
            :key="opt.value"
            :label="opt.label"
            :value="opt.value"
          />
        </el-select>
      </el-form-item>

      <el-form-item label="紧急电量阈值 (%)">
        <el-input-number v-model="form.criticalBatteryThreshold" :min="1" :max="99" :step="1" />
      </el-form-item>

      <el-form-item label="低电量阈值 (%)">
        <el-input-number v-model="form.lowBatteryThreshold" :min="1" :max="99" :step="1" />
      </el-form-item>

      <el-form-item label="目标充电电量 (%)">
        <el-input-number v-model="form.targetChargeLevel" :min="10" :max="100" :step="1" />
      </el-form-item>

      <el-form-item label="充电任务优先级">
        <el-select v-model="form.chargeTaskPriority" style="width: 160px">
          <el-option label="高 (High)" value="High" />
          <el-option label="普通 (Normal)" value="Normal" />
          <el-option label="低 (Low)" value="Low" />
        </el-select>
      </el-form-item>

      <el-form-item label="允许任务中途充电">
        <el-switch v-model="form.allowChargeDuringTask" />
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button @click="emit('update:modelValue', false)">关闭</el-button>
      <el-button
        v-if="isAdmin"
        type="primary"
        data-testid="save-charging-btn"
        :loading="saving"
        @click="handleSave"
      >
        保存策略
      </el-button>
    </template>
  </el-dialog>
</template>
