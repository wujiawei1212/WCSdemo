<script setup lang="ts">
/**
 * 仿真与调度参数配置弹窗组件。
 * 数据流：弹窗打开时拉取服务端持久化参数回填表单；保存后后台模拟器将在 5 秒内热重载生效，无需重启。
 * 权限边界：非 Admin 角色仅可打开弹窗只读查看，表单控件禁用且隐藏保存按钮。
 */
import { reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { getSimulationSettingApi, updateSimulationSettingApi } from '@/api/settings'
import { useAuth } from '@/composables/useAuth'
import type { UpdateSimulationSettingRequest } from '@/types/wcs'

const props = defineProps<{
  /** 弹窗显隐双向绑定值 */
  modelValue: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  /** 参数保存成功后通知父视图刷新 */
  (e: 'saved'): void
}>()

const { isAdmin } = useAuth()
const loading = ref(false)
const saving = ref(false)

const form = reactive<UpdateSimulationSettingRequest>({
  travelSecondsPerCell: 1,
  forkSecondsPerOperation: 2,
  conveyorSecondsPerSegment: 1.5,
  liftSecondsPerLayer: 4,
  batteryDrainPerCell: 0.2,
  forkBatteryDrain: 0.5,
  standbyBatteryDrainPerMinute: 1,
  chargeRatePerSecond: 0.5,
  targetChargeLevel: 90,
  statusReportIntervalSeconds: 5,
  randomFailureRate: 0.01,
  failOnTaskNumber: 0,
  waitTimeoutSeconds: 60,
  rerouteLimit: 0,
  autoConfirmOutboundPickup: true,
})

/** 拉取当前仿真参数并填充表单 */
async function loadSetting(): Promise<void> {
  loading.value = true
  try {
    const data = await getSimulationSettingApi()
    Object.assign(form, {
      travelSecondsPerCell: data.travelSecondsPerCell,
      forkSecondsPerOperation: data.forkSecondsPerOperation,
      conveyorSecondsPerSegment: data.conveyorSecondsPerSegment,
      liftSecondsPerLayer: data.liftSecondsPerLayer,
      batteryDrainPerCell: data.batteryDrainPerCell,
      forkBatteryDrain: data.forkBatteryDrain,
      // 对历史版本或空值字段提供与后端一致的默认兜底，避免表单绑定出现 undefined
      standbyBatteryDrainPerMinute: data.standbyBatteryDrainPerMinute ?? 1,
      chargeRatePerSecond: data.chargeRatePerSecond,
      targetChargeLevel: data.targetChargeLevel,
      statusReportIntervalSeconds: data.statusReportIntervalSeconds,
      randomFailureRate: data.randomFailureRate,
      failOnTaskNumber: data.failOnTaskNumber,
      waitTimeoutSeconds: data.waitTimeoutSeconds,
      rerouteLimit: data.rerouteLimit,
      autoConfirmOutboundPickup: data.autoConfirmOutboundPickup ?? true,
    })
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载仿真参数失败')
  } finally {
    loading.value = false
  }
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) void loadSetting()
  },
  { immediate: true },
)

/** 提交保存仿真与调度参数（仅 Admin 可执行） */
async function handleSave(): Promise<void> {
  if (!isAdmin.value) return
  saving.value = true
  try {
    // 展开浅拷贝发送请求体，避免直接序列化 Vue reactive 代理对象
    await updateSimulationSettingApi({ ...form })
    ElMessage.success('仿真与调度参数已保存（模拟器将在 5 秒内自动热重载）')
    emit('saved')
    emit('update:modelValue', false)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存仿真参数失败')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="仿真与调度参数配置"
    width="680px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-alert
      v-if="!isAdmin"
      type="info"
      :closable="false"
      show-icon
      title="当前账号仅具备只读查看权限，修改仿真与故障注入参数需 Admin 角色。"
      style="margin-bottom: 12px"
    />

    <el-form v-loading="loading" label-width="160px" :disabled="!isAdmin">
      <el-divider content-position="left">设备动作耗时</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="穿梭车每格耗时 (s)">
            <el-input-number v-model="form.travelSecondsPerCell" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="叉取/放货耗时 (s)">
            <el-input-number v-model="form.forkSecondsPerOperation" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="输送线每段耗时 (s)">
            <el-input-number v-model="form.conveyorSecondsPerSegment" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="提升机每层耗时 (s)">
            <el-input-number v-model="form.liftSecondsPerLayer" :min="0.1" :max="60" :step="0.5" :precision="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">耗电与充电模型</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="每格耗电 (%)">
            <el-input-number v-model="form.batteryDrainPerCell" :min="0" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="叉取耗电 (%)">
            <el-input-number v-model="form.forkBatteryDrain" :min="0" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="空闲待机耗电 (%/min)">
            <el-input-number
              v-model="form.standbyBatteryDrainPerMinute"
              data-testid="standby-battery-drain-input"
              :min="0"
              :max="20"
              :step="0.1"
              :precision="2"
            />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="充电速率 (%/s)">
            <el-input-number v-model="form.chargeRatePerSecond" :min="0.1" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="目标充电电量 (%)">
            <el-input-number v-model="form.targetChargeLevel" :min="10" :max="100" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">故障注入与上报周期</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="随机故障率 (0-1)">
            <el-input-number v-model="form.randomFailureRate" :min="0" :max="1" :step="0.01" :precision="3" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="指定第 N 次任务故障">
            <el-input-number v-model="form.failOnTaskNumber" :min="0" :max="1000" :step="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="状态上报周期 (s)">
            <el-input-number v-model="form.statusReportIntervalSeconds" :min="1" :max="60" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">冲突等待与改道策略</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="等待超时改道 (s)">
            <el-input-number v-model="form.waitTimeoutSeconds" :min="5" :max="600" :step="5" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="改道失败上限 (0=不限)">
            <el-input-number v-model="form.rerouteLimit" :min="0" :max="100" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">输送线出库搬离确认</el-divider>
      <el-form-item label="出库搬离模式">
        <div class="pickup-switch-wrap">
          <el-switch
            v-model="form.autoConfirmOutboundPickup"
            data-testid="auto-confirm-pickup-switch"
            active-text="自动确认（默认）"
            inactive-text="手动确认"
          />
          <div class="pickup-hint">
            开启后货物送达出库输送线即自动放行完成；关闭后需人工确认已搬离才释放输送线口。
          </div>
        </div>
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button @click="emit('update:modelValue', false)">关闭</el-button>
      <el-button
        v-if="isAdmin"
        type="primary"
        data-testid="save-simulation-btn"
        :loading="saving"
        @click="handleSave"
      >
        保存参数
      </el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.pickup-switch-wrap {
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.pickup-hint {
  font-size: 12px;
  line-height: 1.4;
  color: var(--wcs-text-muted);
}
</style>
