import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import ChargingPolicyDialog from '@/components/devices/ChargingPolicyDialog.vue'
import SimulationSettingsDialog from '@/components/devices/SimulationSettingsDialog.vue'
import { useAuthStore } from '@/stores/auth'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
  updateGlobalChargingPolicyApi: vi.fn(),
  upsertDeviceChargingPolicyApi: vi.fn(),
  getSimulationSettingApi: vi.fn(),
  updateSimulationSettingApi: vi.fn(),
}))

function setAdminSession() {
  const auth = useAuthStore()
  auth.setSession({
    token: 'jwt-admin',
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
  })
}

function setOperatorSession() {
  const auth = useAuthStore()
  auth.setSession({
    token: 'jwt-op',
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
  })
}

describe('充电策略与仿真参数配置弹窗', () => {
  const mountedWrappers: VueWrapper[] = []

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  afterEach(() => {
    while (mountedWrappers.length > 0) {
      mountedWrappers.pop()?.unmount()
    }
    document.body.innerHTML = ''
  })

  it('ChargingPolicyDialog 加载全局策略（含可打断与闲时补电参数）并支持管理员保存', async () => {
    setAdminSession()
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 20,
        criticalBatteryThreshold: 10,
        chargeInterruptibleThreshold: 50,
        idleChargeTriggerThreshold: 70,
        idleChargeDelayMinutes: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
    ])
    vi.mocked(settingsApi.updateGlobalChargingPolicyApi).mockResolvedValue({
      id: 1,
      deviceId: null,
      lowBatteryThreshold: 20,
      criticalBatteryThreshold: 10,
      chargeInterruptibleThreshold: 50,
      idleChargeTriggerThreshold: 70,
      idleChargeDelayMinutes: 10,
      targetChargeLevel: 90,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })

    const wrapper = mount(ChargingPolicyDialog, {
      props: { modelValue: true, shuttleIds: ['SHUTTLE-01'] },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(document.body.textContent).toContain('充电可打断电量')
    expect(document.body.textContent).toContain('闲时补电电量')
    expect(document.body.textContent).toContain('闲时补电空闲时长')

    const saveBtn = document.body.querySelector('[data-testid="save-charging-btn"]') as HTMLButtonElement
    expect(saveBtn).toBeTruthy()
    saveBtn.click()
    await flushPromises()
    expect(settingsApi.updateGlobalChargingPolicyApi).toHaveBeenCalledTimes(1)
    expect(settingsApi.updateGlobalChargingPolicyApi).toHaveBeenCalledWith({
      lowBatteryThreshold: 20,
      criticalBatteryThreshold: 10,
      chargeInterruptibleThreshold: 50,
      idleChargeTriggerThreshold: 70,
      idleChargeDelayMinutes: 10,
      targetChargeLevel: 90,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })
  })

  it('ChargingPolicyDialog 拦截非法充电阈值顺序（Low >= Interruptible / Interruptible >= IdleTrigger / IdleTrigger > Target）', async () => {
    setAdminSession()
    const warnSpy = vi.spyOn(ElMessage, 'warning').mockImplementation(() => ({ close: vi.fn() }) as never)

    const cases = [
      {
        name: 'Low >= Interruptible',
        policy: {
          id: 1,
          deviceId: null,
          criticalBatteryThreshold: 10,
          lowBatteryThreshold: 50,
          chargeInterruptibleThreshold: 50,
          idleChargeTriggerThreshold: 70,
          idleChargeDelayMinutes: 10,
          targetChargeLevel: 90,
          allowChargeDuringTask: false,
          chargeTaskPriority: 'High' as const,
        },
      },
      {
        name: 'Interruptible >= IdleTrigger',
        policy: {
          id: 1,
          deviceId: null,
          criticalBatteryThreshold: 10,
          lowBatteryThreshold: 20,
          chargeInterruptibleThreshold: 70,
          idleChargeTriggerThreshold: 70,
          idleChargeDelayMinutes: 10,
          targetChargeLevel: 90,
          allowChargeDuringTask: false,
          chargeTaskPriority: 'High' as const,
        },
      },
      {
        name: 'IdleTrigger > Target',
        policy: {
          id: 1,
          deviceId: null,
          criticalBatteryThreshold: 10,
          lowBatteryThreshold: 20,
          chargeInterruptibleThreshold: 50,
          idleChargeTriggerThreshold: 95,
          idleChargeDelayMinutes: 10,
          targetChargeLevel: 90,
          allowChargeDuringTask: false,
          chargeTaskPriority: 'High' as const,
        },
      },
    ]

    for (const c of cases) {
      vi.clearAllMocks()
      vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([c.policy])

      const wrapper = mount(ChargingPolicyDialog, {
        props: { modelValue: true, shuttleIds: ['SHUTTLE-01'] },
        global: { plugins: [ElementPlus] },
        attachTo: document.body,
      })
      mountedWrappers.push(wrapper)
      await flushPromises()

      const saveBtn = document.body.querySelector('[data-testid="save-charging-btn"]') as HTMLButtonElement
      expect(saveBtn).toBeTruthy()
      saveBtn.click()
      await flushPromises()

      expect(warnSpy, c.name).toHaveBeenCalledTimes(1)
      expect(settingsApi.updateGlobalChargingPolicyApi, c.name).not.toHaveBeenCalled()

      wrapper.unmount()
      document.body.innerHTML = ''
    }
  })

  it('ChargingPolicyDialog 支持指定单车覆写策略保存且非管理员仅只读', async () => {
    setAdminSession()
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 20,
        criticalBatteryThreshold: 10,
        chargeInterruptibleThreshold: 50,
        idleChargeTriggerThreshold: 70,
        idleChargeDelayMinutes: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
      {
        id: 2,
        deviceId: 'SHUTTLE-01',
        lowBatteryThreshold: 25,
        criticalBatteryThreshold: 15,
        chargeInterruptibleThreshold: 55,
        idleChargeTriggerThreshold: 75,
        idleChargeDelayMinutes: 15,
        targetChargeLevel: 95,
        allowChargeDuringTask: true,
        chargeTaskPriority: 'Normal',
      },
    ])
    vi.mocked(settingsApi.upsertDeviceChargingPolicyApi).mockResolvedValue({
      id: 2,
      deviceId: 'SHUTTLE-01',
      lowBatteryThreshold: 25,
      criticalBatteryThreshold: 15,
      chargeInterruptibleThreshold: 55,
      idleChargeTriggerThreshold: 75,
      idleChargeDelayMinutes: 15,
      targetChargeLevel: 95,
      allowChargeDuringTask: true,
      chargeTaskPriority: 'Normal',
    })

    const adminWrapper = mount(ChargingPolicyDialog, {
      props: { modelValue: true, initialDeviceId: 'SHUTTLE-01', shuttleIds: ['SHUTTLE-01'] },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(adminWrapper)
    await flushPromises()

    const saveBtn = document.body.querySelector('[data-testid="save-charging-btn"]') as HTMLButtonElement
    expect(saveBtn).toBeTruthy()
    saveBtn.click()
    await flushPromises()
    expect(settingsApi.upsertDeviceChargingPolicyApi).toHaveBeenCalledWith('SHUTTLE-01', {
      lowBatteryThreshold: 25,
      criticalBatteryThreshold: 15,
      chargeInterruptibleThreshold: 55,
      idleChargeTriggerThreshold: 75,
      idleChargeDelayMinutes: 15,
      targetChargeLevel: 95,
      allowChargeDuringTask: true,
      chargeTaskPriority: 'Normal',
    })

    adminWrapper.unmount()
    document.body.innerHTML = ''

    setOperatorSession()
    const opWrapper = mount(ChargingPolicyDialog, {
      props: { modelValue: true, shuttleIds: ['SHUTTLE-01'] },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(opWrapper)
    await flushPromises()

    expect(document.body.textContent).toContain('当前账号仅具备只读查看权限')
    expect(document.body.querySelector('[data-testid="save-charging-btn"]')).toBeNull()
  })

  it('SimulationSettingsDialog 加载 15 项仿真参数（含空闲待机耗电与出库搬离确认开关）并支持管理员保存', async () => {
    setAdminSession()
    const setting = {
      id: 1,
      travelSecondsPerCell: 1,
      forkSecondsPerOperation: 2,
      conveyorSecondsPerSegment: 1.5,
      liftSecondsPerLayer: 4,
      batteryDrainPerCell: 0.2,
      forkBatteryDrain: 0.5,
      standbyBatteryDrainPerMinute: 1.5,
      chargeRatePerSecond: 0.5,
      targetChargeLevel: 90,
      statusReportIntervalSeconds: 5,
      randomFailureRate: 0.01,
      failOnTaskNumber: 0,
      waitTimeoutSeconds: 60,
      rerouteLimit: 0,
      autoConfirmOutboundPickup: false,
    }
    vi.mocked(settingsApi.getSimulationSettingApi).mockResolvedValue(setting)
    vi.mocked(settingsApi.updateSimulationSettingApi).mockResolvedValue(setting)

    const wrapper = mount(SimulationSettingsDialog, {
      props: { modelValue: true },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(document.body.textContent).toContain('空闲待机耗电 (%/min)')
    expect(document.body.textContent).toContain('输送线出库搬离确认')
    const standbyInput = document.body.querySelector<HTMLInputElement>(
      '[data-testid="standby-battery-drain-input"] input, input[data-testid="standby-battery-drain-input"]',
    )
    expect(standbyInput).toBeTruthy()
    expect(standbyInput!.value).toBe('1.50')

    const pickupSwitch = document.body.querySelector(
      '[data-testid="auto-confirm-pickup-switch"]',
    ) as HTMLElement
    expect(pickupSwitch).toBeTruthy()
    pickupSwitch.click()
    await flushPromises()

    const saveBtn = document.body.querySelector('[data-testid="save-simulation-btn"]') as HTMLButtonElement
    expect(saveBtn).toBeTruthy()
    saveBtn.click()
    await flushPromises()
    expect(settingsApi.updateSimulationSettingApi).toHaveBeenCalledTimes(1)
    expect(settingsApi.updateSimulationSettingApi).toHaveBeenCalledWith(
      expect.objectContaining({
        standbyBatteryDrainPerMinute: 1.5,
        statusReportIntervalSeconds: 5,
        autoConfirmOutboundPickup: true,
      }),
    )
  })

  it('SimulationSettingsDialog 非管理员展示只读提示且隐藏保存按钮', async () => {
    setOperatorSession()
    vi.mocked(settingsApi.getSimulationSettingApi).mockResolvedValue({
      id: 1,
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

    const wrapper = mount(SimulationSettingsDialog, {
      props: { modelValue: true },
      global: { plugins: [ElementPlus] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(document.body.textContent).toContain('当前账号仅具备只读查看权限')
    expect(document.body.querySelector('[data-testid="save-simulation-btn"]')).toBeNull()
  })
})
