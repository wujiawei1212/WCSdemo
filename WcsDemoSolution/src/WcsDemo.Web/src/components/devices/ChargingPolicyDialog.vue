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
  chargeInterruptibleThreshold: 50,
  idleChargeTriggerThreshold: 70,
  idleChargeDelayMinutes: 10,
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
  form.chargeInterruptibleThreshold = matched.chargeInterruptibleThreshold
  form.idleChargeTriggerThreshold = matched.idleChargeTriggerThreshold
  form.idleChargeDelayMinutes = matched.idleChargeDelayMinutes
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
  const thresholds = [
    form.criticalBatteryThreshold,
    form.lowBatteryThreshold,
    form.chargeInterruptibleThreshold,
    form.idleChargeTriggerThreshold,
    form.targetChargeLevel,
  ]
  const validThresholds =
    thresholds.every((v) => typeof v === 'number' && Number.isFinite(v)) &&
    form.criticalBatteryThreshold >= 0 &&
    form.criticalBatteryThreshold <= form.lowBatteryThreshold &&
    form.lowBatteryThreshold < form.chargeInterruptibleThreshold &&
    form.chargeInterruptibleThreshold < form.idleChargeTriggerThreshold &&
    form.idleChargeTriggerThreshold <= form.targetChargeLevel &&
    form.targetChargeLevel <= 100
  if (!validThresholds) {
    ElMessage.warning(
      '阈值必须满足：0 ≤ 紧急电量 ≤ 低电量阈值 < 充电可打断电量 < 闲时补电电量 ≤ 目标电量 ≤ 100',
    )
    return
  }
  if (
    typeof form.idleChargeDelayMinutes !== 'number' ||
    !Number.isInteger(form.idleChargeDelayMinutes) ||
    form.idleChargeDelayMinutes < 0
  ) {
    ElMessage.warning('闲时补电空闲时长必须为大于等于 0 的整数（分钟）')
    return
  }

  saving.value = true
  try {
    const payload = {
      lowBatteryThreshold: form.lowBatteryThreshold,
      criticalBatteryThreshold: form.criticalBatteryThreshold,
      chargeInterruptibleThreshold: form.chargeInterruptibleThreshold,
      idleChargeTriggerThreshold: form.idleChargeTriggerThreshold,
      idleChargeDelayMinutes: form.idleChargeDelayMinutes,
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
    width="560px"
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

    <el-form v-loading="loading" label-width="175px" :disabled="!isAdmin">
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
        <el-input-number v-model="form.criticalBatteryThreshold" :min="0" :max="100" :step="1" />
      </el-form-item>

      <el-form-item label="低电量阈值 (%)">
        <el-input-number v-model="form.lowBatteryThreshold" :min="0" :max="100" :step="1" />
      </el-form-item>

      <el-form-item label="充电可打断电量 (%)">
        <el-input-number
          v-model="form.chargeInterruptibleThreshold"
          data-testid="charge-interruptible-input"
          :min="1"
          :max="99"
          :step="1"
        />
      </el-form-item>

      <el-form-item label="闲时补电电量 (%)">
        <el-input-number
          v-model="form.idleChargeTriggerThreshold"
          data-testid="idle-charge-trigger-input"
          :min="1"
          :max="100"
          :step="1"
        />
      </el-form-item>

      <el-form-item label="目标充电电量 (%)">
        <el-input-number v-model="form.targetChargeLevel" :min="10" :max="100" :step="1" />
      </el-form-item>

      <el-form-item label="闲时补电空闲时长 (min)">
        <el-input-number
          v-model="form.idleChargeDelayMinutes"
          data-testid="idle-charge-delay-input"
          :min="0"
          :max="1440"
          :step="1"
          :precision="0"
        />
        <span style="margin-left: 8px; font-size: 12px; color: var(--wcs-text-muted)">
          0 表示空闲后立即触发
        </span>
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
