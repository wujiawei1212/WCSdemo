import { describe, it, expect, vi, beforeEach } from 'vitest'
import { httpClient } from '@/api/http'
import {
  getDeviceApi,
  listDevicesApi,
  listReservationsApi,
  clearDeviceFaultApi,
  queryDeviceStatusApi,
  confirmDevicePickupApi,
} from '@/api/devices'
import {
  getTaskByNoApi,
  listTasksApi,
  listTaskStepsApi,
  listTaskEventsApi,
  requeueTaskApi,
  confirmTaskPickupApi,
} from '@/api/tasks'
import {
  listChargingPoliciesApi,
  updateGlobalChargingPolicyApi,
  upsertDeviceChargingPolicyApi,
  getSimulationSettingApi,
  updateSimulationSettingApi,
} from '@/api/settings'
import {
  listUsersApi,
  createUserApi,
  updateUserApi,
  updateUserRolesApi,
  resetUserPasswordApi,
  listRolesApi,
  listOperationLogsApi,
} from '@/api/system'

describe('WCS、参数配置与系统管理 API 客户端', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  it('设备控制接口使用 unwrapVoid 处理 data=null 的成功响应', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: null, message: '已向设备 SHUTTLE-01 发送清故障指令' },
    })

    await listDevicesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/devices')

    await getDeviceApi('SHUTTLE-01')
    expect(getSpy).toHaveBeenCalledWith('/v1/devices/SHUTTLE-01')

    await listReservationsApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/devices/reservations')

    const clearMsg = await clearDeviceFaultApi('SHUTTLE-01')
    expect(postSpy).toHaveBeenCalledWith('/v1/devices/SHUTTLE-01/clear-fault')
    expect(clearMsg).toContain('清故障')

    await queryDeviceStatusApi('SHUTTLE-01')
    expect(postSpy).toHaveBeenCalledWith('/v1/devices/SHUTTLE-01/query-status')
  })

  it('任务、充电策略、仿真参数与系统接口路由正确', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1 }, message: null },
    })
    const putSpy = vi.spyOn(httpClient, 'put').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1 }, message: null },
    })

    await listTasksApi({ status: 'Failed', type: 'Clearance', take: 100 })
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks', {
      params: { status: 'Failed', type: 'Clearance', take: 100 },
    })
    await getTaskByNoApi('TASK-001')
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks/TASK-001')
    await listTaskStepsApi(5)
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks/5/steps')
    await listTaskEventsApi(5)
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks/5/events')
    await requeueTaskApi(5)
    expect(postSpy).toHaveBeenCalledWith('/v1/tasks/5/requeue')
    await confirmTaskPickupApi(8)
    expect(postSpy).toHaveBeenCalledWith('/v1/tasks/8/confirm-pickup')
    await confirmDevicePickupApi('CONVEYOR-01')
    expect(postSpy).toHaveBeenCalledWith('/v1/devices/CONVEYOR-01/confirm-pickup')

    await listChargingPoliciesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/settings/charging-policies')
    await updateGlobalChargingPolicyApi({
      lowBatteryThreshold: 20,
      criticalBatteryThreshold: 10,
      chargeInterruptibleThreshold: 50,
      idleChargeTriggerThreshold: 70,
      idleChargeDelayMinutes: 10,
      targetChargeLevel: 90,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })
    expect(putSpy).toHaveBeenCalledWith(
      '/v1/settings/charging-policy',
      expect.objectContaining({
        chargeInterruptibleThreshold: 50,
        idleChargeTriggerThreshold: 70,
        idleChargeDelayMinutes: 10,
      }),
    )
    await upsertDeviceChargingPolicyApi('SHUTTLE-01', {
      lowBatteryThreshold: 25,
      criticalBatteryThreshold: 12,
      chargeInterruptibleThreshold: 55,
      idleChargeTriggerThreshold: 75,
      idleChargeDelayMinutes: 15,
      targetChargeLevel: 95,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })
    expect(putSpy).toHaveBeenCalledWith(
      '/v1/settings/charging-policies/SHUTTLE-01',
      expect.objectContaining({
        chargeInterruptibleThreshold: 55,
        idleChargeTriggerThreshold: 75,
        idleChargeDelayMinutes: 15,
      }),
    )
    await getSimulationSettingApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/settings/simulation')
    await updateSimulationSettingApi({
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
    })
    expect(putSpy).toHaveBeenCalledWith(
      '/v1/settings/simulation',
      expect.objectContaining({
        standbyBatteryDrainPerMinute: 1.5,
        autoConfirmOutboundPickup: false,
      }),
    )

    await listUsersApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/users')
    await createUserApi({
      userName: 'op1',
      password: 'Password@123',
      displayName: '操作员1',
      roles: ['Operator'],
    })
    expect(postSpy).toHaveBeenCalledWith('/v1/users', expect.objectContaining({ userName: 'op1' }))
    await updateUserApi('u-1', { displayName: '操作员A', isActive: true })
    expect(putSpy).toHaveBeenCalledWith('/v1/users/u-1', { displayName: '操作员A', isActive: true })
    await updateUserRolesApi('u-1', { roles: ['Admin'] })
    expect(putSpy).toHaveBeenCalledWith('/v1/users/u-1/roles', { roles: ['Admin'] })
    await resetUserPasswordApi('u-1', { newPassword: 'NewPassword@123' })
    expect(putSpy).toHaveBeenCalledWith('/v1/users/u-1/password', { newPassword: 'NewPassword@123' })
    await listRolesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/roles')
    await listOperationLogsApi(200)
    expect(getSpy).toHaveBeenCalledWith('/v1/operation-logs', { params: { take: 200 } })
  })
})
